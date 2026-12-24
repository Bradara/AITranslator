using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AITrans.Services;

/// <summary>
/// Local text-to-speech on Linux. Primary backend: Speech Dispatcher, driven directly over its
/// SSIP socket, which exposes every installed output module (espeak-ng, BGMTTS, RHVoice, …).
/// Fallback when Speech Dispatcher is not available: the <c>espeak-ng</c> command.
/// Piper voices are listed next to them and played by <see cref="PiperPlayer"/>.
/// </summary>
[SupportedOSPlatform("linux")]
internal static class LinuxSpeech
{
    public const string EspeakModule = "espeak-ng";

    private static IReadOnlyList<LocalVoiceInfo> _cachedVoices = [];

    /// <summary>Lists the voices of all Speech Dispatcher modules (or of espeak-ng as a fallback) and of Piper.</summary>
    public static IReadOnlyList<LocalVoiceInfo> GetVoices()
    {
        var voices = Task.Run(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await using var spd = await SpeechDispatcherClient.TryConnectAsync(cts.Token);
            return spd != null ? await spd.ListAllVoicesAsync(cts.Token) : ListEspeakVoices();
        }).GetAwaiter().GetResult();

        var ordered = voices
            .Concat(PiperSpeech.ListVoices())
            .GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            // Dedicated voices (BGMTTS, RHVoice…), then Piper, then espeak-ng, so "(Auto)" prefers them.
            .OrderBy(v => v.Module switch { EspeakModule => 2, PiperSpeech.Module => 1, _ => 0 })
            .ThenBy(v => v.Culture, StringComparer.OrdinalIgnoreCase)
            .ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _cachedVoices = ordered;
        return ordered;
    }

    public static LocalVoiceInfo? FindVoice(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var voices = _cachedVoices.Count > 0 ? _cachedVoices : GetVoices();
        return voices.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Display name: the module's voice name, tagged with the module unless it already says it.</summary>
    public static string DisplayName(string module, string voice) =>
        voice.Contains(module, StringComparison.OrdinalIgnoreCase) ? voice : $"{voice} ({module})";

    public static string GenderFromVariant(string variant) =>
        variant.StartsWith("female", StringComparison.OrdinalIgnoreCase) ? "Female"
        : variant.StartsWith("male", StringComparison.OrdinalIgnoreCase) ? "Male" : "";

    /// <summary>Opens a player: Piper for its own voices, else Speech Dispatcher, else espeak-ng, else throws.</summary>
    public static async Task<ILinuxSpeechPlayer> OpenPlayerAsync(
        LocalVoiceInfo? voice, string? languageIso, int rate, CancellationToken ct)
    {
        if (voice is { Module: PiperSpeech.Module, EngineVoice: not null })
            return new PiperPlayer(voice, rate);

        var spd = await SpeechDispatcherClient.TryConnectAsync(ct);
        if (spd != null)
        {
            try
            {
                await spd.ConfigureAsync(voice, languageIso, Math.Clamp(rate, -10, 10) * 10, ct);
                return spd;
            }
            catch
            {
                await spd.DisposeAsync();
                throw;
            }
        }

        if (EspeakPlayer.IsAvailable())
            return new EspeakPlayer(voice, languageIso, rate);

        throw new InvalidOperationException(
            "Няма локален синтезатор на реч. Инсталирайте speech-dispatcher и espeak-ng (sudo dnf install speech-dispatcher espeak-ng).");
    }

    private static List<LocalVoiceInfo> ListEspeakVoices()
    {
        var result = new List<LocalVoiceInfo>();
        try
        {
            var psi = new ProcessStartInfo("espeak-ng", "--voices")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi);
            if (p == null) return result;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);

            // Pty Language Age/Gender VoiceName File Other Languages
            foreach (var line in output.Split('\n').Skip(1))
            {
                var cols = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (cols.Length < 4) continue;
                var gender = cols[2].EndsWith('F') ? "Female" : cols[2].EndsWith('M') ? "Male" : "";
                result.Add(new LocalVoiceInfo(DisplayName(EspeakModule, cols[3]), cols[1], gender, EspeakModule, cols[1]));
            }
        }
        catch
        {
            // espeak-ng not installed
        }
        return result;
    }
}

