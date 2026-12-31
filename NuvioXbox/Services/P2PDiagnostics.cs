using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;
using Windows.System.Threading;
using Windows.UI.Xaml;

namespace NuvioXbox.Services
{
    /// <summary>
    /// Lightweight diagnostics for playback/navigation/crash investigation.
    /// Writes are queued to one background writer (bounded) so UI-thread
    /// callers never block on synchronous file I/O.
    /// </summary>
    internal static class P2PDiagnostics
    {
        private static readonly object _lock = new object();
        private const long MaxLogBytes = 2 * 1024 * 1024;
        private const int MaxQueuedLines = 10000;
        private static int _heartbeatGeneration;
        private static DispatcherTimer _activeUiHeartbeat;
        private static ThreadPoolTimer _activeBgHeartbeat;
        private static int _imageLogBurstGeneration;
        private static ThreadPoolTimer _imageLogBurstTimer;
        private static readonly Lazy<string> _logPath = new Lazy<string>(
            () => Path.Combine(ApplicationData.Current.LocalFolder.Path, "p2p-startup.log"));

        private static readonly ConcurrentQueue<string> _queue = new ConcurrentQueue<string>();
        private static readonly SemaphoreSlim _signal = new SemaphoreSlim(0);
        private static int _queuedLines;
        private static int _writerStarted;

        /// <summary>When true, tile/hero images attach ImageOpened/ImageFailed logging.</summary>
        public static volatile bool VerboseImageLog;

        public static void Log(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
#if DEBUG
            System.Diagnostics.Debug.WriteLine("[P2P] " + message);
#endif
            if (Interlocked.Increment(ref _queuedLines) > MaxQueuedLines)
            {
                Interlocked.Decrement(ref _queuedLines);
                return;
            }
            _queue.Enqueue($"{DateTimeOffset.Now:HH:mm:ss.fff} {message}");
            if (Interlocked.Exchange(ref _writerStarted, 1) == 0)
            {
                _ = Task.Run(WriterLoopAsync);
            }
            try { _signal.Release(); } catch { }
        }

        private static async Task WriterLoopAsync()
        {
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
                while (_signal.Wait(0)) { }
                if (batch.Count == 0) continue;
                try { WriteBatch(batch); } catch { }
            }
        }

        private static void WriteBatch(List<string> batch)
        {
            string path = _logPath.Value;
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
        }

        public static void LogMemory(string tag)
        {
            try
            {
                ulong usage = MemoryManager.AppMemoryUsage;
                ulong limit = MemoryManager.AppMemoryUsageLimit;
                ulong expected = 0;
                try { expected = MemoryManager.ExpectedAppMemoryUsageLimit; } catch { }
                string level = MemoryManager.AppMemoryUsageLevel.ToString();
                Log($"{tag} usage={usage / (1024 * 1024)}MB limit={limit / (1024 * 1024)}MB expected={expected / (1024 * 1024)}MB level={level}");
            }
            catch (Exception ex)
            {
                Log($"[mem] {tag} failed {ex.GetType().Name}: {ex.Message}");
            }
        }

        public static void LogException(string tag, Exception ex)
        {
            if (ex == null)
            {
                Log($"[error] {tag} (null exception)");
                return;
            }
            string text;
            try { text = ex.ToString(); }
            catch { text = ex.GetType().Name + ": " + ex.Message; }
            if (text.Length > 4000) text = text.Substring(0, 4000) + "...";
            Log($"[error] {tag} {text}");
        }

        public static void LogImageEvent(string tag, string url, bool opened, int pixelWidth, int pixelHeight, long elapsedMs, string error)
        {
            if (!VerboseImageLog) return;
            string clean = SanitizeUrl(url);
            string err = string.IsNullOrEmpty(error) ? string.Empty : " err=" + error;
            Log($"[img] {tag} {(opened ? "opened" : "FAILED")} {clean} {pixelWidth}x{pixelHeight} in {elapsedMs}ms{err}");
        }

