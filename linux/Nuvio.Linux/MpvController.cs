using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json.Linq;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class MpvTrack
{
    public int Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public bool Selected { get; set; }
    public bool External { get; set; }
    public string DisplayLabel
    {
        get
        {
            string name = !string.IsNullOrWhiteSpace(Title) ? Title
                : (!string.IsNullOrWhiteSpace(Language) ? Language.ToUpperInvariant() : $"{Type} {Id}");
            return External ? $"{name} (external)" : name;
        }
    }
}

public sealed class MpvChapter
{
    public string Title { get; set; } = string.Empty;
    public double TimeSeconds { get; set; }
}

/// <summary>
/// Launches mpv as an external player window and controls it over mpv's JSON IPC
/// socket. This avoids embedding native video surfaces in Avalonia and gives the
/// Linux port mpv's VAAPI/Vulkan decode, subtitles and network buffering.
/// </summary>
public sealed class MpvController : IDisposable
{
    private readonly Process _process;
    private readonly string _socketPath;
    private readonly object _writeLock = new object();
    private Socket _socket;
    private StreamWriter _writer;
    private readonly List<string> _pendingCommands = new();
    private volatile bool _disposed;
    private readonly TaskCompletionSource<int> _exitTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public event Action<double, double> ProgressChanged;
    public event Action<List<MpvTrack>> TracksChanged;
    public event Action<List<MpvChapter>> ChaptersChanged;

    public double PositionSeconds { get; private set; }
    public double DurationSeconds { get; private set; }
    public bool Paused { get; private set; }
    public List<MpvTrack> Tracks { get; private set; } = new();
    public List<MpvChapter> Chapters { get; private set; } = new();
    public Task<int> ExitTask => _exitTcs.Task;
    public bool HasExited => _process == null || _process.HasExited;

    public MpvController(string streamUrl, double startSeconds, string title)
    {
        _socketPath = Path.Combine(Path.GetTempPath(), "nuvio-mpv-" + Guid.NewGuid().ToString("N") + ".sock");
        try { if (File.Exists(_socketPath)) File.Delete(_socketPath); } catch { }

        string exe = FindMpv();
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = false
        };
        foreach (var arg in BuildArguments(streamUrl, startSeconds, title)) psi.ArgumentList.Add(arg);

