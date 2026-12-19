using System;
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
            "http://tracker.opentrackr.org:1337/announce"
        };

        private static readonly HashSet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".webm", ".ts", ".m2ts", ".wmv"
        };

        private readonly SemaphoreSlim _lifecycleLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _streamReadLock = new SemaphoreSlim(1, 1);
        private static readonly HttpClient _metaHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

        private ClientEngine _engine;
        private TorrentManager _manager;
        private Stream _mediaStream;
        private StreamSocketListener _listener;
        private CancellationTokenSource _activeRequestCts;
        private string _currentSessionDir;
        private long _fileLength;
        private string _contentType = "video/x-matroska";

        private TorrentStreamingService() { }

        public bool IsActive => _manager != null && _listener != null;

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
                .Take(2)
                .ToList();
            if (targets.Count == 0) return;

            _ = Task.Run(async () =>
            {
                foreach (var s in targets)
                {
                    try
                    {
                        await TryFetchTorrentMetadataFastAsync(s, CancellationToken.None);
                    }
                    catch
                    {
                    }
                }
            });
        }

        public static bool IsLocalTorrentUrl(string url) =>
            !string.IsNullOrWhiteSpace(url) &&
            url.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase);

        public string GetLiveStatsSummary()
        {
            var mgr = _manager;
            if (mgr == null) return string.Empty;
            try
            {
                int peers = mgr.OpenConnections;
                double downMb = mgr.Monitor.DownloadSpeed / (1024.0 * 1024.0);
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

            await StopAsync();

            await _lifecycleLock.WaitAsync(cancellationToken);
            try
            {
                EnsureEngineInitialized();

                string magnetUri = BuildEnrichedMagnetUri(streamItem);
                if (!MagnetLink.TryParse(magnetUri, out var magnet))
                    throw new InvalidOperationException("Could not parse torrent magnet link.");

                string rootTemp = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "NuvioP2P");
                Directory.CreateDirectory(rootTemp);
                _currentSessionDir = Path.Combine(rootTemp, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_currentSessionDir);

                onStatus?.Invoke("Connecting to P2P swarm & fetching metadata...");

                // Fast path: try fetching the small .torrent metadata file over HTTP (0.5-2s)
                // to skip the slow BEP-9 peer metadata handshake when cached.
                Torrent fastTorrent = await TryFetchTorrentMetadataFastAsync(streamItem, cancellationToken);
                if (fastTorrent != null)
                {
                    _manager = await _engine.AddStreamingAsync(fastTorrent, _currentSessionDir);
                    foreach (var tr in CollectTrackers(streamItem))
                    {
                        try
                        {
                            if (Uri.TryCreate(tr, UriKind.Absolute, out var trUri))
                                await _manager.TrackerManager.AddTrackerAsync(trUri);
                        }
                        catch { }
                    }
                    await _manager.StartAsync();
                }
                else
                {
                    _manager = await _engine.AddStreamingAsync(magnet, _currentSessionDir);
                    await _manager.StartAsync();

                    // Poll peer count while waiting for torrent metadata via BEP-9
                    using (var metaProgressCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        var progressTask = ReportProgressLoopAsync(
                            "Fetching torrent metadata",
                            onStatus,
                            metaProgressCts.Token);
                        try
                        {
                            using (var metaTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                            {
                                metaTimeoutCts.CancelAfter(TimeSpan.FromSeconds(45));
                                await _manager.WaitForMetadataAsync(metaTimeoutCts.Token);
                            }
                        }
                        finally
                        {
                            metaProgressCts.Cancel();
                            try { await progressTask; } catch { }
                        }
                    }
                }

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

                _fileLength = targetFile.Length;
                _contentType = GuessContentType(targetFile.Path);

                // Use prebuffer: false because MonoTorrent's built-in prebuffer waits for ~5% of the
                // entire file (50-100 MB on a 1080p movie). Instead, create the sequential stream
                // immediately and warm up just the first 3 MB so playback starts in a few seconds.
                _mediaStream = await _manager.StreamProvider.CreateStreamAsync(
                    targetFile,
                    prebuffer: false,
                    cancellationToken);

                // Warm up just the first 512 KB (container header) so playback launches immediately
                // while VLC's 6-second cache fills in parallel with the BitTorrent swarm.
                long warmupTargetBytes = Math.Min(512L * 1024, Math.Max(0, _fileLength / 10));
                if (warmupTargetBytes > 0 && _mediaStream != null)
                {
                    using (var warmupTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        warmupTimeoutCts.CancelAfter(TimeSpan.FromSeconds(12));
                        _mediaStream.Seek(0, SeekOrigin.Begin);
                        byte[] warmBuf = new byte[256 * 1024];
                        long warmed = 0;
                        long lastUiTick = 0;
                        try
                        {
                            while (warmed < warmupTargetBytes && !warmupTimeoutCts.IsCancellationRequested)
                            {
                                int toRead = (int)Math.Min(warmBuf.Length, warmupTargetBytes - warmed);
                                int read = await _mediaStream.ReadAsync(warmBuf, 0, toRead, warmupTimeoutCts.Token);
                                if (read <= 0) break;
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
                            // Warmup timed out before hitting 1.5 MB: proceed to launch player so VLC takes over buffering.
                        }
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

                onStatus?.Invoke("Starting playback...");
                return localUrl;
            }
            catch
            {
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
                MaximumConnections = 100,
                MaximumHalfOpenConnections = 40, // Dial peers faster during initial startup
                AllowPortForwarding = false,
                AllowLocalPeerDiscovery = false,
                MaximumUploadSpeed = 256 * 1024 // Keep bandwidth & CPU focused on downloading
            }.ToSettings();

            _engine = new ClientEngine(settings);
        }

        private async Task CleanupInternalAsync()
        {
            try
            {
                _activeRequestCts?.Cancel();
                _activeRequestCts?.Dispose();
                _activeRequestCts = null;
            }
            catch { }

            try
            {
                if (_listener != null)
                {
                    _listener.ConnectionReceived -= OnHttpConnectionReceived;
                    _listener.Dispose();
                    _listener = null;
                }
            }
            catch { }

            try
            {
                _mediaStream?.Dispose();
                _mediaStream = null;
            }
            catch { }

            try
            {
                if (_manager != null)
                {
                    try { await _manager.StopAsync(); } catch { }
                    try
                    {
                        if (_engine != null)
                            await _engine.RemoveAsync(_manager, RemoveMode.CacheDataAndDownloadedData);
                    }
                    catch { }
                    _manager = null;
                }
            }
            catch { }

            if (!string.IsNullOrWhiteSpace(_currentSessionDir))
            {
                string dirToDelete = _currentSessionDir;
                _currentSessionDir = null;
                _ = Task.Run(() =>
                {
                    try
                    {
                        if (Directory.Exists(dirToDelete))
                            Directory.Delete(dirToDelete, recursive: true);
                    }
                    catch { }
                });
            }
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

            CancellationTokenSource myCts = null;
            try
            {
                using (socket)
                using (var inputStream = socket.InputStream.AsStreamForRead())
                using (var outputStream = socket.OutputStream.AsStreamForWrite())
                {
                    string requestHeaders = await ReadHttpHeaderBlockAsync(inputStream);
                    if (string.IsNullOrWhiteSpace(requestHeaders)) return;

                    var lines = requestHeaders.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0) return;

                    var requestParts = lines[0].Split(' ');
                    string method = requestParts.Length > 0 ? requestParts[0].ToUpperInvariant() : "GET";

                    long totalLen = _fileLength;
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
                    var headerSb = new StringBuilder();
                    headerSb.Append(isRange ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                    headerSb.Append($"Content-Type: {_contentType}\r\n");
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

                    // Small range probes (e.g. MKV/MP4 header or index reads <= 2 MB) should NOT kill
                    // the main sequential video stream; only cancel the previous stream on a full/seek stream.
                    bool isSmallProbe = isRange && contentLength <= 2L * 1024 * 1024;
                    CancellationToken ct;
                    if (isSmallProbe)
                    {
                        ct = CancellationToken.None;
                    }
                    else
                    {
                        myCts = new CancellationTokenSource();
                        var prev = Interlocked.Exchange(ref _activeRequestCts, myCts);
                        try { prev?.Cancel(); } catch { }
                        ct = myCts.Token;
                    }

                    await _streamReadLock.WaitAsync(ct);
                    try
                    {
                        var media = _mediaStream;
                        if (media == null) return;

                        long savedPosition = media.Position;
                        if (media.Position != start)
                        {
                            media.Seek(start, SeekOrigin.Begin);
                        }

                        byte[] buffer = new byte[256 * 1024];
                        long remaining = contentLength;
                        while (remaining > 0 && !ct.IsCancellationRequested)
                        {
                            int toRead = (int)Math.Min(buffer.Length, remaining);
                            int read = await media.ReadAsync(buffer, 0, toRead, ct);
                            if (read <= 0) break;

                            await outputStream.WriteAsync(buffer, 0, read, ct);
                            remaining -= read;
                        }
                        await outputStream.FlushAsync(ct);

                        if (isSmallProbe && savedPosition >= 0 && savedPosition < _fileLength)
                        {
                            media.Seek(savedPosition, SeekOrigin.Begin);
                        }
                    }
                    finally
                    {
                        _streamReadLock.Release();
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
            byte[] buf = new byte[1];
            int matchState = 0;
            const int maxBytes = 16384;

            while (ms.Length < maxBytes)
            {
                int read = await stream.ReadAsync(buf, 0, 1);
                if (read <= 0) break;
                byte b = buf[0];
                ms.WriteByte(b);

                if ((matchState == 0 || matchState == 2) && b == '\r') matchState++;
                else if ((matchState == 1 || matchState == 3) && b == '\n') matchState++;
                else matchState = (b == '\r') ? 1 : 0;

                if (matchState == 4) break;
            }
            return Encoding.ASCII.GetString(ms.ToArray());
        }

        private static async Task<Torrent> TryFetchTorrentMetadataFastAsync(StreamItem streamItem, CancellationToken ct)
        {
            string hash = streamItem?.EffectiveInfoHash?.Trim()?.ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(hash) || hash.Length != 40)
                return null;

            string metaCacheDir = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "NuvioP2PMeta");
            string cachedPath = Path.Combine(metaCacheDir, hash + ".torrent");

            try
            {
                if (File.Exists(cachedPath))
                {
                    byte[] cachedBytes = File.ReadAllBytes(cachedPath);
                    if (cachedBytes != null && cachedBytes.Length > 64 && Torrent.TryLoad(cachedBytes, out var cachedTorrent))
                    {
                        return cachedTorrent;
                    }
                }
            }
            catch
            {
            }

            string[] urls =
            {
                $"https://itorrents.org/torrent/{hash}.torrent",
                $"https://torrage.info/torrent.php?h={hash}"
            };

            using (var raceCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                raceCts.CancelAfter(TimeSpan.FromMilliseconds(1800));
                var tasks = urls.Select(url => FetchTorrentBytesAsync(url, raceCts.Token)).ToList();

                while (tasks.Count > 0)
                {
                    var finished = await Task.WhenAny(tasks);
                    tasks.Remove(finished);
                    try
                    {
                        byte[] bytes = await finished;
                        if (bytes != null && bytes.Length > 64 && Torrent.TryLoad(bytes, out var torrent))
                        {
                            raceCts.Cancel();
                            try
                            {
                                Directory.CreateDirectory(metaCacheDir);
                                File.WriteAllBytes(cachedPath, bytes);
                            }
                            catch { }
                            return torrent;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            return null;
        }

        private static async Task<byte[]> FetchTorrentBytesAsync(string url, CancellationToken ct)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.UserAgent.ParseAdd("Nuvio/1.7.0");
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
