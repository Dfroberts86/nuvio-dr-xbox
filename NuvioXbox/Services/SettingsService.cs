using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NuvioXbox.Models;
using Windows.Storage;

namespace NuvioXbox.Services
{
    public sealed class SettingsService
    {
        private const string SettingsFileName = "nuvio_settings.json";
        private const string AddonsFileName = "nuvio_addons.json";
        private const string LegacyProgressFileName = "nuvio_progress.json";
        private const string LegacyLibraryFileName = "nuvio_library.json";
        private const string ActiveProfileSettingKey = "nuvio.activeProfile";
        private const int MaxWatchProgressItems = 500;

        private readonly SemaphoreSlim _ioLock = new SemaphoreSlim(1, 1);
        private Dictionary<string, WatchProgressItem> _progressByContentVideo;

        // Guards index rebuild/invalidation against concurrent UI-thread reads
        // racing _ioLock-held mutations. Lists are always mutated under _ioLock;
        // readers snapshot under this lock before enumerating.
        private readonly object _indexLock = new object();

        private Dictionary<string, WatchProgressItem> _progressByNumberKey;
        private HashSet<string> _libraryKeys;

        public static readonly SettingsService Instance = new SettingsService();

        public AppSettings Settings { get; private set; } = new AppSettings();
        public List<InstalledAddonConfig> Addons { get; private set; } = new List<InstalledAddonConfig>();
        public List<WatchProgressItem> WatchProgress { get; private set; } = new List<WatchProgressItem>();
        public List<SavedLibraryItem> Library { get; private set; } = new List<SavedLibraryItem>();
        public List<string> SearchHistory { get; private set; } = new List<string>();
        public int ActiveProfileIndex { get; private set; } = 1;

        public event EventHandler SettingsChanged;
        public event EventHandler AddonsChanged;
        public event EventHandler LibraryChanged;
        public event EventHandler ProgressChanged;

        private bool _initialized;

        private SettingsService() { }

        public async Task InitializeAsync()
        {
            if (_initialized) return;
            await _ioLock.WaitAsync();
            try
            {
                if (_initialized) return;
                Settings = await ReadJsonAsync<AppSettings>(SettingsFileName) ?? new AppSettings();
                Addons = await ReadJsonAsync<List<InstalledAddonConfig>>(AddonsFileName);
                if (Addons == null || Addons.Count == 0)
                {
                    Addons = new List<InstalledAddonConfig>
                    {
                        new InstalledAddonConfig { Url = "https://v3-cinemeta.strem.io", Enabled = true },
                        new InstalledAddonConfig { Url = "https://opensubtitles-v3.strem.io", Enabled = true }
                    };
                    await WriteJsonAsync(AddonsFileName, Addons);
                }

                ActiveProfileIndex = ReadStoredProfileIndex();

                // Profile-scoped files are independent; read them concurrently. Older
                // builds kept one global progress/library file, used as a fallback.
                var progressTask = ReadJsonAsync<List<WatchProgressItem>>(ProgressFileNameFor(ActiveProfileIndex));
                var libraryTask = ReadJsonAsync<List<SavedLibraryItem>>(LibraryFileNameFor(ActiveProfileIndex));
                var historyTask = ReadJsonAsync<List<string>>(SearchHistoryFileNameFor(ActiveProfileIndex));
                await Task.WhenAll(progressTask, libraryTask, historyTask).ConfigureAwait(false);
                WatchProgress = progressTask.Result;
                Library = libraryTask.Result;
                SearchHistory = historyTask.Result;
                if (WatchProgress == null)
                {
                    var legacyProgress = await ReadJsonAsync<List<WatchProgressItem>>(LegacyProgressFileName).ConfigureAwait(false);
                    if (legacyProgress != null)
                    {
                        WatchProgress = legacyProgress;
                        await WriteJsonAsync(ProgressFileNameFor(ActiveProfileIndex), legacyProgress).ConfigureAwait(false);
                    }
                }
                if (Library == null)
                {
                    var legacyLibrary = await ReadJsonAsync<List<SavedLibraryItem>>(LegacyLibraryFileName).ConfigureAwait(false);
                    if (legacyLibrary != null)
                    {
                        Library = legacyLibrary;
                        await WriteJsonAsync(LibraryFileNameFor(ActiveProfileIndex), legacyLibrary).ConfigureAwait(false);
                    }
                }
                WatchProgress = WatchProgress ?? new List<WatchProgressItem>();
                Library = Library ?? new List<SavedLibraryItem>();
                SearchHistory = SearchHistory ?? new List<string>();
                NormalizeLibraryStatuses();
                _initialized = true;
            }
            finally
            {
                _ioLock.Release();
            }
        }