        public static void BeginImageLogBurst(int durationMs = 10000)
        {
            int gen;
            lock (_lock)
            {
                gen = ++_imageLogBurstGeneration;
                if (_imageLogBurstTimer != null)
                {
                    try { _imageLogBurstTimer.Cancel(); } catch { }
                    _imageLogBurstTimer = null;
                }
            }
            VerboseImageLog = true;
            var timer = ThreadPoolTimer.CreateTimer(t =>
            {
                try
                {
                    bool shouldClear;
                    lock (_lock)
                    {
                        shouldClear = gen == _imageLogBurstGeneration;
                        if (shouldClear) _imageLogBurstTimer = null;
                    }
                    if (shouldClear && !DiagFlags.LogAllImageEvents)
                        VerboseImageLog = false;
                }
                catch
                {
                }
            }, TimeSpan.FromMilliseconds(Math.Max(1000, durationMs)));
            lock (_lock)
            {
                if (gen == _imageLogBurstGeneration)
                {
                    _imageLogBurstTimer = timer;
                }
                else
                {
                    try { timer.Cancel(); } catch { }
                }
            }
        }

        /// <summary>Enable/disable verbose image logging and cancel any pending burst timer.</summary>
        public static void SetVerboseImageLog(bool enabled)
        {
            try
            {
                lock (_lock)
                {
                    ++_imageLogBurstGeneration;
                    if (_imageLogBurstTimer != null)
                    {
                        try { _imageLogBurstTimer.Cancel(); } catch { }
                        _imageLogBurstTimer = null;
                    }
                }
                VerboseImageLog = enabled;
            }
            catch
            {
            }
        }

        private static string SanitizeUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return "(null)";
            try
            {
                int q = url.IndexOf('?');
                return q >= 0 ? url.Substring(0, q) : url;
            }
            catch
            {
                return "(url)";
            }
        }

        public static void StartHeartbeat(string tag, int durationMs = 8000, int intervalMs = 250)
        {
            try
            {
                int gen;
                lock (_lock)
                {
                    gen = ++_heartbeatGeneration;
                    if (_activeUiHeartbeat != null)
                    {
                        try { _activeUiHeartbeat.Stop(); } catch { }
                        _activeUiHeartbeat = null;
                    }
                    if (_activeBgHeartbeat != null)
                    {
                        try { _activeBgHeartbeat.Cancel(); } catch { }
                        _activeBgHeartbeat = null;
                    }
                }
                LogMemory($"{tag} heartbeat start");
                BeginImageLogBurst(Math.Max(durationMs + 2000, 10000));
                var start = DateTime.UtcNow;
                var uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(intervalMs) };
                uiTimer.Tick += (s, e) =>
                {
                    try
                    {
                        if (gen != _heartbeatGeneration) { uiTimer.Stop(); return; }
                        long ms = (long)(DateTime.UtcNow - start).TotalMilliseconds;
                        LogMemory($"{tag} uihb t={ms}");
                        if (ms >= durationMs)
                        {
                            uiTimer.Stop();
                            LogMemory($"{tag} uihb end");
                        }
                    }
                    catch { }
                };
                uiTimer.Start();
                var bgTimer = ThreadPoolTimer.CreatePeriodicTimer(t =>
                {
                    try
                    {
                        if (gen != _heartbeatGeneration) { t.Cancel(); return; }
                        long ms = (long)(DateTime.UtcNow - start).TotalMilliseconds;
                        LogMemory($"{tag} bghb t={ms}");
                        if (ms >= durationMs)
                        {
                            t.Cancel();
                            LogMemory($"{tag} bghb end");
                        }
                    }
                    catch { }
                }, TimeSpan.FromMilliseconds(intervalMs));
                lock (_lock)
                {
                    _activeUiHeartbeat = uiTimer;
                    _activeBgHeartbeat = bgTimer;
                    if (gen != _heartbeatGeneration)
                    {
                        try { uiTimer.Stop(); } catch { }
                        try { bgTimer.Cancel(); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                LogException($"{tag} heartbeat failed", ex);
            }
        }

        public static void TrimMemoryIfUnderPressure(string tag, bool includeMedium = false)
        {
            try
            {
                LogMemory($"{tag} pre-trim");
                string level = MemoryManager.AppMemoryUsageLevel.ToString();
                bool shouldTrim = level == "High" || level == "OverLimit"
                    || (includeMedium && level == "Medium");
                if (shouldTrim)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    LogMemory($"{tag} post-gc");
                }
            }
            catch (Exception ex)
            {
                LogException($"{tag} trim failed", ex);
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
            catch (Exception ex)
            {
                LogException($"{tag} gc failed", ex);
            }
        }
    }
}
