using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json.Linq;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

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
    private volatile bool _disposed;
    private readonly TaskCompletionSource<int> _exitTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public event Action<double, double> ProgressChanged;

    public double PositionSeconds { get; private set; }
    public double DurationSeconds { get; private set; }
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
            "--cache-secs=" + Math.Max(1, SettingsService.Instance.Settings.NetworkBufferSeconds),
            "--demuxer-max-bytes=64MiB",
            "--demuxer-max-back-bytes=16MiB",
            "--network-timeout=30",
            "--user-agent=" + AppInfo.UserAgent,
            "--alang=en,eng",
            "--slang=en,eng",
            "--sub-font-size=" + Math.Max(24, Math.Min(72, SettingsService.Instance.Settings.SubtitleFontSize + 20)),
            "--title=Nuvio - " + (string.IsNullOrWhiteSpace(title) ? "Player" : title),
            "--autofit=80%x80%"
        };
        if (SettingsService.Instance.Settings.LinuxStartMpvFullscreen) args.Add("--fs");
        if (SettingsService.Instance.Settings.HardwareDecoding) args.Add("--hwdec=auto-safe");
        else args.Add("--hwdec=no");
        if (startSeconds >= 5) args.Add("--start=" + startSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        args.Add("--");
        args.Add(streamUrl);
        return args;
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

            SendCommand("observe_property", 1, "time-pos");
            SendCommand("observe_property", 2, "duration");
            SendCommand("observe_property", 3, "pause");
            SendCommand("observe_property", 4, "media-title");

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
            if (_writer == null || _disposed) return;
            var payload = new JObject { ["command"] = new JArray(command) };
            lock (_writeLock)
            {
                _writer.WriteLine(payload.ToString(Newtonsoft.Json.Formatting.None));
                _writer.Flush();
            }
        }
        catch
        {
        }
    }

    public void CyclePause() => SendCommand("cycle", "pause");
    public void SeekRelative(double seconds) => SendCommand("seek", seconds, "relative");
    public void AdjustVolume(int delta) => SendCommand("add", "volume", delta);
    public void ToggleMute() => SendCommand("cycle", "mute");
    public void ToggleSubtitleVisibility() => SendCommand("cycle", "sub-visibility");
    public void CycleSubtitle() => SendCommand("cycle", "sub");
    public void CycleAudio() => SendCommand("cycle", "audio");
    public void ToggleFullscreen() => SendCommand("cycle", "fullscreen");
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
