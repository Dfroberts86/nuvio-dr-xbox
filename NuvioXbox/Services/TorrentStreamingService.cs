using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MonoTorrent;
using MonoTorrent.Client;
using NuvioXbox.Models;
using Windows.Networking;
using Windows.Networking.Sockets;
using Windows.Storage;

namespace NuvioXbox.Services
{
    public sealed class TorrentStreamingService
    {
        public static readonly TorrentStreamingService Instance = new TorrentStreamingService();

        private static readonly string[] DefaultTrackers =
        {
            "udp://tracker.opentrackr.org:1337/announce",
            "udp://open.stealth.si:80/announce",
            "udp://tracker.torrent.eu.org:451/announce",
            "udp://exodus.desync.com:6969/announce",
            "udp://tracker.openbittorrent.com:6969/announce",
            "udp://open.demonii.com:1337/announce",
            "udp://explodie.org:6969/announce",
            "http://tracker.opentrackr.org:1337/announce",
            "udp://tracker.dler.org:6969/announce",
            "udp://tracker.tiny-vps.com:6969/announce",
            "udp://tracker.qu.ax:6969/announce",
            "udp://tracker.bitsearch.to:1337/announce",
            "udp://opentracker.io:6969/announce",
            "udp://tracker.filemail.com:6969/announce",
            "udp://tracker.bittor.pw:1337/announce",
            "udp://tracker-udp.gbitt.info:80/announce",
            "udp://tracker.theoks.net:6969/announce",
            "udp://tracker2.dler.org:80/announce",
            "udp://tracker.dler.com:6969/announce",
            "udp://tracker.ololosh.space:6969/announce",
            "http://tracker.openbittorrent.com:80/announce",
            "udp://tracker1.bt.moack.co.kr:80/announce",
            "udp://tracker.0x7c0.com:6969/announce",
            "udp://tracker.srv00.com:6969/announce"
        };

        private static readonly HashSet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".webm", ".ts", ".m2ts", ".wmv"
        };

