using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace AITrans.Services;

/// <summary>
/// Finds a locally installed Piper (https://github.com/OHF-Voice/piper1-gpl) and its voice models
/// (<c>*.onnx</c> with a <c>*.onnx.json</c> next to it).
/// </summary>
[SupportedOSPlatform("linux")]
internal static class PiperSpeech
{
    public const string Module = "piper";

    // Some models have hundreds of speakers (libritts: 904): those are offered with the default one only.
    private const int MaxListedSpeakers = 20;

    private static string DataHome
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            return !string.IsNullOrEmpty(dir) ? dir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }
    }

    /// <summary>Path of the Piper program, or null if it is not installed.</summary>
    public static string? FindExecutable()
    {
        var candidates = new List<string?> { FindOnPath("piper-tts") };
        try
        {
            // Python virtual environments such as ~/.local/share/piper-venv, or the unpacked binary release.
            foreach (var dir in Directory.EnumerateDirectories(DataHome, "piper*").Order(StringComparer.Ordinal))
            {
                candidates.Add(Path.Combine(dir, "bin", "piper"));
                candidates.Add(Path.Combine(dir, "venv", "bin", "piper"));
                candidates.Add(Path.Combine(dir, "piper"));
            }
        }
        catch { /* no such folder */ }

        // Last, because "piper" may also be the unrelated gaming-mouse configuration tool.
        var onPath = FindOnPath("piper");
        if (onPath != null && !IsMouseTool(onPath)) candidates.Add(onPath);

        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, name))
            .FirstOrDefault(File.Exists);

    private static bool IsMouseTool(string path)
    {
        try
        {
            using var reader = new StreamReader(path);
            var buffer = new char[8192];
            var head = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
            return head.StartsWith("#!", StringComparison.Ordinal)
                   && (head.Contains("gi.repository", StringComparison.Ordinal)
                       || head.Contains("ratbag", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>The first available audio player with the arguments that go before the file name.</summary>
    public static (string Path, string[] Args)? FindAudioPlayer()
    {
        // The short latency keeps Pause responsive: buffered sound still plays after the process is stopped.
        // The sound server remembers the volume per client name: an own name keeps it apart from other uses of paplay.
        if (FindOnPath("paplay") is { } paplay) return (paplay, ["--client-name=AITrans", "--latency-msec=100"]);
        if (FindOnPath("pw-play") is { } pwPlay) return (pwPlay, []);
        if (FindOnPath("aplay") is { } aplay) return (aplay, ["-q"]);
        if (FindOnPath("ffplay") is { } ffplay) return (ffplay, ["-nodisp", "-autoexit", "-loglevel", "quiet"]);
        return null;
    }

    /// <summary>Lists the installed voices; empty if Piper itself is missing.</summary>
    public static List<LocalVoiceInfo> ListVoices()
    {
        var result = new List<LocalVoiceInfo>();
        if (FindExecutable() == null) return result;

        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true };
        string[] folders =
        [
            Path.Combine(DataHome, "piper"), Path.Combine(DataHome, "piper-voices"),
            "/usr/local/share/piper-voices", "/usr/share/piper-voices",
        ];
        foreach (var folder in folders.Where(Directory.Exists))
        {
            foreach (var config in Directory.EnumerateFiles(folder, "*.onnx.json", options).Order(StringComparer.Ordinal))
            {
                var model = config[..^".json".Length];
                if (!File.Exists(model)) continue;
                try { AddVoices(result, model, config); }
                catch { /* a broken model must not hide the others */ }
            }
        }
        return result;
    }

    private static void AddVoices(List<LocalVoiceInfo> result, string model, string config)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(config));
        var root = doc.RootElement;
        var name = Path.GetFileNameWithoutExtension(model);

        string? code = null;
        if (root.TryGetProperty("language", out var language) && language.TryGetProperty("code", out var c))
            code = c.GetString();
        if (string.IsNullOrEmpty(code) && Regex.Match(name, "^[a-z]{2,3}_[A-Z]{2}(?=-)") is { Success: true } m)
            code = m.Value;
        if (string.IsNullOrEmpty(code) && root.TryGetProperty("espeak", out var espeak) && espeak.TryGetProperty("voice", out var v))
            code = v.GetString();
        var culture = (code ?? "").Replace('_', '-');

        if (root.TryGetProperty("speaker_id_map", out var map) && map.ValueKind == JsonValueKind.Object)
        {
            var speakers = map.EnumerateObject().Select(s => (s.Name, Id: s.Value.GetInt32())).OrderBy(s => s.Id).ToList();
            if (speakers.Count is > 1 and <= MaxListedSpeakers)
            {
                foreach (var (speaker, id) in speakers)
                    result.Add(new LocalVoiceInfo(
                        LinuxSpeech.DisplayName(Module, $"{name} {speaker}"), culture,
                        LinuxSpeech.GenderFromVariant(speaker), Module, model, id));
                return;
            }
        }
        result.Add(new LocalVoiceInfo(LinuxSpeech.DisplayName(Module, name), culture, "", Module, model));
    }

    /// <summary>The model's own duration multiplier, which an explicit <c>--length_scale</c> replaces.</summary>
    public static double DefaultLengthScale(string model)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(model + ".json"));
            return doc.RootElement.GetProperty("inference").GetProperty("length_scale").GetDouble();
        }
        catch
        {
            return 1.0;
        }
    }

    /// <summary>
    /// Splits text into sentences, one per line of Piper's input, so the first one is heard while the
    /// next ones are still being synthesized. Parts without letters or digits are dropped.
    /// </summary>
    public static List<string> SplitSentences(string text) =>
        // Western sentence ends need a following space and skip short abbreviations ("Mr.", "г.");
        // Chinese and Japanese ones have no space after them.
        Regex.Split(text, @"[\r\n]+|(?<=[.!?…][""'»”’)\]]*)(?<!\b\p{L}{1,3}\.)\s+|(?<=[。！？][」』）]*)(?![。！？」』）])")
            .Select(s => s.Trim())
            .Where(s => s.Any(char.IsLetterOrDigit))
            .ToList();
}

