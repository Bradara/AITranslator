using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AITrans.Models;
using Microsoft.CognitiveServices.Speech;

namespace AITrans.Services;

/// <summary>Text-to-speech backend selected in Settings.</summary>
public enum SpeechProvider
{
    /// <summary>Azure Cognitive Services Speech (cloud, needs key + region).</summary>
    Azure,
    /// <summary>Voices installed in the operating system: Windows SAPI5 (e.g. BGMTTS), or on Linux
    /// Piper and the Speech Dispatcher modules (espeak-ng, BGMTTS…) with espeak-ng as a fallback.</summary>
    Local,
}

/// <param name="Module">Linux only: Speech Dispatcher output module (or "espeak-ng" for the fallback, or "piper").</param>
/// <param name="EngineVoice">Linux only: the voice name as the module knows it; for Piper the path of the model.</param>
/// <param name="SpeakerId">Piper only: the speaker of a multi-speaker model.</param>
public sealed record LocalVoiceInfo(
    string Name, string Culture, string Gender, string? Module = null, string? EngineVoice = null, int? SpeakerId = null);

public sealed class SpeechService : IDisposable
{
    private static readonly Dictionary<string, string> VoiceMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Bulgarian"] = "bg-BG-KalinaNeural",
        ["Russian"] = "ru-RU-DmitryNeural",
        ["English"] = "en-US-AmandaMultilingualNeural",
        ["German"] = "de-DE-ConradNeural",
        ["French"] = "fr-FR-HenriNeural",
        ["Spanish"] = "es-ES-AlvaroNeural",
        ["Japanese"] = "ja-JP-NanamiNeural",
    };

    /// <summary>App language name → two-letter ISO code, used to auto-pick a local voice.</summary>
    private static readonly Dictionary<string, string> LanguageIsoMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Bulgarian"] = "bg",
        ["Russian"] = "ru",
        ["English"] = "en",
        ["German"] = "de",
        ["French"] = "fr",
        ["Spanish"] = "es",
        ["Japanese"] = "ja",
    };

    /// <summary>App languages that can be spoken.</summary>
    public static string[] Languages { get; } = [.. LanguageIsoMap.Keys];

    // Used only to signal a running session to stop.
    private CancellationTokenSource? _activeCts;
    private readonly object _stateLock = new();
    private TaskCompletionSource<bool>? _resumeTcs;
    private bool _isPaused;

    // Local (SAPI) synthesizer of the running session, so Pause/Resume can act mid-sentence.
    private object? _localSynth;
    private bool _localSynthPaused;

    // Linux player (Speech Dispatcher or espeak-ng) of the running session, for Pause/Resume.
    private ILinuxSpeechPlayer? _linuxPlayer;

    private static string GetVoice(string language) =>
        VoiceMap.TryGetValue(language, out var voice) ? voice : "en-US-JennyNeural";

    public bool IsPaused => Volatile.Read(ref _isPaused);

    /// <summary>True when the OS offers a local TTS engine this app can drive.</summary>
    public static bool IsLocalTtsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    public static SpeechProvider ParseProvider(string? value) =>
        Enum.TryParse<SpeechProvider>(value, ignoreCase: true, out var p) ? p : SpeechProvider.Azure;

    /// <summary>
    /// Returns a user-facing message when the selected TTS provider cannot be used, otherwise null.
    /// </summary>
    public static string? GetConfigurationError(AppSettings settings)
    {
        if (ParseProvider(settings.SpeechProvider) == SpeechProvider.Local)
        {
            if (!IsLocalTtsSupported)
                return "Локалният TTS се поддържа само под Windows и Linux. Изберете Azure Speech в Настройки.";
            return null;
        }

        if (string.IsNullOrWhiteSpace(settings.AzureSpeechApiKey) || string.IsNullOrWhiteSpace(settings.AzureSpeechRegion))
            return "Azure Speech не е конфигуриран. Въведете ключ и регион или изберете локален TTS в Настройки.";
        return null;
    }

    /// <summary>Lists the enabled voices installed in the OS (empty where local TTS is unsupported).</summary>
    public static IReadOnlyList<LocalVoiceInfo> GetLocalVoices()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return GetLocalVoicesWindows();
            if (OperatingSystem.IsLinux()) return LinuxSpeech.GetVoices();
            return [];
        }
        catch
        {
            return [];
        }
    }

    [SupportedOSPlatform("windows")]
    private static List<LocalVoiceInfo> GetLocalVoicesWindows()
    {
        using var synth = new System.Speech.Synthesis.SpeechSynthesizer();
        return synth.GetInstalledVoices()
            .Where(v => v.Enabled)
            .Select(v => new LocalVoiceInfo(v.VoiceInfo.Name, v.VoiceInfo.Culture?.Name ?? "", v.VoiceInfo.Gender.ToString()))
            .GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(v => v.Culture, StringComparer.OrdinalIgnoreCase)
            .ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Chooses the local voice for <paramref name="language"/>: the one configured in settings if it is
    /// still installed, otherwise the first installed voice whose culture matches the language.
    /// Returns null to let the OS use its default voice.
    /// </summary>
    public static string? ResolveLocalVoice(string language, AppSettings settings, IReadOnlyList<LocalVoiceInfo>? voices = null)
    {
        voices ??= GetLocalVoices();
        if (voices.Count == 0) return null;

        if (settings.LocalTtsVoices.TryGetValue(language, out var configured) && !string.IsNullOrWhiteSpace(configured))
        {
            var match = voices.FirstOrDefault(v => string.Equals(v.Name, configured, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match.Name;
        }

        if (LanguageIsoMap.TryGetValue(language, out var iso))
        {
            // Among the voices of the language prefer any dedicated engine to espeak-ng (Linux), then the
            // main variant ("en-US" over "en-029"), otherwise keep the list order.
            var preferred = VoiceMap.TryGetValue(language, out var azureVoice) ? azureVoice[..5] : iso;
            var byCulture = voices
                .Where(v =>
                {
                    try { return new CultureInfo(v.Culture).TwoLetterISOLanguageName == iso; }
                    catch { return false; }
                })
                .OrderBy(v => OperatingSystem.IsLinux() && v.Module == LinuxSpeech.EspeakModule ? 1 : 0)
                .ThenBy(v => string.Equals(v.Culture, preferred, StringComparison.OrdinalIgnoreCase)
                              || string.Equals(v.Culture, iso, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .FirstOrDefault();
            if (byCulture != null) return byCulture.Name;
        }

        return null;
    }

    private static string PrepareSpeechText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        // Markdown links: [text](url) -> text
        text = Regex.Replace(text, @"\[(.+?)\]\([^\)]*\)", "$1");
        // HTML links: <a href="...">text</a> -> text
        text = Regex.Replace(text, @"<a\s+[^>]*>(.*?)</a>", "$1",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        // Auto-links: <https://example.com>
        text = Regex.Replace(text, @"<\s*https?://[^>]+>", "");
        // Bare URLs (http/https/www)
        text = Regex.Replace(text, @"\bhttps?://[^\s\)\]>]+", "");
        text = Regex.Replace(text, @"\bwww\.[^\s\)\]>]+", "");

        text = Regex.Replace(text, @"\s{2,}", " ").Trim();
        return text;
    }

    /// <summary>
    /// Speaks each paragraph in sequence with the provider selected in <paramref name="settings"/>.
    /// Cancellable via <paramref name="ct"/> or by calling <see cref="Stop"/>.
    /// </summary>
    public Task SpeakParagraphsAsync(
        IEnumerable<string> paragraphs, string language,
        AppSettings settings,
        CancellationToken ct = default)
    {
        if (ParseProvider(settings.SpeechProvider) == SpeechProvider.Local)
        {
            if (OperatingSystem.IsWindows())
                return SpeakLocalAsync(paragraphs, ResolveLocalVoice(language, settings), settings.LocalTtsRate, ct);
            if (OperatingSystem.IsLinux())
                return SpeakLinuxAsync(paragraphs, ResolveLocalVoice(language, settings), LanguageIso(language), settings.LocalTtsRate, ct);
            throw new PlatformNotSupportedException("Local TTS is only supported on Windows and Linux.");
        }

        return SpeakAzureAsync(paragraphs, language, settings.AzureSpeechApiKey, settings.AzureSpeechRegion, ct);
    }

    /// <summary>Speaks with a specific local voice (used by the Settings "Test" button).</summary>
    public Task SpeakLocalTestAsync(string text, string? voiceName, int rate, CancellationToken ct = default, string? language = null)
    {
        if (OperatingSystem.IsWindows())
            return SpeakLocalAsync([text], voiceName, rate, ct);
        if (OperatingSystem.IsLinux())
            return SpeakLinuxAsync([text], voiceName, language == null ? null : LanguageIso(language), rate, ct);
        throw new PlatformNotSupportedException("Local TTS is only supported on Windows and Linux.");
    }

    private static string? LanguageIso(string language) =>
        LanguageIsoMap.TryGetValue(language, out var iso) ? iso : null;

    private CancellationTokenSource BeginSession(CancellationToken ct)
    {
        // Cancel any previously running session.
        var prev = Interlocked.Exchange(ref _activeCts, null);
        prev?.Cancel();
        prev?.Dispose();

        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Interlocked.Exchange(ref _activeCts, linked);
        lock (_stateLock)
        {
            _isPaused = false;
            _resumeTcs = null;
        }
        return linked;
    }

    private void EndSession(CancellationTokenSource linked)
    {
        // Clear the reference only if it still points to our own CTS.
        Interlocked.CompareExchange(ref _activeCts, null, linked);
        TaskCompletionSource<bool>? resumeToRelease;
        lock (_stateLock)
        {
            _isPaused = false;
            resumeToRelease = _resumeTcs;
            _resumeTcs = null;
        }
        resumeToRelease?.TrySetResult(true);
    }

    private async Task SpeakAzureAsync(
        IEnumerable<string> paragraphs, string language,
        string apiKey, string region,
        CancellationToken ct)
    {
        using var linked = BeginSession(ct);
        // Capture the token now: Stop() may dispose the CTS while we are still running.
        var token = linked.Token;

        var config = SpeechConfig.FromSubscription(apiKey, region);
        config.SpeechSynthesisVoiceName = GetVoice(language);

        // Create synthesizer inside the method so its lifetime is fully contained here.
        using var synthesizer = new SpeechSynthesizer(config);

        // When cancelled, ask the SDK to stop the current utterance gracefully.
        using var reg = token.Register(() =>
        {
            try { synthesizer.StopSpeakingAsync().Wait(2000); } catch { /* ignore */ }
        });

        try
        {
            foreach (var paragraph in paragraphs)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(paragraph)) continue;

                await WaitIfPausedAsync(token);

                var speakText = PrepareSpeechText(paragraph);
                if (string.IsNullOrWhiteSpace(speakText)) continue;

                var result = await synthesizer.SpeakTextAsync(speakText);
                token.ThrowIfCancellationRequested();

                if (result.Reason == ResultReason.Canceled)
                {
                    var details = SpeechSynthesisCancellationDetails.FromResult(result);
                    if (details.Reason == CancellationReason.Error)
                        throw new InvalidOperationException(
                            $"Azure Speech error {details.ErrorCode}: {details.ErrorDetails}");
                    break; // stopped gracefully
                }
            }
        }
        finally
        {
            EndSession(linked);
        }
    }

    [SupportedOSPlatform("windows")]
    private async Task SpeakLocalAsync(
        IEnumerable<string> paragraphs, string? voiceName, int rate,
        CancellationToken ct)
    {
        using var linked = BeginSession(ct);
        // Capture the token now: Stop() may dispose the CTS while we are still running.
        var token = linked.Token;
        using var synth = new System.Speech.Synthesis.SpeechSynthesizer();
        synth.SetOutputToDefaultAudioDevice();
        if (!string.IsNullOrWhiteSpace(voiceName))
            synth.SelectVoice(voiceName);
        synth.Rate = Math.Clamp(rate, -10, 10);

        TaskCompletionSource<bool>? current = null;
        void OnCompleted(object? sender, System.Speech.Synthesis.SpeakCompletedEventArgs e)
        {
            var tcs = Volatile.Read(ref current);
            if (tcs == null) return;
            if (e.Cancelled) tcs.TrySetCanceled();
            else if (e.Error != null) tcs.TrySetException(e.Error);
            else tcs.TrySetResult(true);
        }
        synth.SpeakCompleted += OnCompleted;

        lock (_stateLock)
        {
            _localSynth = synth;
            _localSynthPaused = false;
        }

        using var reg = token.Register(() =>
        {
            try
            {
                lock (_stateLock)
                {
                    // A paused SAPI voice must be resumed before its queue can be cancelled.
                    if (_localSynthPaused && ReferenceEquals(_localSynth, synth))
                    {
                        synth.Resume();
                        _localSynthPaused = false;
                    }
                }
                synth.SpeakAsyncCancelAll();
            }
            catch { /* ignore */ }
            Volatile.Read(ref current)?.TrySetCanceled();
        });

        try
        {
            foreach (var paragraph in paragraphs)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(paragraph)) continue;

                await WaitIfPausedAsync(token);

                var speakText = PrepareSpeechText(paragraph);
                if (string.IsNullOrWhiteSpace(speakText)) continue;

                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref current, tcs);
                synth.SpeakAsync(speakText);

                try
                {
                    await tcs.Task;
                }
                catch (TaskCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    break; // cancelled by the engine itself
                }
                token.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            synth.SpeakCompleted -= OnCompleted;
            lock (_stateLock)
            {
                if (ReferenceEquals(_localSynth, synth))
                {
                    if (_localSynthPaused)
                    {
                        try { synth.Resume(); } catch { /* ignore */ }
                    }
                    _localSynth = null;
                    _localSynthPaused = false;
                }
            }
            EndSession(linked);
        }
    }

    [SupportedOSPlatform("linux")]
    private async Task SpeakLinuxAsync(
        IEnumerable<string> paragraphs, string? voiceName, string? languageIso, int rate,
        CancellationToken ct)
    {
        using var linked = BeginSession(ct);
        // Capture the token now: Stop() may dispose the CTS while we are still running.
        var token = linked.Token;

        var voice = LinuxSpeech.FindVoice(voiceName);
        await using var player = await LinuxSpeech.OpenPlayerAsync(voice, languageIso, rate, token);
        lock (_stateLock)
            _linuxPlayer = player;

        using var reg = token.Register(player.Stop);

        try
        {
            foreach (var paragraph in paragraphs)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(paragraph)) continue;

                await WaitIfPausedAsync(token);

                var speakText = PrepareSpeechText(paragraph);
                if (string.IsNullOrWhiteSpace(speakText)) continue;

                await player.SpeakAsync(speakText, token);
            }
        }
        finally
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(_linuxPlayer, player))
                    _linuxPlayer = null;
            }
            EndSession(linked);
        }
    }

    public async Task PauseAsync()
    {
        lock (_stateLock)
        {
            if (_activeCts == null || _isPaused) return;
            _isPaused = true;
            _resumeTcs ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            // Local voices can pause mid-sentence; Azure pauses at the next paragraph boundary.
            if (OperatingSystem.IsWindows() && _localSynth is System.Speech.Synthesis.SpeechSynthesizer synth && !_localSynthPaused)
            {
                try { synth.Pause(); _localSynthPaused = true; } catch { /* ignore */ }
            }
            // Speech Dispatcher pauses at the next sentence, Piper and espeak-ng immediately.
            _linuxPlayer?.Pause();
        }
        await Task.CompletedTask;
    }

    public async Task ResumeAsync()
    {
        TaskCompletionSource<bool>? resumeTcs;
        lock (_stateLock)
        {
            if (_activeCts == null || !_isPaused) return;
            _isPaused = false;
            resumeTcs = _resumeTcs;
            _resumeTcs = null;

            if (OperatingSystem.IsWindows() && _localSynth is System.Speech.Synthesis.SpeechSynthesizer synth && _localSynthPaused)
            {
                try { synth.Resume(); } catch { /* ignore */ }
                _localSynthPaused = false;
            }
            _linuxPlayer?.Resume();
        }

        resumeTcs?.TrySetResult(true);
        await Task.CompletedTask;
    }

    /// <summary>Stops the currently playing speech, if any.</summary>
    public void Stop()
    {
        var cts = Interlocked.Exchange(ref _activeCts, null);
        cts?.Cancel();
        cts?.Dispose();

        TaskCompletionSource<bool>? resumeToRelease = null;
        lock (_stateLock)
        {
            _isPaused = false;
            resumeToRelease = _resumeTcs;
            _resumeTcs = null;
        }
        resumeToRelease?.TrySetResult(true);
    }

    public void Dispose() => Stop();

    private Task WaitIfPausedAsync(CancellationToken token)
    {
        TaskCompletionSource<bool>? resumeTcs;
        lock (_stateLock)
        {
            resumeTcs = _resumeTcs;
        }
        return resumeTcs == null ? Task.CompletedTask : resumeTcs.Task.WaitAsync(token);
    }
}
