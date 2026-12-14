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
        private const string ProgressFileName = "nuvio_progress.json";
        private const string LibraryFileName = "nuvio_library.json";

        private readonly SemaphoreSlim _ioLock = new SemaphoreSlim(1, 1);

        public static readonly SettingsService Instance = new SettingsService();

        public AppSettings Settings { get; private set; } = new AppSettings();
        public List<InstalledAddonConfig> Addons { get; private set; } = new List<InstalledAddonConfig>();
        public List<WatchProgressItem> WatchProgress { get; private set; } = new List<WatchProgressItem>();
        public List<SavedLibraryItem> Library { get; private set; } = new List<SavedLibraryItem>();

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

                WatchProgress = await ReadJsonAsync<List<WatchProgressItem>>(ProgressFileName) ?? new List<WatchProgressItem>();
                Library = await ReadJsonAsync<List<SavedLibraryItem>>(LibraryFileName) ?? new List<SavedLibraryItem>();
                _initialized = true;
            }
            finally
            {
                _ioLock.Release();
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

        public async Task UpsertWatchProgressAsync(WatchProgressItem progress)
        {
            if (progress == null || string.IsNullOrWhiteSpace(progress.ContentId)) return;

            await _ioLock.WaitAsync();
            try
            {
                WatchProgress.RemoveAll(p =>
                    string.Equals(p.ContentId, progress.ContentId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.VideoId, progress.VideoId, StringComparison.OrdinalIgnoreCase));

                progress.LastWatchedUtc = DateTimeOffset.UtcNow;
                WatchProgress.Insert(0, progress);
                if (WatchProgress.Count > 100)
                {
                    WatchProgress = WatchProgress.Take(100).ToList();
                }

                await WriteJsonAsync(ProgressFileName, WatchProgress);
            }
            finally
            {
                _ioLock.Release();
            }
            ProgressChanged?.Invoke(this, EventArgs.Empty);
        }

        public WatchProgressItem GetProgressForEpisode(string contentId, string videoId)
        {
            return WatchProgress.FirstOrDefault(p =>
                string.Equals(p.ContentId, contentId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.VideoId, videoId, StringComparison.OrdinalIgnoreCase));
        }

        public List<WatchProgressItem> GetContinueWatching()
        {
            return WatchProgress
                .Where(p => !p.IsCompleted && p.PositionMs > 5000)
                .OrderByDescending(p => p.LastWatchedUtc)
                .Take(20)
                .ToList();
        }

        public async Task RemoveWatchProgressAsync(string contentId, string videoId)
        {
            await _ioLock.WaitAsync();
            try
            {
                int removed = WatchProgress.RemoveAll(p =>
                    string.Equals(p.ContentId, contentId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.VideoId, videoId, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    await WriteJsonAsync(ProgressFileName, WatchProgress);
                }
            }
            finally
            {
                _ioLock.Release();
            }
            ProgressChanged?.Invoke(this, EventArgs.Empty);
        }

        public async Task ResetWatchProgressAsync(string contentId, string videoId)
        {
            await _ioLock.WaitAsync();
            try
            {
                var item = WatchProgress.FirstOrDefault(p =>
                    string.Equals(p.ContentId, contentId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.VideoId, videoId, StringComparison.OrdinalIgnoreCase));
                if (item != null)
                {
                    item.PositionMs = 0;
                    item.LastWatchedUtc = DateTimeOffset.UtcNow;
                    await WriteJsonAsync(ProgressFileName, WatchProgress);
                }
            }
            finally
            {
                _ioLock.Release();
            }
            ProgressChanged?.Invoke(this, EventArgs.Empty);
        }

        public async Task MarkWatchProgressCompletedAsync(string contentId, string videoId)
        {
            await _ioLock.WaitAsync();
            try
            {
                var item = WatchProgress.FirstOrDefault(p =>
                    string.Equals(p.ContentId, contentId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.VideoId, videoId, StringComparison.OrdinalIgnoreCase));
                if (item != null)
                {
                    if (item.DurationMs <= 0) item.DurationMs = 1000;
                    item.PositionMs = item.DurationMs;
                    item.LastWatchedUtc = DateTimeOffset.UtcNow;
                    await WriteJsonAsync(ProgressFileName, WatchProgress);
                }
            }
            finally
            {
                _ioLock.Release();
            }
            ProgressChanged?.Invoke(this, EventArgs.Empty);
        }

        public bool IsInLibrary(string id, string type)
        {
            return Library.Any(x =>
                string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.Type, type, StringComparison.OrdinalIgnoreCase));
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
                    item.AddedUtc = DateTimeOffset.UtcNow;
                    Library.Insert(0, item);
                }
                await WriteJsonAsync(LibraryFileName, Library);
            }
            finally
            {
                _ioLock.Release();
            }
            LibraryChanged?.Invoke(this, EventArgs.Empty);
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
            string json = JsonConvert.SerializeObject(data, Formatting.Indented);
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