/// <summary>
/// Speaks with one long-running Piper process (the model is loaded once): it reads a sentence per line and
/// writes a WAV file for each, which is then played with the system's audio player.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class PiperPlayer : ILinuxSpeechPlayer
{
    private const int SIGSTOP = 19, SIGCONT = 18;

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    private readonly Process _piper;
    private readonly string _workDir;
    private readonly (string Path, string[] Args) _audio;
    private readonly Channel<string> _wavFiles = Channel.CreateUnbounded<string>();
    private readonly Queue<string> _lastOutput = new();

    private readonly object _playLock = new();
    private Process? _playing;
    private bool _paused;
    private bool _stopped;

    public PiperPlayer(LocalVoiceInfo voice, int rate)
    {
        var executable = PiperSpeech.FindExecutable()
            ?? throw new InvalidOperationException("Piper не е намерен.");
        _audio = PiperSpeech.FindAudioPlayer()
            ?? throw new InvalidOperationException("Няма програма за възпроизвеждане на звук (paplay, pw-play, aplay или ffplay).");

        _workDir = Directory.CreateTempSubdirectory("aitrans-piper-").FullName;
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = _workDir,
        };
        psi.Environment["PYTHONUTF8"] = "1";
        // These spellings are accepted by both the Python package and the older C++ release.
        foreach (var arg in new[] { "--model", voice.EngineVoice!, "--output_dir", _workDir })
            psi.ArgumentList.Add(arg);
        if (voice.SpeakerId is { } speaker)
        {
            psi.ArgumentList.Add("--speaker");
            psi.ArgumentList.Add(speaker.ToString(CultureInfo.InvariantCulture));
        }
        if (rate != 0)
        {
            // Duration multiplier: -10..10 maps to 0.5×..2× speed, as with espeak-ng.
            var scale = PiperSpeech.DefaultLengthScale(voice.EngineVoice!) * Math.Pow(2, -Math.Clamp(rate, -10, 10) / 10.0);
            psi.ArgumentList.Add("--length_scale");
            psi.ArgumentList.Add(scale.ToString("0.###", CultureInfo.InvariantCulture));
        }

        try
        {
            _piper = Process.Start(psi) ?? throw new InvalidOperationException("Piper не можа да се стартира.");
        }
        catch
        {
            DeleteWorkDir();
            throw;
        }
        _ = ReadOutputAsync();
    }

    /// <summary>Piper reports each finished file: on stderr (Python) or on stdout (C++).</summary>
    private async Task ReadOutputAsync()
    {
        async Task ReadAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                var start = line.IndexOf(_workDir + "/", StringComparison.Ordinal);
                var end = line.LastIndexOf(".wav", StringComparison.Ordinal);
                if (start >= 0 && end > start)
                    _wavFiles.Writer.TryWrite(line[start..(end + ".wav".Length)]);
                else
                    lock (_lastOutput)
                    {
                        _lastOutput.Enqueue(line);
                        if (_lastOutput.Count > 5) _lastOutput.Dequeue();
                    }
            }
        }

        try { await Task.WhenAll(ReadAsync(_piper.StandardError), ReadAsync(_piper.StandardOutput)); }
        catch { /* the process was killed */ }
        _wavFiles.Writer.TryComplete();
    }

    public async Task SpeakAsync(string text, CancellationToken ct)
    {
        var sentences = PiperSpeech.SplitSentences(text);
        try
        {
            foreach (var sentence in sentences)
                await _piper.StandardInput.WriteLineAsync(sentence.AsMemory(), ct);
            await _piper.StandardInput.FlushAsync(ct);
        }
        catch (IOException)
        {
            // Piper has exited: the loop below reports why.
        }

        for (var i = 0; i < sentences.Count; i++)
        {
            string wav;
            try
            {
                wav = await _wavFiles.Reader.ReadAsync(ct);
            }
            catch (ChannelClosedException)
            {
                ct.ThrowIfCancellationRequested();
                string details;
                lock (_lastOutput) details = string.Join("\n", _lastOutput);
                throw new InvalidOperationException($"Piper спря неочаквано. {details}".Trim());
            }
            await PlayAsync(wav, ct);
            try { File.Delete(wav); } catch { /* removed with the folder */ }
        }
    }

    private async Task PlayAsync(string wav, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(_audio.Path) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var arg in _audio.Args) psi.ArgumentList.Add(arg);
        psi.ArgumentList.Add(wav);

        Process p;
        lock (_playLock)
        {
            if (_stopped) throw new OperationCanceledException(ct);
            p = Process.Start(psi) ?? throw new InvalidOperationException($"{_audio.Path} could not be started.");
            _playing = p;
            // Paused between two sentences: hold the next one until Resume.
            if (_paused) Signal(p, SIGSTOP);
        }

        using (p)
        {
            try
            {
                var error = await p.StandardError.ReadToEndAsync(ct);
                await p.WaitForExitAsync(ct);
                ct.ThrowIfCancellationRequested();
                if (p.ExitCode != 0)
                    throw new InvalidOperationException($"{Path.GetFileName(_audio.Path)}: {error.Trim()}");
            }
            catch (OperationCanceledException)
            {
                Kill(p);
                throw;
            }
            finally
            {
                lock (_playLock) _playing = null;
            }
        }
    }

    public void Pause()
    {
        lock (_playLock)
        {
            _paused = true;
            if (_playing != null) Signal(_playing, SIGSTOP);
        }
    }

    public void Resume()
    {
        lock (_playLock)
        {
            _paused = false;
            if (_playing != null) Signal(_playing, SIGCONT);
        }
    }

    public void Stop()
    {
        lock (_playLock)
        {
            _stopped = true;
            if (_playing != null) Kill(_playing);
        }
        Kill(_piper);
    }

    private static void Signal(Process p, int sig)
    {
        try { if (!p.HasExited) kill(p.Id, sig); } catch { /* already exited */ }
    }

    // SIGKILL also ends a process that is stopped by Pause.
    private static void Kill(Process p)
    {
        try { p.Kill(); } catch { /* already exited */ }
    }

    public async ValueTask DisposeAsync()
    {
        Stop();
        // Wait for the exit, so that no new file appears while the folder is being deleted.
        try { await _piper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        _piper.Dispose();
        DeleteWorkDir();
    }

    private void DeleteWorkDir()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch { /* left to the system's temp cleanup */ }
    }
}
