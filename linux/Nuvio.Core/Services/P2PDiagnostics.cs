using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Nuvio.Core.Services
{
    /// <summary>Portable diagnostics log used by the Linux/desktop port.</summary>
    public static class P2PDiagnostics
    {
        private static readonly object _lock = new object();
        private const long MaxLogBytes = 2 * 1024 * 1024;
        private static volatile bool _verboseImageLog;
        private static Timer _imageBurstTimer;
        private static int _imageBurstGeneration;

        public static bool VerboseImageLog
        {
            get => _verboseImageLog;
            set => _verboseImageLog = value;
        }

        public static string LogPath => Path.Combine(AppPaths.StateDir, "p2p-startup.log");

        public static void Log(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            try
            {
                AppPaths.EnsureCreated();
                string path = LogPath;
                lock (_lock)
                {
                    try
                    {
                        var info = new FileInfo(path);
                        if (info.Exists && info.Length > MaxLogBytes)
                        {
                            string old = path + ".old";
                            try
                            {
                                if (File.Exists(old)) File.Delete(old);
                                File.Move(path, old);
                            }
                            catch
                            {
                                try { File.Delete(path); } catch { }
                            }
                        }
                    }
                    catch { }
                    File.AppendAllText(path, $"{DateTimeOffset.Now:HH:mm:ss.fff} {message}{Environment.NewLine}", Encoding.UTF8);
                }
            }
            catch
            {
            }
            Debug.WriteLine("[Nuvio] " + message);
        }

        public static void LogMemory(string tag)
        {
            try
            {
                long gc = GC.GetTotalMemory(false);
                long ws = Process.GetCurrentProcess().WorkingSet64;
                Log($"[mem] {tag} managed={gc / (1024 * 1024)}MB workingSet={ws / (1024 * 1024)}MB");
            }
            catch
            {
            }
        }

        public static void LogException(string tag, Exception ex)
        {
            if (ex == null)
            {
                Log($"[error] {tag} (null)");
                return;
            }
            string text;
            try { text = ex.ToString(); } catch { text = ex.GetType().Name + ": " + ex.Message; }
            if (text.Length > 4000) text = text.Substring(0, 4000) + "...";
            Log($"[error] {tag} {text}");
        }

        public static void LogImageEvent(string tag, string url, bool opened, int pixelWidth, int pixelHeight, long elapsedMs, string error)
        {
            string clean = string.IsNullOrEmpty(url) ? "(null)" : url;
            int q = clean.IndexOf('?');
            if (q >= 0) clean = clean.Substring(0, q);
            string err = string.IsNullOrEmpty(error) ? string.Empty : " err=" + error;
            Log($"[img] {tag} {(opened ? "opened" : "FAILED")} {clean} {pixelWidth}x{pixelHeight} in {elapsedMs}ms{err}");
        }

        public static void BeginImageLogBurst(int durationMs = 10000)
        {
            int gen = Interlocked.Increment(ref _imageBurstGeneration);
            _verboseImageLog = true;
            try
            {
                _imageBurstTimer?.Dispose();
                _imageBurstTimer = new Timer(_ =>
                {
                    if (gen == _imageBurstGeneration && !DiagFlags.LogAllImageEvents)
                        _verboseImageLog = false;
                }, null, Math.Max(1000, durationMs), Timeout.Infinite);
            }
            catch
            {
            }
        }

        public static void SetVerboseImageLog(bool enabled)
        {
            Interlocked.Increment(ref _imageBurstGeneration);
            try { _imageBurstTimer?.Dispose(); _imageBurstTimer = null; } catch { }
            _verboseImageLog = enabled;
        }

        public static void StartHeartbeat(string tag, int durationMs = 8000, int intervalMs = 250)
        {
            LogMemory($"{tag} heartbeat start");
            var start = DateTime.UtcNow;
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        await System.Threading.Tasks.Task.Delay(intervalMs);
                        long ms = (long)(DateTime.UtcNow - start).TotalMilliseconds;
                        LogMemory($"{tag} hb t={ms}");
                        if (ms >= durationMs) break;
                    }
                }
                catch { }
            });
        }

        public static void TrimMemoryIfUnderPressure(string tag, bool includeMedium = false)
        {
            try
            {
                long ws = Process.GetCurrentProcess().WorkingSet64;
                if (ws > 700L * 1024 * 1024)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                }
                LogMemory($"{tag} trim-check");
            }
            catch
            {
            }
        }

        public static void ForceFullCollect(string tag)
        {
            try
            {
                LogMemory($"{tag} pre-gc");
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                LogMemory($"{tag} post-gc");
            }
            catch
            {
            }
        }
    }
}