        _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _process.Exited += (_, _) =>
        {
            try
            {
                int code = 0;
                try { code = _process.ExitCode; } catch { }
                _exitTcs.TrySetResult(code);
            }
            catch
            {
                _exitTcs.TrySetResult(-1);
            }
        };
        _process.Start();
        _ = Task.Run(IpcLoopAsync);
    }

    private static string FindMpv()
    {
        if (!OperatingSystem.IsLinux()) return "mpv";
        string pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir, "mpv");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return "mpv";
    }

    private List<string> BuildArguments(string streamUrl, double startSeconds, string title)
    {
        var settings = SettingsService.Instance.Settings;
        string font = string.IsNullOrWhiteSpace(settings.SubtitleFontFamily) || string.Equals(settings.SubtitleFontFamily, "Segoe UI", StringComparison.OrdinalIgnoreCase)
            ? "sans-serif"
            : settings.SubtitleFontFamily;
        string langList = BuildLanguagePreferenceList();
        double shadowOffset = string.Equals(settings.SubtitleShadowStrength, "Strong", StringComparison.OrdinalIgnoreCase) ? 3.0
            : (string.Equals(settings.SubtitleShadowStrength, "Off", StringComparison.OrdinalIgnoreCase) ? 0.0 : 1.5);
        var args = new List<string>
        {
            "--force-window=yes",
            "--keep-open=no",
            "--idle=no",
            "--no-terminal",
            "--osc=yes",
            "--osd-level=1",
            "--input-default-bindings=yes",
            "--input-ipc-server=" + _socketPath,
            "--cache=yes",
            "--cache-secs=" + Math.Max(1, settings.NetworkBufferSeconds),
            "--demuxer-max-bytes=64MiB",
            "--demuxer-max-back-bytes=16MiB",
            "--network-timeout=30",
            "--user-agent=" + AppInfo.UserAgent,
            "--alang=" + langList,
            "--slang=" + langList,
            "--sub-font=" + font,
            "--sub-font-size=" + Math.Max(24, Math.Min(72, settings.SubtitleFontSize + 20)),
            "--sub-color=" + ToMpvColor(settings.SubtitleTextColor, "#FFFFFFFF"),
            "--sub-back-color=" + ToMpvColor(settings.SubtitleBackgroundColor, "#B3000000"),
            "--sub-outline-color=" + ToMpvColor(settings.SubtitleOutlineColor, "#FF000000"),
            "--sub-border-size=" + Math.Max(0, Math.Min(6, settings.SubtitleOutlineThickness)).ToString("0.##", CultureInfo.InvariantCulture),
            "--sub-shadow-offset=" + shadowOffset.ToString("0.##", CultureInfo.InvariantCulture),
            "--sub-delay=" + (settings.SubtitleDelayMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture),
            "--audio-delay=" + (settings.AudioDelayMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture),
            "--title=Nuvio - " + (string.IsNullOrWhiteSpace(title) ? "Player" : title),
            "--autofit=80%x80%"
        };
        if (settings.LinuxStartMpvFullscreen) args.Add("--fs");
        if (settings.HardwareDecoding) args.Add("--hwdec=auto-safe");
        else args.Add("--hwdec=no");
        if (startSeconds >= 5) args.Add("--start=" + startSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        args.Add("--");
        args.Add(streamUrl);
        return args;
    }

    private static string ToMpvColor(string hex, string fallback)
    {
        try
        {
            string value = (hex ?? string.Empty).Trim().TrimStart('#');
            if (value.Length == 6) return "#FF" + value.ToUpperInvariant();
            if (value.Length == 8) return "#" + value.ToUpperInvariant();
        }
        catch
        {
        }
        return fallback;
    }

    private static string BuildLanguagePreferenceList()
    {
        var tokens = new List<string>();
        void Add(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string clean = value.Trim().ToLowerInvariant();
            if (!tokens.Contains(clean, StringComparer.OrdinalIgnoreCase)) tokens.Add(clean);
        }

        string pref = SettingsService.Instance.Settings.PreferredSubtitleLanguage;
        string code = null;
        if (!string.IsNullOrWhiteSpace(pref))
        {
            string normalized = pref.Trim().ToLowerInvariant();
            if (normalized.Length == 2 && normalized.All(char.IsLetter)) code = normalized;
        }
        if (code == null)
        {
            try
            {
                string ui = CultureInfo.CurrentUICulture?.TwoLetterISOLanguageName;
                if (!string.IsNullOrWhiteSpace(ui) && !string.Equals(ui, "iv", StringComparison.OrdinalIgnoreCase))
                    code = ui.ToLowerInvariant();
            }
            catch
            {
            }
        }
        if (string.IsNullOrWhiteSpace(code)) code = "en";

        Add(code);
        try
        {
            var ci = CultureInfo.GetCultureInfo(code);
            Add(ci.TwoLetterISOLanguageName);
            Add(ci.ThreeLetterISOLanguageName);
            string english = ci.EnglishName ?? string.Empty;
            int paren = english.IndexOf('(');
            if (paren > 0) english = english.Substring(0, paren);
            Add(english);
            var bibAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["fr"] = "fre", ["de"] = "ger", ["nl"] = "dut", ["zh"] = "chi",
                ["cs"] = "cze", ["el"] = "gre", ["ro"] = "rum", ["sk"] = "slo",
                ["is"] = "ice", ["ms"] = "may", ["fa"] = "per", ["mk"] = "mac",
                ["sq"] = "alb", ["hy"] = "arm", ["eu"] = "baq", ["ka"] = "geo",
                ["cy"] = "wel"
            };
            if (bibAliases.TryGetValue(ci.TwoLetterISOLanguageName, out var bib)) Add(bib);
        }
        catch
        {
        }
        if (tokens.Count == 0) Add("en");
        return string.Join(",", tokens.Take(4));
    }

    private async Task IpcLoopAsync()
    {
        try
        {
            for (int i = 0; i < 80 && !_disposed; i++)
            {
                if (_process.HasExited) return;
                if (File.Exists(_socketPath))
                {
                    try
                    {
                        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath));
                        _socket = socket;
                        var stream = new NetworkStream(socket, ownsSocket: true);
                        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                        break;
                    }
                    catch
                    {
                        try { _socket?.Dispose(); } catch { }
                        _socket = null;
                    }
                }
                await Task.Delay(100);
            }
            if (_socket == null || _writer == null) return;

            lock (_writeLock)
            {
                foreach (string queued in _pendingCommands)
                {
                    try { _writer.WriteLine(queued); } catch { }
                }
                _pendingCommands.Clear();
                try { _writer.Flush(); } catch { }
            }

            SendCommand("observe_property", 1, "time-pos");
            SendCommand("observe_property", 2, "duration");
            SendCommand("observe_property", 3, "pause");
            SendCommand("observe_property", 4, "media-title");
            SendCommand("observe_property", 5, "track-list");
            SendCommand("observe_property", 6, "chapter-list");

            using var reader = new StreamReader(new NetworkStream(_socket, ownsSocket: false), Encoding.UTF8);
            while (!_disposed)
            {
                string line = await reader.ReadLineAsync();
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var obj = JObject.Parse(line);
                    string evt = obj["event"]?.ToString();
                    if (evt == "property-change")
                    {
                        string name = obj["name"]?.ToString();
                        var data = obj["data"];
                        if (name == "time-pos" && data != null && data.Type == JTokenType.Float)
                        {
                            PositionSeconds = data.Value<double>();
                            ProgressChanged?.Invoke(PositionSeconds, DurationSeconds);
                        }
                        else if (name == "time-pos" && data != null && data.Type == JTokenType.Integer)
                        {
                            PositionSeconds = data.Value<double>();
                            ProgressChanged?.Invoke(PositionSeconds, DurationSeconds);
                        }
                        else if (name == "duration" && data != null && (data.Type == JTokenType.Float || data.Type == JTokenType.Integer))
                        {
                            DurationSeconds = data.Value<double>();
                            ProgressChanged?.Invoke(PositionSeconds, DurationSeconds);
                        }
                        else if (name == "pause" && data != null && data.Type == JTokenType.Boolean)
                        {
                            Paused = data.Value<bool>();
                        }
                        else if (name == "track-list" && data is JArray trackArray)
                        {
                            var list = new List<MpvTrack>();
                            foreach (var token in trackArray.OfType<JObject>())
                            {
                                int id = token.Value<int?>("id") ?? -1;
                                if (id < 0) continue;
                                list.Add(new MpvTrack
                                {
                                    Id = id,
                                    Type = token.Value<string>("type") ?? string.Empty,
                                    Title = token.Value<string>("title") ?? string.Empty,
                                    Language = token.Value<string>("lang") ?? string.Empty,
                                    Selected = token.Value<bool?>("selected") ?? false,
                                    External = token.Value<bool?>("external") ?? false
                                });
                            }
                            Tracks = list;
                            TracksChanged?.Invoke(list);
                        }
                        else if (name == "chapter-list" && data is JArray chapterArray)
                        {
                            var list = new List<MpvChapter>();
                            foreach (var token in chapterArray.OfType<JObject>())
                            {
                                list.Add(new MpvChapter
                                {
                                    Title = token.Value<string>("title") ?? string.Empty,
                                    TimeSeconds = token.Value<double?>("time") ?? 0
                                });
                            }
                            Chapters = list;
                            ChaptersChanged?.Invoke(list);
                        }
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    public void SendCommand(params object[] command)
    {
        try
        {
            if (_disposed) return;
            var payload = new JObject { ["command"] = new JArray(command) };
            string line = payload.ToString(Newtonsoft.Json.Formatting.None);
            lock (_writeLock)
            {
                if (_writer == null)
                {
                    if (_pendingCommands.Count < 500) _pendingCommands.Add(line);
                    return;
                }
                _writer.WriteLine(line);
                _writer.Flush();
            }
        }
        catch
        {
        }
    }

    public void CyclePause() => SendCommand("cycle", "pause");
    public void SeekRelative(double seconds) => SendCommand("seek", seconds, "relative");
    public void SeekAbsolute(double seconds) => SendCommand("seek", seconds, "absolute");
    public void AdjustVolume(int delta) => SendCommand("add", "volume", delta);
    public void ToggleMute() => SendCommand("cycle", "mute");
    public void ToggleSubtitleVisibility() => SendCommand("cycle", "sub-visibility");
    public void CycleSubtitle() => SendCommand("cycle", "sub");
    public void CycleAudio() => SendCommand("cycle", "audio");
    public void ToggleFullscreen() => SendCommand("cycle", "fullscreen");
    public void ShowText(string text, int durationMs = 2000) => SendCommand("show-text", text ?? string.Empty, Math.Max(500, durationMs));
    public void SetSubtitleDelay(double seconds) => SendCommand("set_property", "sub-delay", seconds);
    public void SetAudioDelay(double seconds) => SendCommand("set_property", "audio-delay", seconds);
    public void SetAudioTrack(int id) => SendCommand("set_property", "aid", id);
    public void SetSubtitleTrack(int id) => SendCommand("set_property", "sid", id >= 0 ? (object)id : "no");
    public void AddSubtitleFile(string url, string title, string language, bool select)
        => SendCommand("sub-add", url ?? string.Empty, select ? "select" : "auto", title ?? string.Empty, language ?? string.Empty);
    public void Quit() => SendCommand("quit");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { SendCommand("quit"); } catch { }
        try { _writer?.Dispose(); } catch { }
        try { _socket?.Dispose(); } catch { }
        try
        {
            if (_process != null && !_process.HasExited)
            {
                if (!_process.WaitForExit(800)) _process.Kill(entireProcessTree: true);
            }
        }
        catch { }
        try { if (File.Exists(_socketPath)) File.Delete(_socketPath); } catch { }
    }
}