        private readonly SemaphoreSlim _lifecycleLock = new SemaphoreSlim(1, 1);
        private readonly object _cleanupLock = new object();
        private readonly Dictionary<string, Task> _pendingCleanupByHash = new Dictionary<string, Task>(StringComparer.OrdinalIgnoreCase);
        private SemaphoreSlim _streamReadLock = new SemaphoreSlim(1, 1);
        private static readonly HttpClient _metaHttp = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(5));

        private ClientEngine _engine;
        private TorrentManager _manager;
        private Stream _mediaStream;
        private StreamSocketListener _listener;
        private CancellationTokenSource _activeRequestCts;
        private string _currentSessionDir;
        private long _fileLength;
        private string _contentType = "video/x-matroska";

        private static readonly object _prefetchLock = new object();
        private static readonly HashSet<string> _prefetchInFlight =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> _prefetchFailures =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private const int MaxConcurrentMetadataPrefetches = 4;
        private const int MetadataPrefetchCount = 4;
        // Logs from slow swarms showed 0 bytes arriving in the old 2 s window,
        // so waiting that long only delayed VLC startup. Give the header a
        // brief head start and let VLC's own reader take over after 300 ms.
        private const int WarmupTimeoutMs = 300;
        private static readonly TimeSpan PrefetchFailureCooldown = TimeSpan.FromMinutes(10);
        private readonly System.Diagnostics.Stopwatch _startupClock = new System.Diagnostics.Stopwatch();
        private string _activeHash = string.Empty;
        private string _managerHash = string.Empty;
        private int _httpFirstRequestLogged;
        private int _httpFirstByteLogged;
        private int _httpRequestCount;
        private long _httpBytesServed;
        private CancellationTokenSource _firstByteWaitCts;
        private int _sessionGeneration;
        private int _throughputWindowExpanded;
        private readonly object _liveSpeedLock = new object();
        private readonly System.Diagnostics.Stopwatch _liveSpeedClock = new System.Diagnostics.Stopwatch();
        private long _liveLastBytes;
        private double _liveSpeedBytesPerSec;
        private const int StreamingHighPriorityPieces = 2;
        private const int StreamingLowPriorityPieces = 4;
        // First-byte timeout is tiered: fast fail when there are no peers, give
        // connected-but-silent peers more time, and let genuinely slow-but-moving
        // swarms finish downloading their first piece before auto-fallback.
        private const int FirstByteNoPeerTimeoutMs = 20000;
        private const int FirstByteStalledPeersTimeoutMs = 40000;
        private const int FirstByteSlowProgressTimeoutMs = 90000;

        private TorrentStreamingService() { }

        public bool IsActive => _manager != null && _listener != null;

        /// <summary>
        /// Raised once when a torrent stream still has not delivered its first media
        /// byte to the player after the tiered first-byte timeout; PlayerPage uses
        /// it to return to stream selection and auto-fallback instead of hanging.
        /// </summary>
        public event EventHandler FirstByteTimeout;

        public void WarmUpEngine()
        {
            _ = Task.Run(() =>
            {
                try
                {
                    EnsureEngineInitialized();
                }
                catch
                {
                }
            });
        }

        public void PrefetchMetadata(IEnumerable<StreamItem> streams)
        {
            if (streams == null) return;

            var targets = streams
                .Where(s => s != null && string.IsNullOrWhiteSpace(s.PlayableHttpUrl) && !string.IsNullOrWhiteSpace(s.EffectiveInfoHash))
                .Take(MetadataPrefetchCount)
                .ToList();
            if (targets.Count == 0) return;

            foreach (var target in targets)
            {
                string hash = (target.EffectiveInfoHash ?? string.Empty).Trim().ToUpperInvariant();
                if (hash.Length != 40) continue;

                lock (_prefetchLock)
                {
                    // Keep a bounded number of background fetches alive, never fetch
                    // the same torrent twice, and don't hammer caches that just failed.
                    if (_prefetchInFlight.Count >= MaxConcurrentMetadataPrefetches || _prefetchInFlight.Contains(hash)) continue;
                    if (File.Exists(GetMetadataCachePath(hash))) continue;
                    if (_prefetchFailures.TryGetValue(hash, out DateTime failedAt) &&
                        DateTime.UtcNow - failedAt < PrefetchFailureCooldown)
                    {
                        continue;
                    }
                    _prefetchInFlight.Add(hash);
                }

                _ = Task.Run(async () =>
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    bool succeeded = false;
                    try
                    {
                        var torrent = await TryFetchTorrentMetadataFastAsync(
                            target,
                            CancellationToken.None,
                            message => P2PDiagnostics.Log($"[prefetch {ShortHash(hash)}] {message}"));
                        succeeded = torrent != null;
                        P2PDiagnostics.Log(
                            $"[prefetch {ShortHash(hash)}] {(torrent != null ? "metadata cached" : "metadata unavailable")} in {sw.ElapsedMilliseconds} ms");
                    }
                    catch (Exception ex)
                    {
                        P2PDiagnostics.Log($"[prefetch {ShortHash(hash)}] failed: {ex.Message}");
                    }
                    finally
                    {
                        lock (_prefetchLock)
                        {
                            _prefetchInFlight.Remove(hash);
                            if (succeeded)
                                _prefetchFailures.Remove(hash);
                            else
                                _prefetchFailures[hash] = DateTime.UtcNow;
                        }
                    }
                });
            }
        }

        /// <summary>
        /// Logs a playback milestone using the same clock as the torrent startup stages.
        /// Called by the player so metadata, warmup and VLC buffering can be compared.
        /// </summary>
        public void LogPlaybackEvent(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            if (_startupClock.IsRunning)
            {
                LogStage(message);
            }
            else
            {
                P2PDiagnostics.Log(message);
            }
        }

        private void LogStage(string message)
        {
            P2PDiagnostics.Log($"[{_startupClock.ElapsedMilliseconds,6} ms] {message}");
        }

        private static string ShortHash(string hash)
        {
            if (string.IsNullOrWhiteSpace(hash)) return "????????";
            return hash.Length <= 10 ? hash : hash.Substring(0, 10);
        }

        private static string GetMetadataCachePath(string hash)
        {
            return Path.Combine(
                ApplicationData.Current.TemporaryFolder.Path,
                "NuvioP2PMeta",
                hash + ".torrent");
        }

        public static bool IsLocalTorrentUrl(string url) =>
            !string.IsNullOrWhiteSpace(url) &&
            url.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase);

        private void ResetLiveSpeedMeter()
        {
            lock (_liveSpeedLock)
            {
                _liveSpeedBytesPerSec = 0;
                _liveLastBytes = 0;
                _liveSpeedClock.Reset();
            }
        }

        public string GetLiveStatsSummary()
        {
            var mgr = _manager;
            if (mgr == null) return string.Empty;
            try
            {
                int peers = mgr.OpenConnections;
                long totalBytes = mgr.Monitor.DataBytesDownloaded + mgr.Monitor.ProtocolBytesDownloaded;
                double bytesPerSec;
                lock (_liveSpeedLock)
                {
                    if (!_liveSpeedClock.IsRunning)
                    {
                        _liveSpeedClock.Restart();
                        _liveLastBytes = totalBytes;
                    }
                    else if (_liveSpeedClock.ElapsedMilliseconds >= 500)
                    {
                        double seconds = _liveSpeedClock.Elapsed.TotalSeconds;
                        long delta = totalBytes - _liveLastBytes;
                        if (delta < 0) delta = 0;
                        _liveSpeedBytesPerSec = delta / seconds;
                        _liveLastBytes = totalBytes;
                        _liveSpeedClock.Restart();
                    }
                    bytesPerSec = _liveSpeedBytesPerSec;
                }
                double downMb = bytesPerSec / (1024.0 * 1024.0);
                return $"{peers} peers • {downMb:F1} MB/s";
            }
            catch
            {
                return string.Empty;
            }
        }

        public async Task<string> StartStreamAsync(
            StreamItem streamItem,
            Action<string> onStatus,
            CancellationToken cancellationToken)
        {
            if (streamItem == null || string.IsNullOrWhiteSpace(streamItem.EffectiveInfoHash))
                throw new InvalidOperationException("This stream does not contain a valid torrent infoHash.");

            _activeHash = (streamItem.EffectiveInfoHash ?? string.Empty).Trim().ToUpperInvariant();
            _startupClock.Restart();
            ResetLiveSpeedMeter();
            Interlocked.Exchange(ref _throughputWindowExpanded, 0);
            LogStage($"start hash={ShortHash(_activeHash)} fileIdx={streamItem.EffectiveFileIdx?.ToString() ?? "auto"} name=\"{streamItem.DisplayName}\"");
            P2PDiagnostics.Log($"--- new P2P session {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} ---");

            await StopAsync();
            LogStage("previous session cleanup done");

            await _lifecycleLock.WaitAsync(cancellationToken);
            try
            {
                // Any handler still running for an older session must not touch
                // this session's stream, read lock or first-byte diagnostics.
                int sessionGeneration = Interlocked.Increment(ref _sessionGeneration);
                bool engineWasWarm = _engine != null;
                EnsureEngineInitialized();
                LogStage(engineWasWarm ? "engine already warm" : "engine initialized");
                await AwaitPendingCleanupAsync(_activeHash);

                string magnetUri = BuildEnrichedMagnetUri(streamItem);
                if (!MagnetLink.TryParse(magnetUri, out var magnet))
                    throw new InvalidOperationException("Could not parse torrent magnet link.");

                // A stable per-hash directory lets MonoTorrent load its fast-resume bitfield
                // and reuse pieces already downloaded when the user returns to this torrent.
                string rootTemp = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "NuvioP2PRecent");
                Directory.CreateDirectory(rootTemp);
                _currentSessionDir = Path.Combine(rootTemp, _activeHash);
                Directory.CreateDirectory(_currentSessionDir);
                _streamReadLock = new SemaphoreSlim(1, 1);
                _httpFirstRequestLogged = 0;
                _httpFirstByteLogged = 0;
                _httpRequestCount = 0;
                Interlocked.Exchange(ref _httpBytesServed, 0);

                onStatus?.Invoke("Connecting to P2P swarm & fetching metadata...");

                string hash = _activeHash;
                Action<string> metaDiag = message => LogStage("metadata: " + message);

                // Instant path: .torrent already in our local cache (prefetch or previous play).
                if (TryLoadCachedTorrent(hash, out Torrent cachedTorrent, metaDiag))
                {
                    _manager = await _engine.AddStreamingAsync(cachedTorrent, _currentSessionDir);
                    _managerHash = hash;
                    await AddTrackersAsync(_manager, streamItem);
                    await _manager.StartAsync();
                    LogStage($"torrent added from local metadata cache ({_manager.Files.Count} file(s)), manager started");
                }
                else
                {
                    // Race public .torrent caches against BEP-9 metadata exchange. Previously the
                    // HTTP fetch had to time out (1.8s) before the magnet was even started, adding
                    // a fixed delay for every torrent missing from the public caches.
                    using (var metaRaceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    using (var bep9Cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    using (var metaProgressCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        var progressTask = ReportProgressLoopAsync(
                            "Fetching torrent metadata",
                            onStatus,
                            metaProgressCts.Token);
                        var metaWaitSw = System.Diagnostics.Stopwatch.StartNew();
                        try
                        {
                            Task<Torrent> httpTask = TryFetchTorrentMetadataOnlineAsync(hash, metaRaceCts.Token, metaDiag);

                            _manager = await _engine.AddStreamingAsync(magnet, _currentSessionDir);
                            await _manager.StartAsync();
                            LogStage("magnet added, manager started; racing HTTP metadata caches with BEP-9");

                            bep9Cts.CancelAfter(TimeSpan.FromSeconds(45));
                            Task bep9Task = _manager.WaitForMetadataAsync(bep9Cts.Token);

                            var first = await Task.WhenAny(bep9Task, httpTask);
                            Torrent httpTorrent = null;
                            if (first == httpTask)
                            {
                                try { httpTorrent = await httpTask; } catch { }
                            }

                            if (httpTorrent != null)
                            {
                                LogStage($"metadata won by HTTP cache in {metaWaitSw.ElapsedMilliseconds} ms; switching from magnet to parsed torrent");
                                bep9Cts.Cancel();
                                try { await Task.WhenAny(bep9Task, Task.Delay(250)); } catch { }
                                try { await _manager.StopAsync(TimeSpan.FromSeconds(1)); } catch { }
                                try { await _engine.RemoveAsync(_manager, RemoveMode.KeepAllData); } catch { }
                                _manager = null;

                                _manager = await _engine.AddStreamingAsync(httpTorrent, _currentSessionDir);
                                _managerHash = hash;
                                await AddTrackersAsync(_manager, streamItem);
                                await _manager.StartAsync();
                                LogStage($"torrent added from HTTP metadata ({_manager.Files.Count} file(s)), manager started");
                            }
                            else
                            {
                                try
                                {
                                    await bep9Task;
                                }
                                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                                {
                                    LogStage($"metadata timed out after {metaWaitSw.ElapsedMilliseconds} ms (peers={_manager.OpenConnections})");
                                    throw;
                                }
                                metaRaceCts.Cancel();
                                _managerHash = hash;
                                LogStage($"metadata received via BEP-9 in {metaWaitSw.ElapsedMilliseconds} ms (peers={_manager.OpenConnections})");
                                TryCacheManagerMetadata(_manager, hash, metaDiag);
                            }
                        }
                        finally
                        {
                            metaProgressCts.Cancel();
                            try { await progressTask; } catch { }
                        }
                    }
                }

                AttachPeerDiagnostics(_manager);
                TuneStreamingRequester(_manager, metaDiag);
                LogStage($"pieceLength={_manager.PieceLength} bytes, peers={_manager.OpenConnections}");

                var targetFile = SelectTargetVideoFile(_manager.Files, streamItem.EffectiveFileIdx);
                if (targetFile == null)
                    throw new InvalidOperationException("No playable video file found inside this torrent.");

                foreach (var file in _manager.Files)
                {
                    if (!ReferenceEquals(file, targetFile))
                    {
                        await _manager.SetFilePriorityAsync(file, Priority.DoNotDownload);
                    }
                }
                await _manager.SetFilePriorityAsync(targetFile, Priority.Highest);
                LogStage($"target file=\"{targetFile.Path}\" size={targetFile.Length} bytes");

                _fileLength = targetFile.Length;
                _contentType = GuessContentType(targetFile.Path);

                // Use prebuffer: false because MonoTorrent's built-in prebuffer waits for ~5% of the
                // entire file (50-100 MB on a 1080p movie). Instead, create the sequential stream
                // immediately and warm up just the first 256 KB so playback starts in a few seconds.
                _mediaStream = await _manager.StreamProvider.CreateStreamAsync(
                    targetFile,
                    prebuffer: false,
                    cancellationToken);
                LogStage("sequential stream created");

                // Briefly warm up the first 256 KB (container header) so playback can launch
                // immediately when the swarm is fast. On slow swarms the first data takes
                // several seconds; don't hold the player for that time - hand off after 300 ms
                // and let VLC's own reader drive the download.
                long warmupTargetBytes = Math.Min(256L * 1024, Math.Max(0, _fileLength / 10));
                if (warmupTargetBytes > 0 && _mediaStream != null)
                {
                    using (var warmupTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        warmupTimeoutCts.CancelAfter(TimeSpan.FromMilliseconds(WarmupTimeoutMs));
                        _mediaStream.Seek(0, SeekOrigin.Begin);
                        byte[] warmBuf = ArrayPool<byte>.Shared.Rent(256 * 1024);
                        long warmed = 0;
                        long lastUiTick = 0;
                        var warmupSw = System.Diagnostics.Stopwatch.StartNew();
                        try
                        {
                            while (warmed < warmupTargetBytes && !warmupTimeoutCts.IsCancellationRequested)
                            {
                                int toRead = (int)Math.Min(warmBuf.Length, warmupTargetBytes - warmed);
                                int read = await _mediaStream.ReadAsync(warmBuf, 0, toRead, warmupTimeoutCts.Token);
                                if (read <= 0) break;
                                if (warmed == 0)
                                {
                                    LogStage($"warmup first chunk {read} bytes at {warmupSw.ElapsedMilliseconds} ms (peers={_manager?.OpenConnections ?? 0}, {GetLiveStatsSummary()})");
                                }
                                warmed += read;

                                long nowTick = Environment.TickCount;
                                if (Math.Abs(nowTick - lastUiTick) >= 250)
                                {
                                    lastUiTick = nowTick;
                                    double warmedMb = warmed / (1024.0 * 1024.0);
                                    double targetMb = warmupTargetBytes / (1024.0 * 1024.0);
                                    onStatus?.Invoke($"Buffering P2P ({warmedMb:F1}/{targetMb:F1} MB • {GetLiveStatsSummary()})...");
                                }
                            }
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            // Warmup timed out before hitting the target: proceed to launch player so VLC takes over buffering.
                        }
                        finally
                        {
                            try { ArrayPool<byte>.Shared.Return(warmBuf); } catch { }
                        }
                        LogStage($"warmup finished {warmed}/{warmupTargetBytes} bytes in {warmupSw.ElapsedMilliseconds} ms (peers={_manager?.OpenConnections ?? 0}, {GetLiveStatsSummary()})");
                        _mediaStream.Seek(0, SeekOrigin.Begin);
                    }
                }

                // Start local loopback HTTP Range server for Native/VLC playback
                _listener = new StreamSocketListener();
                _listener.ConnectionReceived += OnHttpConnectionReceived;
                await _listener.BindEndpointAsync(new HostName("127.0.0.1"), "0");

                string ext = Path.GetExtension(targetFile.Path);
                if (string.IsNullOrWhiteSpace(ext)) ext = ".mkv";
                string localUrl = $"http://127.0.0.1:{_listener.Information.LocalPort}/stream{ext}";

                LogStage($"local HTTP listener ready at {localUrl}; handing off to player");
                StartFirstByteWaitMonitor();
                onStatus?.Invoke("Starting playback...");
                return localUrl;
            }
            catch (Exception ex)
            {
                LogStage("startup failed: " + ex.Message);
                await CleanupInternalAsync();
                throw;
            }
            finally
            {
                _lifecycleLock.Release();
            }
        }

        public async Task StopAsync()
        {
            await _lifecycleLock.WaitAsync();
            try
            {
                await CleanupInternalAsync();
            }
            finally
            {
                _lifecycleLock.Release();
            }
        }

        private void EnsureEngineInitialized()
        {
            if (_engine != null) return;

            string cacheDir = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "NuvioP2PCache");
            Directory.CreateDirectory(cacheDir);

            // Tuned for fast startup & smooth 1080p sequential P2P streaming within Xbox UWP limits
            var settings = new EngineSettingsBuilder
            {
                CacheDirectory = cacheDir,
                DiskCacheBytes = 32 * 1024 * 1024, // 32 MB RAM cache for smooth 1080p read-ahead
                MaximumConnections = 200,
                MaximumHalfOpenConnections = 80, // Dial peers faster during initial startup
                ConnectionTimeout = TimeSpan.FromSeconds(7), // Replace dead peers quicker
                AllowPortForwarding = true,
                AllowLocalPeerDiscovery = true,
                MaximumUploadSpeed = 256 * 1024 // Keep bandwidth & CPU focused on downloading
            }.ToSettings();

            _engine = new ClientEngine(settings);
        }

        private Task CleanupInternalAsync()
        {
            var oldCts = _activeRequestCts;
            var oldWaitCts = _firstByteWaitCts;
            var oldListener = _listener;
            var oldStream = _mediaStream;
            var oldManager = _manager;
            string oldHash = _managerHash;
            string oldDir = _currentSessionDir;

            _activeRequestCts = null;
            _firstByteWaitCts = null;
            _listener = null;
            _mediaStream = null;
            _manager = null;
            _managerHash = string.Empty;
            _currentSessionDir = null;

            try { oldWaitCts?.Cancel(); } catch { }
            try { oldWaitCts?.Dispose(); } catch { }

            try
            {
                oldCts?.Cancel();
                oldCts?.Dispose();
            }
            catch { }

            try
            {
                if (oldListener != null)
                {
                    oldListener.ConnectionReceived -= OnHttpConnectionReceived;
                    oldListener.Dispose();
                }
            }
            catch { }

            if (oldStream == null && oldManager == null)
            {
                return Task.CompletedTask;
            }

            // Slow teardown (stream dispose, MonoTorrent stop/remove) must never
            // block navigation or the next stream's startup. Detach the session
            // fields synchronously, then finish cleanup in the background.
            var cleanupClock = System.Diagnostics.Stopwatch.StartNew();
            P2PDiagnostics.Log($"[cleanup {ShortHash(oldHash)}] detaching old session");

            Task cleanupTask = Task.Run(async () =>
            {
                try { oldStream?.Dispose(); } catch { }
                P2PDiagnostics.Log($"[cleanup {ShortHash(oldHash)}] stream disposed at {cleanupClock.ElapsedMilliseconds} ms");

                if (oldManager != null)
                {
                    // The parameterless overload waits for the final tracker announce and
                    // was taking 39-60 s. A bounded announce lets the old manager release
                    // its peers and memory shortly after the new stream starts.
                    try { await oldManager.StopAsync(TimeSpan.FromSeconds(1)); } catch { }
                    P2PDiagnostics.Log($"[cleanup {ShortHash(oldHash)}] manager stopped at {cleanupClock.ElapsedMilliseconds} ms");

                    try
                    {
                        if (!string.IsNullOrWhiteSpace(oldHash))
                            TryCacheManagerMetadata(oldManager, oldHash, m => P2PDiagnostics.Log("[metadata-cache] " + m));
                    }
                    catch { }

                    try
                    {
                        var engine = _engine;
                        if (engine != null)
                            await engine.RemoveAsync(oldManager, RemoveMode.KeepAllData);
                    }
                    catch { }
                    P2PDiagnostics.Log($"[cleanup {ShortHash(oldHash)}] manager removed at {cleanupClock.ElapsedMilliseconds} ms");
                }

                PruneRecentCache(oldHash);
                P2PDiagnostics.Log($"[cleanup {ShortHash(oldHash)}] finished at {cleanupClock.ElapsedMilliseconds} ms");
            });

            if (!string.IsNullOrWhiteSpace(oldHash))
            {
                lock (_cleanupLock) { _pendingCleanupByHash[oldHash] = cleanupTask; }
                _ = cleanupTask.ContinueWith(t =>
                {
                    lock (_cleanupLock)
                    {
                        if (_pendingCleanupByHash.TryGetValue(oldHash, out var current) && ReferenceEquals(current, t))
                            _pendingCleanupByHash.Remove(oldHash);
                    }
                });
            }

            return Task.CompletedTask;
        }

        private async Task AwaitPendingCleanupAsync(string hash)
        {
            if (string.IsNullOrWhiteSpace(hash)) return;
            Task pending;
            lock (_cleanupLock) { _pendingCleanupByHash.TryGetValue(hash, out pending); }
            if (pending == null) return;
            try { await pending; } catch { }
        }

        private static void PruneRecentCache(string keepHash)
        {
            try
            {
                string root = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "NuvioP2PRecent");
                if (!Directory.Exists(root)) return;
                var dirs = Directory.GetDirectories(root)
                    .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d))
                    .ToList();
                foreach (var dir in dirs.Skip(4))
                {
                    if (string.Equals(Path.GetFileName(dir), keepHash, StringComparison.OrdinalIgnoreCase)) continue;
                    try { Directory.Delete(dir, true); } catch { }
                }
            }
            catch { }
        }

        private static void DeleteDirectoryInBackground(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            _ = Task.Run(() =>
            {
                try
                {
                    if (Directory.Exists(dir))
                        Directory.Delete(dir, recursive: true);
                }
                catch { }
            });
        }

        /// <summary>
        /// MonoTorrent's streaming picker keeps 15 high-priority pieces (and 30
        /// low-priority pieces) in flight by default. On large-piece torrents
        /// (8 MB pieces are common) that splits limited swarm bandwidth across a
        /// 120 MB+ window and delays the very first piece VLC needs. Narrowing
        /// the window makes piece 0 finish as fast as possible.
        /// </summary>
        private static void TuneStreamingRequester(TorrentManager manager, Action<string> diagnostics = null, bool expandForThroughput = false)
        {
            try
            {
                var provider = manager?.StreamProvider;
                if (provider == null)
                {
                    diagnostics?.Invoke("streaming piece requester unavailable");
                    return;
                }

                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var providerType = provider.GetType();
                var pieceRequesterProp = providerType.GetProperty("PieceRequester", flags);
                object requester = pieceRequesterProp?.GetValue(provider);
                if (requester == null)
                {
                    var field = providerType.GetField("<PieceRequester>k__BackingField", flags);
                    requester = field?.GetValue(provider);
                }
                if (requester == null)
                {
                    diagnostics?.Invoke("streaming piece requester unavailable");
                    return;
                }

                var type = requester.GetType();
                var highProp = type.GetProperty("HighPriorityCount", flags);
                if (highProp == null || !highProp.CanWrite)
                {
                    diagnostics?.Invoke("HighPriorityCount property unavailable");
                    return;
                }

                // Startup: narrow look-ahead so piece 0 arrives quickly.
                // After the first media chunk reaches the player: widen the
                // window again so limited swarm bandwidth can pull many pieces
                // in parallel for smooth sustained playback.
                int highCount = StreamingHighPriorityPieces;
                int lowCount = StreamingLowPriorityPieces;
                long pieceLength = 0;
                try { pieceLength = manager?.PieceLength ?? 0; } catch { }
                if (pieceLength > 0)
                {
                    if (expandForThroughput)
                    {
                        double targetHighPieces = Math.Ceiling((16.0 * 1024 * 1024) / pieceLength);
                        highCount = Math.Max(4, Math.Min(15, (int)targetHighPieces));
                        lowCount = Math.Max(8, Math.Min(30, highCount * 2));
                    }
                    else
                    {
                        double targetHighPieces = Math.Ceiling((8.0 * 1024 * 1024) / pieceLength);
                        highCount = Math.Max(2, Math.Min(6, (int)targetHighPieces));
                        lowCount = Math.Max(4, Math.Min(12, highCount * 2));
                    }
                }
                else if (expandForThroughput)
                {
                    highCount = 15;
                    lowCount = 30;
                }

                highProp.SetValue(requester, highCount);
                var lowProp = type.GetProperty("LowPriorityCount", flags);
                if (lowProp != null && lowProp.CanWrite)
                {
                    try { lowProp.SetValue(requester, lowCount); } catch { }
                }
                object high = null, low = null;
                try { high = highProp.GetValue(requester); } catch { }
                try { low = type.GetProperty("LowPriorityCount", flags)?.GetValue(requester); } catch { }
                diagnostics?.Invoke($"streaming window: {(expandForThroughput ? "throughput" : "startup")} high={high} low={low} pieces (pieceLength={pieceLength})");
            }
            catch (Exception ex)
            {
                diagnostics?.Invoke("streaming window tuning failed: " + ex.Message);
            }
        }

        private void ExpandStreamingWindowForThroughput()
        {
            if (Interlocked.Exchange(ref _throughputWindowExpanded, 1) != 0) return;
            try
            {
                var mgr = _manager;
                if (mgr == null) return;
                TuneStreamingRequester(mgr, null, expandForThroughput: true);
                LogStage($"streaming window expanded for throughput ({GetLiveStatsSummary()})");
            }
            catch
            {
            }
        }

        private void AttachPeerDiagnostics(TorrentManager manager)
        {
            if (manager == null) return;
            try
            {
                int connected = 0;
                int failed = 0;
                int disconnected = 0;
                manager.PeerConnected += (s, e) =>
                {
                    int n = Interlocked.Increment(ref connected);
                    if (n <= 10 || n % 10 == 0)
                        LogStage($"peer connected #{n} total={manager.OpenConnections}");
                };
                manager.PeerDisconnected += (s, e) =>
                {
                    int n = Interlocked.Increment(ref disconnected);
                    if (n <= 5 || n % 10 == 0)
                        LogStage($"peer disconnected #{n} total={manager.OpenConnections}");
                };
                manager.ConnectionAttemptFailed += (s, e) =>
                {
                    int n = Interlocked.Increment(ref failed);
                    if (n <= 8 || n % 25 == 0)
                    {
                        string uri = string.Empty;
                        try { uri = e?.Peer?.ConnectionUri?.ToString() ?? string.Empty; } catch { }
                        LogStage($"peer connect failed #{n} reason={e?.Reason} peer={uri}");
                    }
                };
                manager.PeersFound += (s, e) =>
                {
                    try
                    {
                        LogStage($"peers found new={e?.NewPeers ?? 0} existing={e?.ExistingPeers ?? 0} available={manager.Peers?.Available ?? 0}");
                    }
                    catch { }
                };
            }
            catch
            {
            }
        }

        private void StartFirstByteWaitMonitor()
        {
            try { _firstByteWaitCts?.Cancel(); } catch { }
            var cts = new CancellationTokenSource();
            _firstByteWaitCts = cts;
            var token = cts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    var waitClock = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < 36; i++)
                    {
                        await Task.Delay(5000, token);
                        if (token.IsCancellationRequested || Volatile.Read(ref _httpFirstByteLogged) != 0)
                            break;
                        var mgr = _manager;
                        if (mgr == null) break;
                        string peerInfo = string.Empty;
                        int openPeers = 0;
                        double downSpeed = 0;
                        try
                        {
                            openPeers = mgr.OpenConnections;
                            downSpeed = mgr.Monitor.DownloadSpeed;
                            var peers = mgr.Peers;
                            peerInfo = $"available={peers.Available} seeds={peers.Seeds} leechs={peers.Leechs}";
                        }
                        catch { }
                        LogStage($"waiting for first data: peers={openPeers} {peerInfo} {GetLiveStatsSummary()}");
                        long timeoutMs = downSpeed > 2048
                            ? FirstByteSlowProgressTimeoutMs
                            : (openPeers > 0 ? FirstByteStalledPeersTimeoutMs : FirstByteNoPeerTimeoutMs);
                        if (waitClock.ElapsedMilliseconds >= timeoutMs)
                        {
                            LogStage($"no media data after {waitClock.ElapsedMilliseconds} ms (peers={openPeers}, speed={downSpeed / (1024.0 * 1024.0):F2} MB/s, limit={timeoutMs} ms); notifying player to auto-fallback");
                            try { FirstByteTimeout?.Invoke(this, EventArgs.Empty); } catch { }
                            break;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch
                {
                }
            });
        }

        private async Task ReportProgressLoopAsync(string prefix, Action<string> onStatus, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var mgr = _manager;
                    if (mgr != null)
                    {
                        int peers = mgr.OpenConnections;
                        double downMb = mgr.Monitor.DownloadSpeed / (1024.0 * 1024.0);
                        onStatus?.Invoke($"{prefix} ({peers} peers • {downMb:F1} MB/s)...");
                    }
                    await Task.Delay(600, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    break;
                }
            }
        }

        private async void OnHttpConnectionReceived(StreamSocketListener sender, StreamSocketListenerConnectionReceivedEventArgs args)
        {
            var socket = args.Socket;
            if (socket == null) return;

            // Capture the session resources for this connection so a slow old
            // request can never release a newer session's read lock or read its
            // file length/content type.
            int sessionGeneration = Volatile.Read(ref _sessionGeneration);
            var sessionReadLock = _streamReadLock;
            var sessionMediaStream = _mediaStream;
            long sessionFileLength = _fileLength;
            string sessionContentType = _contentType;

            CancellationTokenSource myCts = null;
            try
            {
                using (socket)
                using (var inputStream = socket.InputStream.AsStreamForRead())
                using (var outputStream = socket.OutputStream.AsStreamForWrite())
                {
                    string requestHeaders = await ReadHttpHeaderBlockAsync(inputStream);
                    if (string.IsNullOrWhiteSpace(requestHeaders)) return;
                    if (Volatile.Read(ref _sessionGeneration) != sessionGeneration) return;
                    if (sessionMediaStream == null) return;

                    var lines = requestHeaders.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0) return;

                    var requestParts = lines[0].Split(' ');
                    string method = requestParts.Length > 0 ? requestParts[0].ToUpperInvariant() : "GET";

                    long totalLen = sessionFileLength;
                    long start = 0;
                    long end = Math.Max(0, totalLen - 1);
                    bool isRange = false;

                    foreach (var line in lines.Skip(1))
                    {
                        if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                        {
                            string val = line.Substring(6).Trim();
                            if (val.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                            {
                                string rangeSpec = val.Substring(6).Split(',')[0].Trim();
                                var bounds = rangeSpec.Split('-');
                                if (bounds.Length == 2)
                                {
                                    if (!string.IsNullOrEmpty(bounds[0]) && long.TryParse(bounds[0], out long s))
                                    {
                                        start = Math.Max(0, Math.Min(s, Math.Max(0, totalLen - 1)));
                                        if (!string.IsNullOrEmpty(bounds[1]) && long.TryParse(bounds[1], out long e))
                                            end = Math.Max(start, Math.Min(e, Math.Max(0, totalLen - 1)));
                                        else
                                            end = Math.Max(start, totalLen - 1);
                                        isRange = true;
                                    }
                                    else if (!string.IsNullOrEmpty(bounds[1]) && long.TryParse(bounds[1], out long suffixLen))
                                    {
                                        start = Math.Max(0, totalLen - suffixLen);
                                        end = Math.Max(start, totalLen - 1);
                                        isRange = true;
                                    }
                                }
                            }
                        }
                    }

                    long contentLength = Math.Max(0, end - start + 1);
                    int requestNo = Interlocked.Increment(ref _httpRequestCount);
                    LogStage($"local server request #{requestNo}: {method} {(isRange ? $"range {start}-{end}" : "full")} (contentLength={contentLength})");
                    if (Interlocked.Exchange(ref _httpFirstRequestLogged, 1) == 0)
                    {
                        LogStage($"local server first request: {method} {(isRange ? $"range {start}-{end}" : "full")} (contentLength={contentLength})");
                    }
                    var headerSb = new StringBuilder();
                    headerSb.Append(isRange ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                    headerSb.Append($"Content-Type: {sessionContentType}\r\n");
                    headerSb.Append("Accept-Ranges: bytes\r\n");
                    headerSb.Append($"Content-Length: {contentLength}\r\n");
                    if (isRange)
                    {
                        headerSb.Append($"Content-Range: bytes {start}-{end}/{totalLen}\r\n");
                    }
                    headerSb.Append("Connection: close\r\n\r\n");

                    byte[] headerBytes = Encoding.ASCII.GetBytes(headerSb.ToString());
                    await outputStream.WriteAsync(headerBytes, 0, headerBytes.Length);
                    await outputStream.FlushAsync();

                    if (method == "HEAD" || contentLength <= 0) return;

                    // Small range probes (e.g. MP4 moov/MKV cues near EOF) are needed by VLC before
                    // it can report Playing. They must not wait behind a large main request that is
                    // blocked waiting for its next piece. Give the main read a short grace period,
                    // then pre-empt it so the probe can seek to the index and complete.
                    bool isSmallProbe = isRange && contentLength <= 2L * 1024 * 1024;
                    bool probeLockTaken = false;
                    bool probePreemptedMain = false;
                    var probeClock = System.Diagnostics.Stopwatch.StartNew();
                    CancellationToken ct;
                    if (isSmallProbe)
                    {
                        ct = CancellationToken.None;
                        if (start > sessionFileLength / 2)
                        {
                            probeLockTaken = await sessionReadLock.WaitAsync(400);
                            if (!probeLockTaken && Volatile.Read(ref _sessionGeneration) == sessionGeneration)
                            {
                                var active = Volatile.Read(ref _activeRequestCts);
                                try { active?.Cancel(); } catch { }
                                probePreemptedMain = true;
                                LogStage($"small tail probe {start}-{end} waited 400 ms behind main read; pre-empting main request");
                            }
                        }
                    }
                    else
                    {
                        myCts = new CancellationTokenSource();
                        var prev = Interlocked.Exchange(ref _activeRequestCts, myCts);
                        try { prev?.Cancel(); } catch { }
                        ct = myCts.Token;
                    }

                    if (!probeLockTaken)
                        await sessionReadLock.WaitAsync(ct);
                    byte[] buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
                    try
                    {
                        if (Volatile.Read(ref _sessionGeneration) != sessionGeneration) return;
                        if (isSmallProbe)
                        {
                            LogStage($"small probe {start}-{end} acquired read lock after {probeClock.ElapsedMilliseconds} ms (preemptedMain={probePreemptedMain})");
                        }
                        var media = sessionMediaStream;

                        long savedPosition = media.Position;
                        if (media.Position != start)
                        {
                            media.Seek(start, SeekOrigin.Begin);
                        }

                        long remaining = contentLength;
                        while (remaining > 0 && !ct.IsCancellationRequested)
                        {
                            int toRead = (int)Math.Min(buffer.Length, remaining);
                            int read = await media.ReadAsync(buffer, 0, toRead, ct);
                            if (read <= 0) break;

                            if (Volatile.Read(ref _sessionGeneration) == sessionGeneration &&
                                Interlocked.Exchange(ref _httpFirstByteLogged, 1) == 0)
                            {
                                LogStage($"first media chunk ({read} bytes) delivered to player at {_startupClock.ElapsedMilliseconds} ms (peers={_manager?.OpenConnections ?? 0}, {GetLiveStatsSummary()})");
                                try { _firstByteWaitCts?.Cancel(); } catch { }
                                ExpandStreamingWindowForThroughput();
                            }
                            Interlocked.Add(ref _httpBytesServed, read);

                            await outputStream.WriteAsync(buffer, 0, read, ct);
                            remaining -= read;
                        }
                        await outputStream.FlushAsync(ct);

                        if (isSmallProbe && savedPosition >= 0 && savedPosition < sessionFileLength)
                        {
                            media.Seek(savedPosition, SeekOrigin.Begin);
                        }
                        if (!isSmallProbe)
                        {
                            LogStage($"player stream request ended; served {Interlocked.Read(ref _httpBytesServed)} bytes total (peers={_manager?.OpenConnections ?? 0}, {GetLiveStatsSummary()})");
                        }
                    }
                    finally
                    {
                        try { ArrayPool<byte>.Shared.Return(buffer); } catch { }
                        sessionReadLock.Release();
                    }
                }
            }
            catch
            {
                // Client disconnected, sought to a new position, or torrent stopped.
            }
            finally
            {
                if (myCts != null)
                {
                    Interlocked.CompareExchange(ref _activeRequestCts, null, myCts);
                    try { myCts.Dispose(); } catch { }
                }
            }
        }

        private static async Task<string> ReadHttpHeaderBlockAsync(Stream stream)
        {
            var ms = new MemoryStream();
            byte[] buf = ArrayPool<byte>.Shared.Rent(4096);
            try
            {
                const int maxBytes = 16384;
                while (ms.Length < maxBytes)
                {
                    int toRead = (int)Math.Min(buf.Length, maxBytes - ms.Length);
                    int read = await stream.ReadAsync(buf, 0, toRead).ConfigureAwait(false);
                    if (read <= 0) break;
                    ms.Write(buf, 0, read);
                    byte[] data = ms.ToArray();
                    bool terminated = false;
                    for (int i = 0; i + 3 < data.Length; i++)
                    {
                        if (data[i] == (byte)'\r' && data[i + 1] == (byte)'\n' &&
                            data[i + 2] == (byte)'\r' && data[i + 3] == (byte)'\n')
                        {
                            terminated = true;
                            break;
                        }
                    }
                    if (terminated) break;
                }
                return Encoding.ASCII.GetString(ms.ToArray());
            }
            finally
            {
                try { ArrayPool<byte>.Shared.Return(buf); } catch { }
            }
        }

        private static bool TryLoadCachedTorrent(string hash, out Torrent torrent, Action<string> diagnostics = null)
        {
            torrent = null;
            if (string.IsNullOrWhiteSpace(hash) || hash.Length != 40) return false;

            try
            {
                string cachedPath = GetMetadataCachePath(hash);
                if (File.Exists(cachedPath))
                {
                    byte[] cachedBytes = File.ReadAllBytes(cachedPath);
                    if (cachedBytes != null && cachedBytes.Length > 64 && Torrent.TryLoad(cachedBytes, out var cachedTorrent))
                    {
                        diagnostics?.Invoke("local cache hit");
                        torrent = cachedTorrent;
                        return true;
                    }
                    diagnostics?.Invoke("local cache entry invalid; refetching");
                }
            }
            catch
            {
            }
            return false;
        }

        private static async Task<Torrent> TryFetchTorrentMetadataFastAsync(
            StreamItem streamItem,
            CancellationToken ct,
            Action<string> diagnostics = null)
        {
            string hash = streamItem?.EffectiveInfoHash?.Trim()?.ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(hash) || hash.Length != 40)
                return null;

            if (TryLoadCachedTorrent(hash, out var cachedTorrent, diagnostics))
                return cachedTorrent;

            diagnostics?.Invoke("cache miss; trying online .torrent caches");
            return await TryFetchTorrentMetadataOnlineAsync(hash, ct, diagnostics);
        }

        private static async Task<Torrent> TryFetchTorrentMetadataOnlineAsync(
            string hash,
            CancellationToken ct,
            Action<string> diagnostics = null)
        {
            if (string.IsNullOrWhiteSpace(hash) || hash.Length != 40)
                return null;

            string cachedPath = GetMetadataCachePath(hash);

            // itorrents.net and itorrents.org serve the same cache but have separate
            // availability; torrage is an independent fallback. Racing all three avoids
            // losing 1-2 seconds when one host is slow or blocked.
            string[] urls =
            {
                $"https://itorrents.net/torrent/{hash}.torrent",
                $"https://itorrents.org/torrent/{hash}.torrent",
                $"https://torrage.info/torrent.php?h={hash}"
            };

            var fetchSw = System.Diagnostics.Stopwatch.StartNew();

            using (var raceCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                // Give public .torrent caches enough time to answer; this race runs in
                // parallel with BEP-9 during playback, and giving prefetch a longer window
                // means the first play can hit the local metadata cache instead of waiting
                // ~15-20 s for BEP-9 metadata exchange.
                raceCts.CancelAfter(TimeSpan.FromMilliseconds(4500));
                var tasks = urls.Select(url => FetchTorrentBytesAsync(url, raceCts.Token)).ToList();
                var urlsByTask = new Dictionary<Task<byte[]>, string>();
                for (int i = 0; i < tasks.Count && i < urls.Length; i++)
                {
                    urlsByTask[tasks[i]] = urls[i];
                }

                while (tasks.Count > 0)
                {
                    var finished = await Task.WhenAny(tasks);
                    tasks.Remove(finished);
                    urlsByTask.TryGetValue(finished, out string sourceUrl);
                    try
                    {
                        byte[] bytes = await finished;
                        if (bytes != null && bytes.Length > 64 && Torrent.TryLoad(bytes, out var torrent))
                        {
                            raceCts.Cancel();
                            try
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(cachedPath));
                                File.WriteAllBytes(cachedPath, bytes);
                            }
                            catch { }

                            string host = "cache";
                            try { host = new Uri(sourceUrl).Host; } catch { }
                            diagnostics?.Invoke($"downloaded from {host} in {fetchSw.ElapsedMilliseconds} ms ({bytes.Length} bytes)");
                            return torrent;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            diagnostics?.Invoke($"online caches failed after {fetchSw.ElapsedMilliseconds} ms");
            return null;
        }

        private static async Task AddTrackersAsync(TorrentManager manager, StreamItem streamItem)
        {
            if (manager == null || streamItem == null) return;
            foreach (var tr in CollectTrackers(streamItem))
            {
                try
                {
                    if (Uri.TryCreate(tr, UriKind.Absolute, out var trUri))
                        await manager.TrackerManager.AddTrackerAsync(trUri);
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// Persists metadata retrieved via BEP-9 into our own cache so the next play of
        /// the same torrent can skip both the peer handshake and public cache lookups.
        /// </summary>
        private static void TryCacheManagerMetadata(TorrentManager manager, string hash, Action<string> diagnostics = null)
        {
            try
            {
                if (manager == null || string.IsNullOrWhiteSpace(hash) || hash.Length != 40) return;
                string dest = GetMetadataCachePath(hash);
                if (File.Exists(dest)) return;

                byte[] bytes = null;
                try
                {
                    string metaPath = manager.MetadataPath;
                    if (!string.IsNullOrWhiteSpace(metaPath) && File.Exists(metaPath))
                        bytes = File.ReadAllBytes(metaPath);
                }
                catch
                {
                }

                if ((bytes == null || bytes.Length <= 64) && manager.Torrent != null)
                    diagnostics?.Invoke("BEP-9 metadata file is not available yet");

                if (bytes == null || bytes.Length <= 64)
                {
                    return;
                }
                if (!Torrent.TryLoad(bytes, out _))
                {
                    diagnostics?.Invoke("cached metadata file failed validation");
                    return;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.WriteAllBytes(dest, bytes);
                diagnostics?.Invoke($"metadata saved to local cache ({bytes.Length} bytes)");
            }
            catch (Exception ex)
            {
                diagnostics?.Invoke("metadata cache save failed: " + ex.Message);
            }
        }

        private static async Task<byte[]> FetchTorrentBytesAsync(string url, CancellationToken ct)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.UserAgent.ParseAdd(AppInfo.UserAgent);
                using (var res = await _metaHttp.SendAsync(req, ct))
                {
                    if (!res.IsSuccessStatusCode) return null;
                    return await res.Content.ReadAsByteArrayAsync();
                }
            }
        }

        private static List<string> CollectTrackers(StreamItem streamItem)
        {
            var trackers = new List<string>();
            if (streamItem?.Sources != null)
            {
                foreach (var src in streamItem.Sources)
                {
                    if (string.IsNullOrWhiteSpace(src)) continue;
                    string s = src.Trim();
                    if (s.StartsWith("tracker:", StringComparison.OrdinalIgnoreCase))
                        s = s.Substring("tracker:".Length).Trim();
                    if (s.StartsWith("udp://", StringComparison.OrdinalIgnoreCase) ||
                        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        trackers.Add(s);
                    }
                }
            }

            foreach (var tr in DefaultTrackers)
            {
                if (!trackers.Contains(tr, StringComparer.OrdinalIgnoreCase))
                {
                    trackers.Add(tr);
                }
            }
            return trackers;
        }

        private static string BuildEnrichedMagnetUri(StreamItem streamItem)
        {
            string baseMagnet = streamItem.MagnetUri;
            if (string.IsNullOrWhiteSpace(baseMagnet))
            {
                baseMagnet = $"magnet:?xt=urn:btih:{streamItem.EffectiveInfoHash}";
            }

            var trackers = CollectTrackers(streamItem);
            var sb = new StringBuilder(baseMagnet);
            foreach (var tr in trackers)
            {
                string encoded = Uri.EscapeDataString(tr);
                if (baseMagnet.IndexOf(encoded, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    sb.Append("&tr=").Append(encoded);
                }
            }
            return sb.ToString();
        }

        private static ITorrentFileInfo SelectTargetVideoFile(IList<ITorrentFileInfo> files, int? fileIdx)
        {
            if (files == null || files.Count == 0) return null;

            if (fileIdx.HasValue && fileIdx.Value >= 0 && fileIdx.Value < files.Count)
            {
                return files[fileIdx.Value];
            }

            var videoFiles = files
                .Where(f => VideoExtensions.Contains(Path.GetExtension(f.Path) ?? string.Empty))
                .OrderByDescending(f => f.Length)
                .ToList();

            if (videoFiles.Count > 0) return videoFiles[0];
            return files.OrderByDescending(f => f.Length).FirstOrDefault();
        }

        private static string GuessContentType(string path)
        {
            string ext = (Path.GetExtension(path) ?? string.Empty).ToLowerInvariant();
            switch (ext)
            {
                case ".mp4":
                case ".m4v": return "video/mp4";
                case ".webm": return "video/webm";
                case ".avi": return "video/x-msvideo";
                case ".mov": return "video/quicktime";
                case ".ts":
                case ".m2ts": return "video/mp2t";
                default: return "video/x-matroska";
            }
        }
    }
}
