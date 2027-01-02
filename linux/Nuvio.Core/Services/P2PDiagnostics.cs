using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nuvio.Core.Services
{
    /// <summary>
    /// Portable diagnostics log for the Linux/desktop port. Logging is queued
    /// to a single background writer so callers (often the UI thread) never
    /// block on disk I/O; the queue is bounded and drops excess lines.
    /// </summary>
    public static class P2PDiagnostics
    {
        private const long MaxLogBytes = 2 * 1024 * 1024;
        private const int MaxQueuedLines = 10000;
        private static volatile bool _verboseImageLog;
        private static Timer _imageBurstTimer;
        private static int _imageBurstGeneration;
        private static readonly Process _currentProcess = Process.GetCurrentProcess();

        private static readonly ConcurrentQueue<string> _queue = new ConcurrentQueue<string>();
        private static readonly SemaphoreSlim _signal = new SemaphoreSlim(0);
        private static int _queuedLines;
        private static int _writerStarted;

        public static bool VerboseImageLog
        {
            get => _verboseImageLog;
            set => _verboseImageLog = value;
        }

        public static string LogPath => Path.Combine(AppPaths.StateDir, "p2p-startup.log");

        public static void Log(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
#if DEBUG
            Debug.WriteLine("[Nuvio] " + message);
#endif
            if (Interlocked.Increment(ref _queuedLines) > MaxQueuedLines)
            {
                Interlocked.Decrement(ref _queuedLines);
                return;
            }
            _queue.Enqueue($"{DateTimeOffset.Now:HH:mm:ss.fff} {message}");
            EnsureWriter();
            try { _signal.Release(); } catch { }
        }

        private static void EnsureWriter()
        {
            if (Interlocked.Exchange(ref _writerStarted, 1) == 0)
            {
                _ = Task.Run(WriterLoopAsync);
            }
        }

        private static async Task WriterLoopAsync()
        {
            try { AppPaths.EnsureCreated(); } catch { }
            var batch = new List<string>(256);
            while (true)
            {
                await _signal.WaitAsync().ConfigureAwait(false);
                batch.Clear();
                string line;
                while (batch.Count < 500 && _queue.TryDequeue(out line))
                {
                    batch.Add(line);
                    Interlocked.Decrement(ref _queuedLines);
                }
                // Drain excess wakeups raised while we were writing.
                while (_signal.Wait(0)) { }
                if (batch.Count == 0) continue;
                try
                {
                    WriteBatch(batch);
                }
                catch
                {
                }
            }
        }

        private static void WriteBatch(List<string> batch)
        {
            string path = LogPath;
            var text = new StringBuilder();
            foreach (var line in batch) text.Append(line).Append(Environment.NewLine);
            string payload = text.ToString();
            try
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length + payload.Length > MaxLogBytes)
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
            catch
            {
            }
            File.AppendAllText(path, payload, Encoding.UTF8);
            SecureFiles.EnsurePrivateFile(path);
        }

        public static void LogMemory(string tag)
        {
            try
            {
                long gc = GC.GetTotalMemory(false);
                long ws = _currentProcess.WorkingSet64;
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
            if (!_verboseImageLog) return;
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
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        await Task.Delay(intervalMs).ConfigureAwait(false);
                        long ms = (long)(DateTime.UtcNow - start).TotalMilliseconds;
                        LogMemory($"{tag} hb t={ms}");
                        if (ms >= durationMs) break;
                    }
                }
                catch
                {
                }
            });
        }

        public static void TrimMemoryIfUnderPressure(string tag, bool includeMedium = false)
        {
            try
            {
                long ws = _currentProcess.WorkingSet64;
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