/// <summary>Speaks one utterance at a time; Pause/Resume/Stop act on the current one.</summary>
internal interface ILinuxSpeechPlayer : IAsyncDisposable
{
    /// <summary>Completes when the utterance ends; throws OperationCanceledException if stopped.</summary>
    Task SpeakAsync(string text, CancellationToken ct);
    void Pause();
    void Resume();
    void Stop();
}

/// <summary>Minimal SSIP client for Speech Dispatcher (one connection = one client).</summary>
[SupportedOSPlatform("linux")]
internal sealed class SpeechDispatcherClient : ILinuxSpeechPlayer
{
    private sealed record Reply(int Code, List<string> Lines);

    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private readonly Task _readLoop;
    private TaskCompletionSource<Reply>? _pendingReply;

    // Terminal events (END = true, CANCELED = false) by message id. The server may report events
    // of messages it already finished before we know their id, and occasionally of other clients.
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _messageEnds = new();
    private volatile string? _currentMessageId;

    private SpeechDispatcherClient(Socket socket)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: true);
        _readLoop = Task.Run(ReadLoopAsync);
    }

    private static string? SocketPath()
    {
        // SPEECHD_ADDRESS=unix_socket:/path overrides the default location.
        var address = Environment.GetEnvironmentVariable("SPEECHD_ADDRESS");
        if (!string.IsNullOrEmpty(address))
            return address.StartsWith("unix_socket:", StringComparison.Ordinal) ? address["unix_socket:".Length..] : null;

        var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        return string.IsNullOrEmpty(runtimeDir) ? null : Path.Combine(runtimeDir, "speech-dispatcher", "speechd.sock");
    }

    /// <summary>Connects to Speech Dispatcher, starting it if needed; null if it is not available.</summary>
    public static async Task<SpeechDispatcherClient?> TryConnectAsync(CancellationToken ct)
    {
        var path = SocketPath();
        if (path == null) return null;

        var client = await TryOpenAsync(path, ct);
        if (client != null) return client;

        // Not running: ask it to start (autospawn), then retry for a few seconds.
        try
        {
            using var p = Process.Start(new ProcessStartInfo("speech-dispatcher", "--spawn")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p != null) await p.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; } // speech-dispatcher not installed

        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(150, ct);
            client = await TryOpenAsync(path, ct);
            if (client != null) return client;
        }
        return null;
    }

    private static async Task<SpeechDispatcherClient?> TryOpenAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return null;
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct);
        }
        catch (OperationCanceledException)
        {
            socket.Dispose();
            throw;
        }
        catch
        {
            socket.Dispose();
            return null;
        }

        var client = new SpeechDispatcherClient(socket);
        try
        {
            await client.CommandAsync("SET self CLIENT_NAME user:aitrans:tts", ct);
            await client.CommandAsync("SET self NOTIFICATION all on", ct);
            return client;
        }
        catch (OperationCanceledException)
        {
            await client.DisposeAsync();
            throw;
        }
        catch
        {
            await client.DisposeAsync();
            return null;
        }
    }

    public async Task<List<LocalVoiceInfo>> ListAllVoicesAsync(CancellationToken ct)
    {
        var voices = new List<LocalVoiceInfo>();
        var modules = (await CommandAsync("LIST OUTPUT_MODULES", ct)).Lines.SkipLast(1).ToList();
        foreach (var module in modules)
        {
            try
            {
                await CommandAsync($"SET self OUTPUT_MODULE {module}", ct);
                var lines = (await CommandAsync("LIST SYNTHESIS_VOICES", ct)).Lines.SkipLast(1);
                foreach (var line in lines)
                {
                    // NAME \t LANGUAGE \t VARIANT
                    var cols = line.Split('\t');
                    if (cols.Length < 2 || string.IsNullOrWhiteSpace(cols[0])) continue;
                    var variant = cols.Length > 2 ? cols[2] : "none";
                    // espeak-ng lists ~70 variants per language ("Bulgarian+Adam"); keep the base voices.
                    if (module == LinuxSpeech.EspeakModule && variant != "none") continue;
                    voices.Add(new LocalVoiceInfo(
                        LinuxSpeech.DisplayName(module, cols[0]), cols[1],
                        LinuxSpeech.GenderFromVariant(variant), module, cols[0]));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* a broken module must not hide the others */ }
        }
        return voices;
    }

    public async Task ConfigureAsync(LocalVoiceInfo? voice, string? languageIso, int rate, CancellationToken ct)
    {
        if (voice?.Module != null && voice.EngineVoice != null)
        {
            await CommandAsync($"SET self OUTPUT_MODULE {voice.Module}", ct);
            await CommandAsync($"SET self SYNTHESIS_VOICE {voice.EngineVoice}", ct);
        }
        else if (!string.IsNullOrEmpty(languageIso))
        {
            // No voice chosen: the server picks the module configured for the language
            // (BGMTTS registers itself as LanguageDefaultModule "bg").
            await CommandAsync($"SET self LANGUAGE {languageIso}", ct);
        }
        await CommandAsync($"SET self RATE {Math.Clamp(rate, -100, 100)}", ct);
    }

    public async Task SpeakAsync(string text, CancellationToken ct)
    {
        await CommandAsync("SPEAK", ct, expectedCode: 230);

        // Message body: CRLF lines, a line starting with "." is escaped as "..", terminated by ".".
        var body = new StringBuilder();
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            body.Append(line.StartsWith('.') ? "." + line : line).Append("\r\n");
        body.Append('.');

        var queued = await CommandAsync(body.ToString(), ct, expectedCode: 225);
        var messageId = queued.Lines.Count > 1 ? queued.Lines[0] : "";
        _currentMessageId = messageId;
        var end = _messageEnds.GetOrAdd(messageId, _ => NewEnd());

        try
        {
            if (!await end.Task.WaitAsync(ct))
                throw new OperationCanceledException(ct);
        }
        finally
        {
            _messageEnds.TryRemove(messageId, out _);
            _currentMessageId = null;
        }
    }

    public void Pause() => Fire("PAUSE self");
    public void Resume() => Fire("RESUME self");

    public void Stop()
    {
        Fire("CANCEL self");
        var id = _currentMessageId;
        if (id != null && _messageEnds.TryGetValue(id, out var end))
            end.TrySetResult(false);
    }

    private void Fire(string command) => _ = CommandAsync(command, CancellationToken.None).ContinueWith(
        t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

    private static TaskCompletionSource<bool> NewEnd() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task<Reply> CommandAsync(string command, CancellationToken ct, int? expectedCode = null)
    {
        await _commandLock.WaitAsync(ct);
        try
        {
            var tcs = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _pendingReply, tcs);
            var bytes = Encoding.UTF8.GetBytes(command + "\r\n");
            await _stream.WriteAsync(bytes, ct);

            var reply = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            if (expectedCode is { } code ? reply.Code != code : reply.Code >= 300)
                throw new InvalidOperationException($"Speech Dispatcher: {reply.Code} {reply.Lines.LastOrDefault()} ({command.Split('\r')[0]})");
            return reply;
        }
        finally
        {
            _commandLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            using var reader = new StreamReader(_stream, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            var lines = new List<string>();
            while (await reader.ReadLineAsync() is { } line)
            {
                // "NNN-text" continues a reply, "NNN text" ends it.
                if (line.Length < 4 || !int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code))
                    continue;
                lines.Add(line[4..]);
                if (line[3] == '-') continue;

                var reply = new Reply(code, lines);
                lines = [];
                if (code is >= 700 and < 800)
                    OnEvent(code, reply.Lines.Count > 0 ? reply.Lines[0] : "");
                else
                    Interlocked.Exchange(ref _pendingReply, null)?.TrySetResult(reply);
            }
        }
        catch
        {
            // connection closed
        }
        finally
        {
            Interlocked.Exchange(ref _pendingReply, null)?.TrySetException(new IOException("Speech Dispatcher closed the connection."));
            foreach (var end in _messageEnds.Values)
                end.TrySetException(new IOException("Speech Dispatcher closed the connection."));
        }
    }

    private void OnEvent(int code, string messageId)
    {
        // 702 END, 703 CANCELED; 701 BEGIN, 704 PAUSED, 705 RESUMED and 700 INDEX MARK are ignored.
        if (code is not (702 or 703) || string.IsNullOrEmpty(messageId)) return;
        // Record it even if SpeakAsync has not registered yet (the event can beat the 225 reply's continuation).
        _messageEnds.GetOrAdd(messageId, _ => NewEnd()).TrySetResult(code == 702);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_currentMessageId != null)
                await CommandAsync("CANCEL self", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch { /* ignore */ }
        try
        {
            await _stream.WriteAsync("QUIT\r\n"u8.ToArray());
        }
        catch { /* ignore */ }
        _socket.Dispose();
        _stream.Dispose();
        try { await _readLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        // _commandLock is not disposed: a fire-and-forget Pause/Stop may still be releasing it.
    }
}

/// <summary>Fallback without Speech Dispatcher: one <c>espeak-ng</c> process per utterance.</summary>
[SupportedOSPlatform("linux")]
internal sealed class EspeakPlayer(LocalVoiceInfo? voice, string? languageIso, int rate) : ILinuxSpeechPlayer
{
    private const int SIGSTOP = 19, SIGCONT = 18;

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    private Process? _process;

    public static bool IsAvailable()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("espeak-ng", "--version")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
            });
            return p != null && p.WaitForExit(3000) && p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private string VoiceArgument()
    {
        if (voice is { Module: LinuxSpeech.EspeakModule, EngineVoice: { } v }) return v;
        // A voice of another engine (e.g. BGMTTS) can't be used here: fall back to its language.
        var culture = voice?.Culture ?? languageIso ?? "en";
        var dash = culture.IndexOf('-');
        return (dash > 0 ? culture[..dash] : culture).ToLowerInvariant();
    }

    public async Task SpeakAsync(string text, CancellationToken ct)
    {
        // espeak-ng default is 175 words/min; -10..10 maps to 0.5×..2×.
        var wpm = (int)Math.Round(175 * Math.Pow(2, Math.Clamp(rate, -10, 10) / 10.0));
        var psi = new ProcessStartInfo("espeak-ng")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var arg in new[] { "-v", VoiceArgument(), "-s", wpm.ToString(CultureInfo.InvariantCulture), "--stdin" })
            psi.ArgumentList.Add(arg);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("espeak-ng could not be started.");
        _process = p;
        try
        {
            await p.StandardInput.WriteAsync(text);
            p.StandardInput.Close();
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            Stop();
            throw;
        }
        finally
        {
            _process = null;
        }
        ct.ThrowIfCancellationRequested();
    }

    public void Pause() => Signal(SIGSTOP);
    public void Resume() => Signal(SIGCONT);

    public void Stop()
    {
        var p = _process;
        if (p == null) return;
        try
        {
            Signal(SIGCONT); // a stopped process can't act on the kill until it is continued
            p.Kill();
        }
        catch { /* already exited */ }
    }

    private void Signal(int sig)
    {
        var p = _process;
        if (p == null) return;
        try { kill(p.Id, sig); } catch { /* ignore */ }
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        return ValueTask.CompletedTask;
    }
}