        /// <summary>
        /// Switches the profile-scoped progress and library files. Addons and account-level
        /// settings stay global; NuvioAccountService owns addon syncing per profile.
        /// </summary>
        public async Task SwitchProfileAsync(int profileIndex)
        {
            if (profileIndex <= 0) profileIndex = 1;
            bool changed = false;

            await _ioLock.WaitAsync();
            try
            {
                if (ActiveProfileIndex == profileIndex) return;
                ActiveProfileIndex = profileIndex;
                if (_initialized)
                {
                    WatchProgress = await ReadJsonAsync<List<WatchProgressItem>>(ProgressFileNameFor(profileIndex))
                        ?? new List<WatchProgressItem>();
                    Library = await ReadJsonAsync<List<SavedLibraryItem>>(LibraryFileNameFor(profileIndex))
                        ?? new List<SavedLibraryItem>();
                    SearchHistory = await ReadJsonAsync<List<string>>(SearchHistoryFileNameFor(profileIndex))
                        ?? new List<string>();
                    NormalizeLibraryStatuses();
                    InvalidateProgressIndex();
                    InvalidateLibraryIndex();
                    changed = true;
                }
            }
            finally
            {
                _ioLock.Release();
            }

            if (changed)
            {
                ProgressChanged?.Invoke(this, EventArgs.Empty);
                LibraryChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private static string ProgressFileNameFor(int profileIndex)
            => $"nuvio_progress_p{Math.Max(1, profileIndex)}.json";

        private static string LibraryFileNameFor(int profileIndex)
            => $"nuvio_library_p{Math.Max(1, profileIndex)}.json";

        private static string SearchHistoryFileNameFor(int profileIndex)
            => $"nuvio_search_history_p{Math.Max(1, profileIndex)}.json";

        public async Task RecordSearchAsync(string query)
        {
            string value = (query ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(value)) return;
            await _ioLock.WaitAsync();
            try
            {
                var list = SearchHistory ?? new List<string>();
                list.RemoveAll(x => string.Equals((x ?? string.Empty).Trim(), value, StringComparison.OrdinalIgnoreCase));
                list.Insert(0, value);
                if (list.Count > 8) list.RemoveRange(8, list.Count - 8);
                SearchHistory = list;
                await WriteJsonAsync(SearchHistoryFileNameFor(ActiveProfileIndex), SearchHistory);
            }
            catch
            {
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public async Task RemoveSearchAsync(string query)
        {
            string value = (query ?? string.Empty).Trim();
            await _ioLock.WaitAsync();
            try
            {
                var list = SearchHistory ?? new List<string>();
                list.RemoveAll(x => string.Equals((x ?? string.Empty).Trim(), value, StringComparison.OrdinalIgnoreCase));
                SearchHistory = list;
                await WriteJsonAsync(SearchHistoryFileNameFor(ActiveProfileIndex), SearchHistory);
            }
            catch
            {
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public async Task ClearSearchHistoryAsync()
        {
            await _ioLock.WaitAsync();
            try
            {
                SearchHistory = new List<string>();
                await WriteJsonAsync(SearchHistoryFileNameFor(ActiveProfileIndex), SearchHistory);
            }
            catch
            {
            }
            finally
            {
                _ioLock.Release();
            }
        }

        private static int ReadStoredProfileIndex()
        {
            try
            {
                if (ApplicationData.Current.LocalSettings.Values[ActiveProfileSettingKey] is int value && value > 0)
                    return value;
            }
            catch
            {
            }
            return 1;
        }

        private void NormalizeLibraryStatuses()
        {
            foreach (var item in Library)
            {
                string normalized = LibraryStatus.Normalize(item.Status);
                if (!string.Equals(item.Status, normalized, StringComparison.Ordinal))
                    item.Status = normalized;
            }
        }

        public async Task SaveSettingsAsync()
        {
            if (!_initialized) return;
            await _ioLock.WaitAsync();
            try
            {
                await WriteJsonAsync(SettingsFileName, Settings);
            }
            finally
            {
                _ioLock.Release();
            }
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        public async Task FlushOnSuspendAsync()
        {
            if (!_initialized) return;
            await _ioLock.WaitAsync();
            try
            {
                await WriteJsonAsync(SettingsFileName, Settings);
            }
            catch
            {
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public async Task SaveAddonsAsync()
        {
            await _ioLock.WaitAsync();
            try
            {
                await WriteJsonAsync(AddonsFileName, Addons);
            }
            finally
            {
                _ioLock.Release();
            }
            AddonsChanged?.Invoke(this, EventArgs.Empty);
        }

        public async Task ReplaceAddonsAsync(List<InstalledAddonConfig> addons)
        {
            Addons = addons ?? new List<InstalledAddonConfig>();
            await SaveAddonsAsync();
        }

        public async Task<bool> AddAddonAsync(string rawUrl)
        {
            var canonical = CanonicalizeAddonUrl(rawUrl);
            if (string.IsNullOrWhiteSpace(canonical)) return false;

            if (Addons.Any(a => string.Equals(CanonicalizeAddonUrl(a.Url), canonical, StringComparison.OrdinalIgnoreCase)))
                return false;

            Addons.Add(new InstalledAddonConfig { Url = canonical, Enabled = true });
            await SaveAddonsAsync();
            return true;
        }

        public async Task RemoveAddonAsync(string url)
        {
            var canonical = CanonicalizeAddonUrl(url);
            Addons.RemoveAll(a => string.Equals(CanonicalizeAddonUrl(a.Url), canonical, StringComparison.OrdinalIgnoreCase));
            await SaveAddonsAsync();
        }

        public async Task SetAddonEnabledAsync(string url, bool enabled)
        {
            var canonical = CanonicalizeAddonUrl(url);
            var item = Addons.FirstOrDefault(a => string.Equals(CanonicalizeAddonUrl(a.Url), canonical, StringComparison.OrdinalIgnoreCase));
            if (item != null)
            {
                item.Enabled = enabled;
                await SaveAddonsAsync();
            }
        }

        public async Task MoveAddonAsync(string url, int delta)
        {
            var canonical = CanonicalizeAddonUrl(url);
            int idx = Addons.FindIndex(a => string.Equals(CanonicalizeAddonUrl(a.Url), canonical, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return;
            int target = idx + delta;
            if (target < 0 || target >= Addons.Count) return;

            var item = Addons[idx];
            Addons.RemoveAt(idx);
            Addons.Insert(target, item);
            await SaveAddonsAsync();
        }

        // Canonical remote key mirroring upstream WatchProgressSyncService:
        // series episodes are keyed per-episode, everything else by content id.
        internal static string ProgressKeyFor(WatchProgressItem p)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.ContentId)) return null;
            bool series = string.Equals(p.ContentType, "series", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(p.ContentType, "tv", StringComparison.OrdinalIgnoreCase);
            if (series && p.Season.HasValue && p.Episode.HasValue)
                return $"{p.ContentId}_s{p.Season.Value}e{p.Episode.Value}";
            return p.ContentId;
        }

        private WatchProgressItem _pendingPushItem;
        private int _pendingPushProfile;
        private int _progressPushVersion;
        private CancellationTokenSource _progressPushCts;

        private static WatchProgressItem CloneProgress(WatchProgressItem p)
        {
            if (p == null) return null;
            return new WatchProgressItem
            {
                ContentId = p.ContentId,
                VideoId = p.VideoId,
                ContentType = p.ContentType,
                Title = p.Title,
                EpisodeTitle = p.EpisodeTitle,
                Season = p.Season,
                Episode = p.Episode,
                Poster = p.Poster,
                Backdrop = p.Backdrop,
                PositionMs = p.PositionMs,
                DurationMs = p.DurationMs,
                LastWatchedUtc = p.LastWatchedUtc
            };
        }

        // Remote progress pushes are debounced: playback saves locally every
        // 15-30s, but only the latest snapshot is pushed after a quiet period
        // (or immediately on flush at stop/end), instead of an RPC per save.
        private void QueuePushProgress(WatchProgressItem item)
        {
            try
            {
                if (item == null) return;
                var snapshot = CloneProgress(item);
                int profile = ActiveProfileIndex;
                int version = Interlocked.Increment(ref _progressPushVersion);
                _pendingPushItem = snapshot;
                _pendingPushProfile = profile;
                try { _progressPushCts?.Cancel(); } catch { }
                var cts = new CancellationTokenSource();
                _progressPushCts = cts;
                _ = Task.Run(async () =>
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(90), cts.Token).ConfigureAwait(false); }
                    catch { return; }
                    if (version != _progressPushVersion) return;
                    var pending = _pendingPushItem;
                    if (pending != null)
                        await NuvioAccountService.Instance.PushWatchProgressAsync(new[] { pending }, _pendingPushProfile).ConfigureAwait(false);
                });
            }
            catch { }
        }

        public async Task FlushPendingProgressPushAsync()
        {
            var pending = _pendingPushItem;
            if (pending == null) return;
            _pendingPushItem = null;
            _progressPushVersion++;
            try { _progressPushCts?.Cancel(); } catch { }
            int profile = _pendingPushProfile;
            // Bounded flush: local save already succeeded, so never let a slow
            // sync server stall stop/end navigation. Push in the background
            // with a short deadline; the 90s debounce would retry anyway.
            _ = Task.Run(async () =>
            {
                try
                {
                    var push = NuvioAccountService.Instance.PushWatchProgressAsync(new[] { pending }, profile);
                    var done = await Task.WhenAny(push, Task.Delay(TimeSpan.FromSeconds(4))).ConfigureAwait(false);
                    if (done != push)
                    {
                        _ = push.ContinueWith(t => { var ignored = t.Exception; }, TaskScheduler.Default);
                    }
                }
                catch { }
            });
            await Task.CompletedTask.ConfigureAwait(false);
        }

        private void QueueDeleteProgress(List<string> keys)
        {
            if (keys == null || keys.Count == 0) return;
            try { _ = NuvioAccountService.Instance.DeleteWatchProgressAsync(keys, ActiveProfileIndex); }
            catch { }
        }

        // Merges remote progress (no metadata) into the local list for the
        // active profile, keeping the newer entry per episode and preserving
        // locally cached title/artwork. Returns entries lacking a title so
        // the caller can enrich them from addon metadata.
        public async Task<List<WatchProgressItem>> MergeRemoteWatchProgressAsync(
            List<WatchProgressItem> remote, int profileId)
        {
            var needsEnrichment = new List<WatchProgressItem>();
            if (remote == null || remote.Count == 0 || profileId != ActiveProfileIndex)
                return needsEnrichment;

            var changedEntries = new List<WatchProgressItem>();
            bool libraryChanged = false;
            await _ioLock.WaitAsync();
            try
            {
                foreach (var entry in remote)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.ContentId)) continue;

                    var local = WatchProgress.FirstOrDefault(p =>
                        string.Equals(p.ContentId, entry.ContentId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(p.VideoId ?? string.Empty, entry.VideoId ?? string.Empty, StringComparison.OrdinalIgnoreCase));

                    if (local == null)
                    {
                        WatchProgress.Insert(0, entry);
                        changedEntries.Add(entry);
                        if (string.IsNullOrWhiteSpace(entry.Title)) needsEnrichment.Add(entry);
                    }
                    else if (entry.LastWatchedUtc > local.LastWatchedUtc)
                    {
                        entry.Title = string.IsNullOrWhiteSpace(entry.Title) ? local.Title : entry.Title;
                        entry.Poster = entry.Poster ?? local.Poster;
                        entry.Backdrop = entry.Backdrop ?? local.Backdrop;
                        entry.EpisodeTitle = entry.EpisodeTitle ?? local.EpisodeTitle;
                        WatchProgress.Remove(local);
                        WatchProgress.Insert(0, entry);
                        changedEntries.Add(entry);
                        if (string.IsNullOrWhiteSpace(entry.Title)) needsEnrichment.Add(entry);
                    }
                }

                if (changedEntries.Count > 0)
                {
                    WatchProgress = WatchProgress
                        .OrderByDescending(p => p.LastWatchedUtc)
                        .Take(MaxWatchProgressItems)
                        .ToList();
                    InvalidateProgressIndex();
                    await WriteJsonAsync(ProgressFileNameFor(ActiveProfileIndex), WatchProgress);
                    foreach (var e in changedEntries)
                    {
                        if (ApplyPlaybackToLibrary(e)) libraryChanged = true;
                    }
                    if (libraryChanged)
                    {
                        InvalidateLibraryIndex();
                    await WriteJsonAsync(LibraryFileNameFor(ActiveProfileIndex), Library);
                    }
                }
            }
            finally
            {
                _ioLock.Release();
            }

            if (changedEntries.Count > 0)
            {
                ProgressChanged?.Invoke(this, EventArgs.Empty);
                if (libraryChanged) LibraryChanged?.Invoke(this, EventArgs.Empty);
            }
            return needsEnrichment;
        }

        public async Task SaveWatchProgressAsync()
        {
            await _ioLock.WaitAsync();
            try
            {
                InvalidateProgressIndex();
                    await WriteJsonAsync(ProgressFileNameFor(ActiveProfileIndex), WatchProgress);
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public async Task UpsertWatchProgressAsync(WatchProgressItem progress)
        {
            if (progress == null || string.IsNullOrWhiteSpace(progress.ContentId)) return;

            bool libraryChanged = false;
            await _ioLock.WaitAsync();
            try
            {
                WatchProgress.RemoveAll(p =>
                    string.Equals(p.ContentId, progress.ContentId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.VideoId, progress.VideoId, StringComparison.OrdinalIgnoreCase));

                progress.LastWatchedUtc = DateTimeOffset.UtcNow;
                WatchProgress.Insert(0, progress);
                if (WatchProgress.Count > MaxWatchProgressItems)
                {
                    WatchProgress = WatchProgress.Take(MaxWatchProgressItems).ToList();
                }

                InvalidateProgressIndex();
                    await WriteJsonAsync(ProgressFileNameFor(ActiveProfileIndex), WatchProgress);

                libraryChanged = ApplyPlaybackToLibrary(progress);
                if (libraryChanged)
                {
                    InvalidateLibraryIndex();
                    await WriteJsonAsync(LibraryFileNameFor(ActiveProfileIndex), Library);
                }
            }
            finally
            {
                _ioLock.Release();
            }
            QueuePushProgress(progress);
            ProgressChanged?.Invoke(this, EventArgs.Empty);
            if (libraryChanged) LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        private bool ApplyPlaybackToLibrary(WatchProgressItem progress)
        {
            var item = Library.FirstOrDefault(x =>
                string.Equals(x.Id, progress.ContentId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.Type, progress.ContentType, StringComparison.OrdinalIgnoreCase));
            if (item == null) return false;

            string current = LibraryStatus.Normalize(item.Status);
            // Never resurrect a title the user explicitly dropped.
            if (string.Equals(current, LibraryStatus.Dropped, StringComparison.Ordinal)) return false;

            string next = progress.IsCompleted ? LibraryStatus.Completed : LibraryStatus.Watching;
            if (string.Equals(current, next, StringComparison.Ordinal)) return false;

            item.Status = next;
            return true;
        }

        private void EnsureProgressIndex()
        {
            lock (_indexLock)
            {
                if (_progressByContentVideo != null) return;
                var byVideo = new Dictionary<string, WatchProgressItem>(StringComparer.OrdinalIgnoreCase);
                var byNumber = new Dictionary<string, WatchProgressItem>(StringComparer.OrdinalIgnoreCase);
                List<WatchProgressItem> snapshot;
                try { snapshot = WatchProgress.ToList(); }
                catch { snapshot = new List<WatchProgressItem>(); }
                foreach (var p in snapshot)
                {
                    if (p == null || string.IsNullOrWhiteSpace(p.ContentId)) continue;
                    string key = p.ContentId + "\n" + (p.VideoId ?? string.Empty);
                    if (!byVideo.ContainsKey(key)) byVideo[key] = p;
                    if (p.Season.HasValue && p.Episode.HasValue)
                    {
                        string numKey = p.ContentId + "\n" + p.Season.Value + "|" + p.Episode.Value;
                        if (!byNumber.ContainsKey(numKey)) byNumber[numKey] = p;
                    }
                }
                _progressByNumberKey = byNumber;
                _progressByContentVideo = byVideo;
            }
        }

        private void InvalidateProgressIndex()
        {
            lock (_indexLock)
            {
                _progressByContentVideo = null;
                _progressByNumberKey = null;
            }
        }

        private void EnsureLibraryIndex()
        {
            lock (_indexLock)
            {
                if (_libraryKeys != null) return;
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                List<SavedLibraryItem> snapshot;
                try { snapshot = Library.ToList(); }
                catch { snapshot = new List<SavedLibraryItem>(); }
                foreach (var x in snapshot)
                {
                    if (x == null || string.IsNullOrWhiteSpace(x.Id)) continue;
                    keys.Add(x.Id + "\n" + (x.Type ?? string.Empty));
                }
                _libraryKeys = keys;
            }
        }

        private void InvalidateLibraryIndex()
        {
            lock (_indexLock)
            {
                _libraryKeys = null;
            }
        }

        public WatchProgressItem GetProgressForEpisode(string contentId, string videoId)
        {
            if (string.IsNullOrWhiteSpace(contentId)) return null;
            EnsureProgressIndex();
            lock (_indexLock)
            {
                return _progressByContentVideo != null &&
                       _progressByContentVideo.TryGetValue(contentId + "\n" + (videoId ?? string.Empty), out var item) ? item : null;
            }
        }

        public WatchProgressItem GetProgressForEpisodeByNumber(string contentId, int season, int episode)
        {
            if (string.IsNullOrWhiteSpace(contentId)) return null;
            EnsureProgressIndex();
            lock (_indexLock)
            {
                return _progressByNumberKey != null &&
                       _progressByNumberKey.TryGetValue(contentId + "\n" + season + "|" + episode, out var item) ? item : null;
            }
        }

        public List<WatchProgressItem> GetContinueWatching()
        {
            List<WatchProgressItem> snapshot;
            try { snapshot = WatchProgress.ToList(); }
            catch { snapshot = new List<WatchProgressItem>(); }
            // One entry per series: keep only the most recently watched
            // episode per content id instead of one card per episode.
            return snapshot
                .Where(p => !p.IsCompleted && p.PositionMs > 5000)
                .OrderByDescending(p => p.LastWatchedUtc)
                .GroupBy(p => p.ContentId, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .Take(20)
                .ToList();
        }

        public async Task RemoveWatchProgressAsync(string contentId, string videoId)
        {
            var removedKeys = new List<string>();
            await _ioLock.WaitAsync();
            try
            {
                removedKeys = WatchProgress
                    .Where(p =>
                        string.Equals(p.ContentId, contentId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(p.VideoId, videoId, StringComparison.OrdinalIgnoreCase))
                    .Select(ProgressKeyFor)
                    .Where(k => k != null)
                    .ToList();
                int removed = WatchProgress.RemoveAll(p =>
                    string.Equals(p.ContentId, contentId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.VideoId, videoId, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    InvalidateProgressIndex();
                    await WriteJsonAsync(ProgressFileNameFor(ActiveProfileIndex), WatchProgress);
                }
            }
            finally
            {
                _ioLock.Release();
            }
            QueueDeleteProgress(removedKeys);
            ProgressChanged?.Invoke(this, EventArgs.Empty);
        }

        public async Task ClearAllWatchProgressAsync()
        {
            var clearKeys = new List<string>();
            await _ioLock.WaitAsync();
            try
            {
                if (WatchProgress.Count > 0)
                {
                    clearKeys = WatchProgress.Select(ProgressKeyFor).Where(k => k != null).ToList();
                    WatchProgress.Clear();
                    InvalidateProgressIndex();
                    await WriteJsonAsync(ProgressFileNameFor(ActiveProfileIndex), WatchProgress);
                }
            }
            finally
            {
                _ioLock.Release();
            }
            QueueDeleteProgress(clearKeys);
            ProgressChanged?.Invoke(this, EventArgs.Empty);
        }

        public async Task ResetWatchProgressAsync(string contentId, string videoId)
        {
            string resetKey = null;
            await _ioLock.WaitAsync();
            try
            {
                var item = WatchProgress.FirstOrDefault(p =>
                    string.Equals(p.ContentId, contentId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.VideoId, videoId, StringComparison.OrdinalIgnoreCase));
                if (item != null)
                {
                    resetKey = ProgressKeyFor(item);
                    item.PositionMs = 0;
                    item.LastWatchedUtc = DateTimeOffset.UtcNow;
                    InvalidateProgressIndex();
                    await WriteJsonAsync(ProgressFileNameFor(ActiveProfileIndex), WatchProgress);
                }
            }
            finally
            {
                _ioLock.Release();
            }
            if (resetKey != null) QueueDeleteProgress(new List<string> { resetKey });
            ProgressChanged?.Invoke(this, EventArgs.Empty);
        }

        public async Task MarkWatchProgressCompletedAsync(string contentId, string videoId)
        {
            bool libraryChanged = false;
            WatchProgressItem completedItem = null;
            await _ioLock.WaitAsync();
            try
            {
                var item = WatchProgress.FirstOrDefault(p =>
                    string.Equals(p.ContentId, contentId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.VideoId, videoId, StringComparison.OrdinalIgnoreCase));
                if (item != null)
                {
                    completedItem = item;
                    if (item.DurationMs <= 0) item.DurationMs = 1000;
                    item.PositionMs = item.DurationMs;
                    item.LastWatchedUtc = DateTimeOffset.UtcNow;
                    InvalidateProgressIndex();
                    await WriteJsonAsync(ProgressFileNameFor(ActiveProfileIndex), WatchProgress);

                    var libItem = FindLibraryItem(item.ContentId, item.ContentType);
                    if (libItem != null && !string.Equals(LibraryStatus.Normalize(libItem.Status), LibraryStatus.Dropped, StringComparison.Ordinal))
                    {
                        libItem.Status = LibraryStatus.Completed;
                        libraryChanged = true;
                        InvalidateLibraryIndex();
                    await WriteJsonAsync(LibraryFileNameFor(ActiveProfileIndex), Library);
                    }
                }
            }
            finally
            {
                _ioLock.Release();
            }
            if (completedItem != null) QueuePushProgress(completedItem);
            ProgressChanged?.Invoke(this, EventArgs.Empty);
            if (libraryChanged) LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        public bool IsInLibrary(string id, string type)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            EnsureLibraryIndex();
            lock (_indexLock)
            {
                return _libraryKeys != null && _libraryKeys.Contains(id + "\n" + (type ?? string.Empty));
            }
        }

        public SavedLibraryItem GetLibraryItem(string id, string type)
        {
            return FindLibraryItem(id, type);
        }

        private SavedLibraryItem FindLibraryItem(string id, string type)
        {
            return Library.FirstOrDefault(x =>
                string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.Type, type, StringComparison.OrdinalIgnoreCase));
        }

        public async Task SetLibraryStatusAsync(SavedLibraryItem item, string status)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Id)) return;
            await _ioLock.WaitAsync();
            try
            {
                var target = FindLibraryItem(item.Id, item.Type);
                if (target == null) return;
                target.Status = LibraryStatus.Normalize(status);
                InvalidateLibraryIndex();
                    await WriteJsonAsync(LibraryFileNameFor(ActiveProfileIndex), Library);
            }
            finally
            {
                _ioLock.Release();
            }
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        public async Task ToggleLibraryAsync(SavedLibraryItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Id)) return;
            await _ioLock.WaitAsync();
            try
            {
                int existing = Library.FindIndex(x =>
                    string.Equals(x.Id, item.Id, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.Type, item.Type, StringComparison.OrdinalIgnoreCase));
                if (existing >= 0)
                {
                    Library.RemoveAt(existing);
                }
                else
                {
                    item.Status = LibraryStatus.Normalize(item.Status);
                    item.AddedUtc = DateTimeOffset.UtcNow;
                    Library.Insert(0, item);
                }
                InvalidateLibraryIndex();
                    await WriteJsonAsync(LibraryFileNameFor(ActiveProfileIndex), Library);
            }
            finally
            {
                _ioLock.Release();
            }
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Marks a movie or every episode of a series as watched/unwatched and updates the
        /// matching library entry (Completed / Watchlist) when present.
        /// </summary>
        public async Task SetContentWatchedAsync(Meta meta, bool watched)
        {
            if (meta == null || string.IsNullOrWhiteSpace(meta.Id)) return;

            bool progressChanged = false;
            bool libraryChanged = false;
            await _ioLock.WaitAsync();
            try
            {
                if (!meta.IsSeries)
                {
                    progressChanged = SetEpisodeWatchedLocked(meta, meta.Id, null, null, null, watched);
                }
                else
                {
                    var episodes = meta.Videos.Where(v => (v.Season ?? 0) > 0).ToList();
                    if (episodes.Count == 0) episodes = meta.Videos;
                    foreach (var ep in episodes)
                    {
                        if (SetEpisodeWatchedLocked(meta, ep.Id, ep.Title, ep.Season, ep.Episode, watched))
                            progressChanged = true;
                    }
                }

                if (progressChanged)
                {
                    if (WatchProgress.Count > MaxWatchProgressItems)
                    {
                        WatchProgress = WatchProgress.Take(MaxWatchProgressItems).ToList();
                    }
                    InvalidateProgressIndex();
                    await WriteJsonAsync(ProgressFileNameFor(ActiveProfileIndex), WatchProgress);
                }

                var libItem = FindLibraryItem(meta.Id, meta.Type);
                if (libItem != null)
                {
                    string next = watched ? LibraryStatus.Completed : LibraryStatus.Watchlist;
                    if (!string.Equals(LibraryStatus.Normalize(libItem.Status), next, StringComparison.Ordinal))
                    {
                        libItem.Status = next;
                        libraryChanged = true;
                        InvalidateLibraryIndex();
                    await WriteJsonAsync(LibraryFileNameFor(ActiveProfileIndex), Library);
                    }
                }
            }
            finally
            {
                _ioLock.Release();
            }

            if (progressChanged) ProgressChanged?.Invoke(this, EventArgs.Empty);
            if (libraryChanged) LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        private bool SetEpisodeWatchedLocked(Meta meta, string videoId, string episodeTitle, int? season, int? episode, bool watched)
        {
            if (string.IsNullOrWhiteSpace(videoId)) return false;

            var existing = WatchProgress.FirstOrDefault(p =>
                string.Equals(p.ContentId, meta.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.VideoId, videoId, StringComparison.OrdinalIgnoreCase));

            if (watched)
            {
                // Marking a whole show watched only needs to add the missing episodes.
                if (existing != null && existing.IsCompleted) return false;
                if (existing == null)
                {
                    existing = new WatchProgressItem
                    {
                        ContentId = meta.Id,
                        VideoId = videoId,
                        ContentType = meta.Type,
                        Title = meta.Name,
                        EpisodeTitle = episodeTitle,
                        Season = season,
                        Episode = episode,
                        Poster = meta.Poster,
                        Backdrop = meta.DisplayBackdrop,
                        DurationMs = 1000
                    };
                    WatchProgress.Insert(0, existing);
                }
                if (existing.DurationMs <= 0) existing.DurationMs = 1000;
                existing.PositionMs = existing.DurationMs;
                existing.LastWatchedUtc = DateTimeOffset.UtcNow;
                return true;
            }

            return WatchProgress.RemoveAll(p =>
                string.Equals(p.ContentId, meta.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.VideoId, videoId, StringComparison.OrdinalIgnoreCase)) > 0;
        }

        public static string CanonicalizeAddonUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            var trimmed = url.Trim();
            if (trimmed.StartsWith("stremio://", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = "https://" + trimmed.Substring("stremio://".Length);
            }

            int qIdx = trimmed.IndexOf('?');
            string path = qIdx >= 0 ? trimmed.Substring(0, qIdx) : trimmed;
            string query = qIdx >= 0 ? trimmed.Substring(qIdx) : string.Empty;

            path = path.TrimEnd('/');
            const string manifestSuffix = "/manifest.json";
            if (path.EndsWith(manifestSuffix, StringComparison.OrdinalIgnoreCase))
            {
                path = path.Substring(0, path.Length - manifestSuffix.Length).TrimEnd('/');
            }

            return path + query;
        }

        private static async Task<T> ReadJsonAsync<T>(string fileName) where T : class
        {
            try
            {
                var folder = ApplicationData.Current.LocalFolder;
                var item = await folder.TryGetItemAsync(fileName) as StorageFile;
                if (item == null) return null;
                string text = await FileIO.ReadTextAsync(item);
                if (string.IsNullOrWhiteSpace(text)) return null;
                return JsonConvert.DeserializeObject<T>(text);
            }
            catch
            {
                return null;
            }
        }

        private static async Task WriteJsonAsync<T>(string fileName, T data)
        {
            var folder = ApplicationData.Current.LocalFolder;
            string json = await Task.Run(() => JsonConvert.SerializeObject(data, Formatting.None));
            string tempName = fileName + ".tmp";
            var tempFile = await folder.CreateFileAsync(tempName, CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(tempFile, json);

            var targetItem = await folder.TryGetItemAsync(fileName) as StorageFile;
            if (targetItem != null)
            {
                await tempFile.MoveAndReplaceAsync(targetItem);
            }
            else
            {
                await tempFile.RenameAsync(fileName, NameCollisionOption.ReplaceExisting);
            }
        }
    }
}
