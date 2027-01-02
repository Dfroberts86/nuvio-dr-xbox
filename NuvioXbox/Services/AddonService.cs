using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NuvioXbox.Helpers;
using NuvioXbox.Models;
using Windows.Storage;

namespace NuvioXbox.Services
{
    public sealed class AddonService
    {
        public static readonly AddonService Instance = new AddonService();

        private readonly HttpClient _http;
        private readonly ConcurrentDictionary<string, Addon> _manifestCache = new ConcurrentDictionary<string, Addon>(StringComparer.OrdinalIgnoreCase);
        // Cap simultaneous manifest fetches: with many addons installed (often
        // sharing hosts) firing every request at once causes connection
        // queuing, rate-limiting and timeouts, so addons fail to load.
        private readonly SemaphoreSlim _manifestGate = new SemaphoreSlim(6);
        // Same for catalogs: Home requests every Home-eligible catalog of
        // every enabled addon; with 100+ addons that is hundreds of
        // simultaneous requests and can crash/slow the app (issue #2).
        private readonly SemaphoreSlim _catalogGate = new SemaphoreSlim(8);
        private readonly ConcurrentDictionary<string, Lazy<Task<Addon>>> _manifestInFlight = new ConcurrentDictionary<string, Lazy<Task<Addon>>>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DateTime> _manifestFailures = new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _manifestErrors = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan ManifestFailureTtl = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan CatalogCacheTtl = TimeSpan.FromMinutes(3);
        private static readonly TimeSpan MetaCacheTtl = TimeSpan.FromMinutes(10);

        private sealed class CatalogCacheEntry
        {
            public CatalogRow Row;
            public DateTime CachedAtUtc;
        }

        private sealed class MetaCacheEntry
        {
            public Meta Meta;
            public DateTime CachedAtUtc;
        }

        private readonly ConcurrentDictionary<string, CatalogCacheEntry> _catalogCache =
            new ConcurrentDictionary<string, CatalogCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Lazy<Task<CatalogRow>>> _catalogInFlight =
            new ConcurrentDictionary<string, Lazy<Task<CatalogRow>>>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, MetaCacheEntry> _metaCache =
            new ConcurrentDictionary<string, MetaCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Lazy<Task<Meta>>> _metaInFlight =
            new ConcurrentDictionary<string, Lazy<Task<Meta>>>(StringComparer.OrdinalIgnoreCase);

        public void ClearResponseCaches()
        {
            _catalogCache.Clear();
            _metaCache.Clear();
        }
        private static Meta CloneMeta(Meta source)
        {
            if (source == null) return null;
            return new Meta
            {
                Id = source.Id,
                Type = source.Type,
                Name = source.Name,
                Poster = source.Poster,
                Background = source.Background,
                Logo = source.Logo,
                Description = source.Description,
                ReleaseInfo = source.ReleaseInfo,
                Status = source.Status,
                ImdbRating = source.ImdbRating,
                ImdbId = source.ImdbId,
                Genres = source.Genres != null ? new List<string>(source.Genres) : new List<string>(),
                Runtime = source.Runtime,
                Directors = source.Directors != null ? new List<string>(source.Directors) : new List<string>(),
                Writers = source.Writers != null ? new List<string>(source.Writers) : new List<string>(),
                Cast = source.Cast != null ? source.Cast.Select(c => c == null ? null : new MetaCastMember
                {
                    Name = c.Name,
                    Character = c.Character,
                    Photo = c.Photo
                }).ToList() : new List<MetaCastMember>(),
                Videos = source.Videos != null ? source.Videos.Select(v => v == null ? null : new VideoEpisode
                {
                    Id = v.Id,
                    Title = v.Title,
                    Released = v.Released,
                    Thumbnail = v.Thumbnail,
                    Season = v.Season,
                    Episode = v.Episode,
                    Overview = v.Overview,
                    Runtime = v.Runtime,
                    Available = v.Available,
                    ProgressRatio = v.ProgressRatio,
                    IsWatched = v.IsWatched,
                    HideThumbnailAsSpoiler = v.HideThumbnailAsSpoiler
                }).ToList() : new List<VideoEpisode>(),
                Country = source.Country,
                Language = source.Language,
                AddonBaseUrl = source.AddonBaseUrl
            };
        }

        private static string ProfileAddonKey()
        {
            try
            {
                var settings = SettingsService.Instance.Settings;
                return SettingsService.Instance.ActiveProfileIndex + "|" +
                    string.Join(",", SettingsService.Instance.Addons
                        .Select(a => (a.Url ?? string.Empty) + (a.Enabled ? ":1" : ":0")));
            }
            catch
            {
                return "default";
            }
        }


        private AddonService()
        {
            _http = new HttpClient
            {
                // Stream aggregation addons can take a while to answer.
                Timeout = TimeSpan.FromSeconds(45)
            };
            _http.DefaultRequestHeaders.UserAgent.Clear();
            AppInfo.ApplyUserAgent(_http);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.7");
            // Never serve a cached addon response: an empty stream result
            // cached before an addon was reconfigured would stick around.
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Cache-Control", "no-cache");
            try { SettingsService.Instance.AddonsChanged += (sender, args) => ClearResponseCaches(); } catch { }
        }

        public Task<List<Addon>> GetInstalledAddonsAsync(bool forceRefresh = false, ConcurrentDictionary<string, string> errors = null)
        {
            return GetInstalledAddonsAsync(forceRefresh, errors, CancellationToken.None);
        }

        public async Task<List<Addon>> GetInstalledAddonsAsync(
            bool forceRefresh,
            ConcurrentDictionary<string, string> errors,
            CancellationToken cancellationToken)
        {
            if (forceRefresh) ClearResponseCaches();
            var configs = SettingsService.Instance.Addons.ToList();
            var tasks = configs.Select(async cfg =>
            {
                var addon = await FetchManifestAsync(cfg.Url, forceRefresh,
                    err => { if (errors != null) errors[cfg.Url] = err; }, cancellationToken);
                if (addon != null)
                {
                    addon.Enabled = cfg.Enabled;
                }
                return addon;
            });

            var results = await Task.WhenAll(tasks);
            return results.Where(a => a != null).ToList();
        }

        public async Task<Addon> FetchManifestAsync(string rawBaseUrl, bool forceRefresh = false, Action<string> onError = null, CancellationToken cancellationToken = default)
        {
            string baseUrl = SettingsService.CanonicalizeAddonUrl(rawBaseUrl);
            if (string.IsNullOrWhiteSpace(baseUrl)) return null;

            if (!forceRefresh && _manifestCache.TryGetValue(baseUrl, out var cached))
            {
                return cached;
            }

            // Disk-cached manifest: on a cold launch every manifest used to be
            // re-fetched over the network before any catalog request could
            // start, which is most of the wait before Home shows addon rows.
            // Serve the cached copy immediately and refresh in the background
            // when it is older than 6 hours.
            if (!forceRefresh)
            {
                var diskCached = await ReadManifestCacheAsync(baseUrl);
                if (diskCached != null)
                {
                    _manifestCache[baseUrl] = diskCached.Addon;
                    if (diskCached.IsStale)
                    {
                        var ignored = FetchManifestCoreAsync(baseUrl, CancellationToken.None);
                    }
                    return diskCached.Addon;
                }
            }

            // Negative-cache failures briefly: without this, every page
            // (Home, Discover, Search, streams, subtitles) re-fires a
            // request for every dead/slow addon, multiplying the load.
            // The failure timestamp is persisted across launches so dead
            // addons don't add 15s timeouts to every cold start.
            if (!forceRefresh && !_manifestFailures.ContainsKey(baseUrl))
            {
                var diskFailure = await ReadManifestFailureAsync(baseUrl);
                if (diskFailure != null)
                {
                    _manifestFailures[baseUrl] = diskFailure.FailedAtUtc;
                    _manifestErrors[baseUrl] = diskFailure.Error ?? "manifest fetch failed";
                }
            }
            if (!forceRefresh &&
                _manifestFailures.TryGetValue(baseUrl, out var failedAt) &&
                (DateTime.UtcNow - failedAt) < ManifestFailureTtl)
            {
                if (_manifestErrors.TryGetValue(baseUrl, out var lastError))
                {
                    onError?.Invoke(lastError);
                }
                return null;
            }

            if (!forceRefresh)
            {
                // Coalesce concurrent requests for the same manifest into one.
                var inFlight = _manifestInFlight.GetOrAdd(baseUrl,
                    key => new Lazy<Task<Addon>>(() => FetchManifestCoreAsync(key, cancellationToken))).Value;
                try
                {
                    var result = await inFlight;
                    if (result == null && _manifestErrors.TryGetValue(baseUrl, out var coalescedError))
                    {
                        onError?.Invoke(coalescedError);
                    }
                    return result;
                }
                finally
                {
                    _manifestInFlight.TryRemove(baseUrl, out _);
                }
            }

            var fetched = await FetchManifestCoreAsync(baseUrl, cancellationToken);
            if (fetched == null && _manifestErrors.TryGetValue(baseUrl, out var fetchError))
            {
                onError?.Invoke(fetchError);
            }
            return fetched;
        }

        private async Task<Addon> FetchManifestCoreAsync(string baseUrl, CancellationToken cancellationToken = default)
        {
            string manifestUrl = BuildAddonUrl(baseUrl, "/manifest.json");
            await _manifestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(15));
                    try
                    {
                        using (var response = await _http.GetAsync(manifestUrl, cts.Token))
                        {
                            response.EnsureSuccessStatusCode();
                            string json = await response.Content.ReadAsStringAsync();
                            var obj = JObject.Parse(json);
                            var addon = ParseManifest(obj, baseUrl);
                            _manifestCache[baseUrl] = addon;
                            _manifestFailures.TryRemove(baseUrl, out _);
                            _manifestErrors.TryRemove(baseUrl, out _);
                            var ignored = WriteManifestCacheAsync(baseUrl, json);
                            var ignoredFailureDelete = DeleteManifestFailureAsync(baseUrl);
                            return addon;
                        }
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested)
                    {
                        const string reason = "timed out or cancelled after 15s";
                        P2PDiagnostics.Log($"[addon] manifest {reason} for {UrlShapeOf(baseUrl)}");
                        _manifestFailures[baseUrl] = DateTime.UtcNow;
                        _manifestErrors[baseUrl] = reason;
                        var ignored = WriteManifestFailureAsync(baseUrl, reason);
                        return null;
                    }
                    catch (Exception ex)
                    {
                        string reason = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                        P2PDiagnostics.Log($"[addon] manifest error for {UrlShapeOf(baseUrl)}: {ex.GetType().Name}: {reason}");
                        _manifestFailures[baseUrl] = DateTime.UtcNow;
                        _manifestErrors[baseUrl] = reason;
                        var ignored = WriteManifestFailureAsync(baseUrl, reason);
                        return null;
                    }
                }
            }
            finally
            {
                _manifestGate.Release();
            }
        }

        private sealed class DiskCachedManifest
        {
            public Addon Addon;
            public bool IsStale;
        }

        private sealed class DiskCachedFailure
        {
            public DateTime FailedAtUtc;
            public string Error;
        }

        private static string ManifestFailureFileName(string baseUrl)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(baseUrl.ToLowerInvariant()));
                var sb = new StringBuilder("manifest_fail_");
                for (int i = 0; i < 16; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                sb.Append(".txt");
                return sb.ToString();
            }
        }

        private async Task<DiskCachedFailure> ReadManifestFailureAsync(string baseUrl)
        {
            try
            {
                var item = await ApplicationData.Current.LocalFolder.TryGetItemAsync(ManifestFailureFileName(baseUrl));
                if (!(item is StorageFile file)) return null;
                string text = await FileIO.ReadTextAsync(file);
                if (string.IsNullOrWhiteSpace(text)) return null;
                string[] lines = text.Split('\n', 2);
                if (lines.Length == 0 || !long.TryParse(lines[0].Trim(), out long ticks)) return null;
                DateTime failedAt = new DateTime(ticks, DateTimeKind.Utc);
                if ((DateTime.UtcNow - failedAt) >= ManifestFailureTtl) return null;
                return new DiskCachedFailure
                {
                    FailedAtUtc = failedAt,
                    Error = lines.Length > 1 ? lines[1].Trim() : "manifest fetch failed"
                };
            }
            catch
            {
                return null;
            }
        }

        private async Task WriteManifestFailureAsync(string baseUrl, string reason)
        {
            try
            {
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(
                    ManifestFailureFileName(baseUrl), CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, DateTime.UtcNow.Ticks + "\n" + (reason ?? string.Empty));
            }
            catch
            {
            }
        }

        private async Task DeleteManifestFailureAsync(string baseUrl)
        {
            try
            {
                var item = await ApplicationData.Current.LocalFolder.TryGetItemAsync(ManifestFailureFileName(baseUrl));
                if (item is StorageFile file)
                    await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch
            {
            }
        }

        private static string ManifestCacheFileName(string baseUrl)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(baseUrl.ToLowerInvariant()));
                var sb = new StringBuilder("manifest_");
                for (int i = 0; i < 16; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                sb.Append(".json");
                return sb.ToString();
            }
        }

        private async Task<DiskCachedManifest> ReadManifestCacheAsync(string baseUrl)
        {
            try
            {
                var item = await ApplicationData.Current.LocalFolder
                    .TryGetItemAsync(ManifestCacheFileName(baseUrl));
                if (!(item is StorageFile file)) return null;

                string json = await FileIO.ReadTextAsync(file);
                if (string.IsNullOrWhiteSpace(json)) return null;

                var addon = ParseManifest(JObject.Parse(json), baseUrl);
                bool isStale = true;
                try
                {
                    var props = await file.GetBasicPropertiesAsync();
                    isStale = (DateTimeOffset.UtcNow - props.DateModified) > TimeSpan.FromHours(6);
                }
                catch
                {
                }
                return new DiskCachedManifest { Addon = addon, IsStale = isStale };
            }
            catch
            {
                return null;
            }
        }

        private async Task WriteManifestCacheAsync(string baseUrl, string json)
        {
            try
            {
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(
                    ManifestCacheFileName(baseUrl), CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, json);
            }
            catch
            {
                // Cache write failure just means a network fetch next launch.
            }
        }

        public async Task<Addon> GetFallbackCatalogAddonAsync()
        {
            var addon = await FetchManifestAsync("https://v3-cinemeta.strem.io", forceRefresh: false);
            if (addon != null)
            {
                addon.Enabled = true;
            }
            return addon;
        }

        public async Task<CatalogRow> GetCatalogAsync(
            Addon addon,
            AddonCatalogDescriptor catalog,
            int skip = 0,
            Dictionary<string, string> extraArgs = null,
            CancellationToken cancellationToken = default)
        {
            if (addon == null || catalog == null) return null;

            var cacheArgs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (catalog.GetRequiredExtraDefaults() != null)
            {
                foreach (var kv in catalog.GetRequiredExtraDefaults()) cacheArgs[kv.Key] = kv.Value;
            }
            if (extraArgs != null)
            {
                foreach (var kv in extraArgs) cacheArgs[kv.Key] = kv.Value;
            }
            if (skip > 0 && !cacheArgs.ContainsKey("skip")) cacheArgs["skip"] = skip.ToString();
            string cacheKey = ProfileAddonKey() + "|" + addon.BaseUrl + "|" + catalog.Type + "|" + catalog.Id + "|" + skip + "|" +
                string.Join("&", cacheArgs.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(kv => kv.Key + "=" + kv.Value));

            bool cancellable = cancellationToken.CanBeCanceled;
            if (!cancellable)
            {
                if (_catalogCache.TryGetValue(cacheKey, out var hit) &&
                    (DateTime.UtcNow - hit.CachedAtUtc) < CatalogCacheTtl)
                {
                    return hit.Row;
                }
                var lazy = _catalogInFlight.GetOrAdd(cacheKey, _ => new Lazy<Task<CatalogRow>>(
                    () => GetCatalogCoreAsync(addon, catalog, skip, extraArgs, CancellationToken.None),
                    LazyThreadSafetyMode.ExecutionAndPublication));
                try
                {
                    var row = await lazy.Value.ConfigureAwait(false);
                    if (row != null)
                        _catalogCache[cacheKey] = new CatalogCacheEntry { Row = row, CachedAtUtc = DateTime.UtcNow };
                    return row;
                }
                finally
                {
                    ((IDictionary<string, Lazy<Task<CatalogRow>>>)_catalogInFlight)
                        .Remove(new KeyValuePair<string, Lazy<Task<CatalogRow>>>(cacheKey, lazy));
                }
            }

            return await GetCatalogCoreAsync(addon, catalog, skip, extraArgs, cancellationToken).ConfigureAwait(false);
        }

        private async Task<CatalogRow> GetCatalogCoreAsync(
            Addon addon,
            AddonCatalogDescriptor catalog,
            int skip,
            Dictionary<string, string> extraArgs,
            CancellationToken cancellationToken)
        {
            var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Required catalog extras with defaults must be sent or the addon returns
            // an empty/error row. Caller selections override those defaults.
            if (catalog?.GetRequiredExtraDefaults() != null)
            {
                foreach (var kv in catalog.GetRequiredExtraDefaults())
                    args[kv.Key] = kv.Value;
            }
            if (extraArgs != null)
            {
                foreach (var kv in extraArgs) args[kv.Key] = kv.Value;
            }

            if (skip > 0 && !args.ContainsKey("skip"))
            {
                args["skip"] = skip.ToString();
            }

            string path;
            if (args.Count == 0)
            {
                path = $"/catalog/{Uri.EscapeDataString(catalog.Type)}/{Uri.EscapeDataString(catalog.Id)}.json";
            }
            else
            {
                string encoded = string.Join("&", args.Select(kv =>
                    $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
                path = $"/catalog/{Uri.EscapeDataString(catalog.Type)}/{Uri.EscapeDataString(catalog.Id)}/{encoded}.json";
            }

            string url = BuildAddonUrl(addon.BaseUrl, path);
            string json;
            await _catalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(15));
                    using (var response = await _http.GetAsync(url, cts.Token).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                _catalogGate.Release();
            }

            return await Task.Run(() => ParseCatalogJson(json, addon, catalog)).ConfigureAwait(false);
        }

        private static CatalogRow ParseCatalogJson(string json, Addon addon, AddonCatalogDescriptor catalog)
        {
            var root = JObject.Parse(json);
            var metas = root["metas"] as JArray ?? new JArray();

            var items = new List<MetaPreview>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var token in metas)
            {
                if (!(token is JObject m)) continue;
                string id = m.Value<string>("id");
                if (string.IsNullOrWhiteSpace(id) || !seenIds.Add(id)) continue;

                items.Add(new MetaPreview
                {
                    Id = id,
                    Type = ReadScalarAsString(m["type"]) ?? catalog.Type,
                    Name = ReadScalarAsString(m["name"]) ?? id,
                    Poster = ImageUrlHelper.SanitizeHttpUrl(ReadScalarAsString(m["poster"])),
                    PosterShape = ReadScalarAsString(m["posterShape"]) ?? "poster",
                    Background = ImageUrlHelper.SanitizeHttpUrl(ReadScalarAsString(m["background"]) ?? ReadScalarAsString(m["landscapePoster"])),
                    Logo = ImageUrlHelper.SanitizeHttpUrl(ReadScalarAsString(m["logo"])),
                    Description = ReadScalarAsString(m["description"]),
                    ReleaseInfo = ReadScalarAsString(m["releaseInfo"]),
                    ImdbRating = ReadScalarAsString(m["imdbRating"]),
                    Genres = ParseStringList(m["genres"]),
                    Runtime = ReadScalarAsString(m["runtime"]),
                    AddonBaseUrl = addon.BaseUrl
                });
            }

            return new CatalogRow
            {
                AddonId = addon.Id,
                AddonName = addon.Name,
                AddonBaseUrl = addon.BaseUrl,
                CatalogId = catalog.Id,
                CatalogName = catalog.Name,
                Type = catalog.Type,
                Items = items
            };
        }

        public async Task<Meta> GetMetaAsync(string type, string id, string preferredAddonBaseUrl = null, CancellationToken cancellationToken = default)
        {
            bool cancellable = cancellationToken.CanBeCanceled;
            string cacheKey = ProfileAddonKey() + "|" + type + "|" + id + "|" + (preferredAddonBaseUrl ?? string.Empty);
            if (!cancellable)
            {
                if (_metaCache.TryGetValue(cacheKey, out var hit) &&
                    (DateTime.UtcNow - hit.CachedAtUtc) < MetaCacheTtl)
                {
                    return CloneMeta(hit.Meta);
                }
                var lazy = _metaInFlight.GetOrAdd(cacheKey, _ => new Lazy<Task<Meta>>(
                    () => GetMetaCoreAsync(type, id, preferredAddonBaseUrl, CancellationToken.None),
                    LazyThreadSafetyMode.ExecutionAndPublication));
                try
                {
                    var meta = await lazy.Value.ConfigureAwait(false);
                    bool expectEpisodes = string.Equals(type, "series", StringComparison.OrdinalIgnoreCase);
                    if (meta != null && (!expectEpisodes || meta.Videos.Count > 0))
                        _metaCache[cacheKey] = new MetaCacheEntry { Meta = CloneMeta(meta), CachedAtUtc = DateTime.UtcNow };
                    return CloneMeta(meta);
                }
                finally
                {
                    ((IDictionary<string, Lazy<Task<Meta>>>)_metaInFlight)
                        .Remove(new KeyValuePair<string, Lazy<Task<Meta>>>(cacheKey, lazy));
                }
            }

            return await GetMetaCoreAsync(type, id, preferredAddonBaseUrl, cancellationToken).ConfigureAwait(false);
        }

        private async Task<Meta> GetMetaCoreAsync(string type, string id, string preferredAddonBaseUrl, CancellationToken cancellationToken)
        {
            var addons = await GetInstalledAddonsAsync(false, null, cancellationToken).ConfigureAwait(false);
            var candidates = addons
                .Where(a => a.Enabled && a.SupportsResource("meta", type, id))
                .OrderByDescending(a => string.Equals(a.BaseUrl, preferredAddonBaseUrl, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (candidates.Count == 0 && !string.IsNullOrWhiteSpace(preferredAddonBaseUrl))
            {
                var pref = await FetchManifestAsync(preferredAddonBaseUrl, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (pref != null) candidates.Add(pref);
            }

            Meta bestMeta = null;
            bool expectEpisodes = string.Equals(type, "series", StringComparison.OrdinalIgnoreCase);

            foreach (var addon in candidates)
            {
                if (cancellationToken.IsCancellationRequested) return bestMeta;
                try
                {
                    string path = $"/meta/{Uri.EscapeDataString(type)}/{Uri.EscapeDataString(id)}.json";
                    string url = BuildAddonUrl(addon.BaseUrl, path);
                    string json;
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(12));
                        using (var response = await _http.GetAsync(url, cts.Token).ConfigureAwait(false))
                        {
                            response.EnsureSuccessStatusCode();
                            json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        }
                    }
                    var root = JObject.Parse(json);
                    if (root["meta"] is JObject m)
                    {
                        var captured = m;
                        var parsed = await Task.Run(() => ParseMeta(captured, type, addon.BaseUrl)).ConfigureAwait(false);
                        if (bestMeta == null)
                        {
                            bestMeta = parsed;
                        }
                        else if (bestMeta.Videos.Count == 0 && parsed.Videos.Count > 0)
                        {
                            bestMeta.Videos = parsed.Videos;
                        }

                        if (!expectEpisodes || bestMeta.Videos.Count > 0)
                        {
                            return bestMeta;
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return bestMeta;
                }
                catch
                {
                    // Try next supporting meta addon
                }
            }

            return bestMeta;
        }

        public Task<List<AddonStreamsGroup>> GetStreamsAsync(string type, string videoId)
        {
            return GetStreamsProgressiveAsync(type, videoId, null, forceRefreshManifests: false, CancellationToken.None);
        }

        public async Task<List<AddonStreamsGroup>> GetStreamsProgressiveAsync(
            string type,
            string videoId,
            Action<AddonStreamsGroup> onAddonCompleted,
            bool forceRefreshManifests = false,
            CancellationToken cancellationToken = default)
        {
            var enabledConfigs = SettingsService.Instance.Addons
                .Where(c => c.Enabled)
                .ToList();
            try
            {
                P2PDiagnostics.Log($"[streams] querying {enabledConfigs.Count} addon(s)");
            }
            catch { }

            var tasks = enabledConfigs.Select(async cfg =>
            {
                AddonStreamsGroup group;
                try
                {
                    string manifestError = null;
                    var addon = await FetchManifestAsync(cfg.Url, forceRefresh: forceRefreshManifests, onError: err => manifestError = err, cancellationToken: cancellationToken).ConfigureAwait(false);
                    if (addon == null)
                    {
                        string shape = UrlShapeOf(SettingsService.CanonicalizeAddonUrl(cfg.Url));
                        group = new AddonStreamsGroup
                        {
                            AddonName = shape,
                            ErrorMessage = "Failed to fetch manifest.json" +
                                (string.IsNullOrWhiteSpace(manifestError) ? " (check addon URL or network)." : $": {manifestError}")
                        };
                        onAddonCompleted?.Invoke(group);
                        return group;
                    }
                    addon.Enabled = true;

                    group = new AddonStreamsGroup
                    {
                        AddonName = addon.Name,
                        AddonLogo = addon.Logo
                    };

                    if (addon.Resources.Count > 0 && !addon.DeclaresResource("stream"))
                    {
                        string declared = string.Join(", ", addon.Resources
                            .Select(r => r.Name)
                            .Where(n => !string.IsNullOrWhiteSpace(n))
                            .Distinct(StringComparer.OrdinalIgnoreCase));
                        group.ErrorMessage =
                            $"Skipped: manifest declares no stream resource (declared: {declared}) for type '{type}' / id '{videoId}'.";
                        group.IsSkippedNonStream = true;
                        onAddonCompleted?.Invoke(group);
                        return group;
                    }

                    string path = $"/stream/{Uri.EscapeDataString(type)}/{Uri.EscapeDataString(videoId)}.json";
                    string url = BuildAddonUrl(addon.BaseUrl, path);
                    int statusCode;
                    string json;
                    using (var addonCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        addonCts.CancelAfter(TimeSpan.FromSeconds(18));
                        using (var response = await _http.GetAsync(url, addonCts.Token).ConfigureAwait(false))
                        {
                            statusCode = (int)response.StatusCode;
                            json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        }
                    }

                    var parsedStreams = await Task.Run(() =>
                    {
                        var parsed = new List<StreamItem>();
                        var root = JObject.Parse(json);
                        var arr = root["streams"] as JArray ?? new JArray();
                        foreach (var token in arr)
                        {
                            if (!(token is JObject s)) continue;
                            parsed.Add(ParseStream(s, addon));
                        }
                        return parsed;
                    }).ConfigureAwait(false);
                    group.Streams.AddRange(parsedStreams);

                    // Parity with NuvioTV: if /stream returned 0 results and the addon
                    // supports meta for this type/id, try inline streams from /meta.
                    if (group.Streams.Count == 0 && addon.SupportsResource("meta", type, videoId))
                    {
                        var inlineStreams = await FetchInlineStreamsFromMetaAsync(addon, type, videoId, cancellationToken);
                        if (inlineStreams.Count > 0)
                        {
                            group.Streams.AddRange(inlineStreams);
                        }
                    }

                    if (group.Streams.Count == 0)
                    {
                        string snippet = (json ?? string.Empty)
                            .Replace("\r", " ").Replace("\n", " ").Trim();
                        if (snippet.Length > 180) snippet = snippet.Substring(0, 180) + "...";
                        group.ErrorMessage =
                            $"Returned 0 streams (HTTP {statusCode}): {snippet} " +
                            $"[manifest stream types: {StreamTypesOf(addon)}; " +
                            $"url shape: {UrlShapeOf(addon.BaseUrl)}]";
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    group = new AddonStreamsGroup
                    {
                        AddonName = UrlShapeOf(SettingsService.CanonicalizeAddonUrl(cfg.Url)),
                        ErrorMessage = "Timed out after 18s."
                    };
                }
                catch (Exception ex)
                {
                    group = new AddonStreamsGroup
                    {
                        AddonName = UrlShapeOf(SettingsService.CanonicalizeAddonUrl(cfg.Url)),
                        ErrorMessage = "Request failed: " + ex.Message
                    };
                }

                if (!cancellationToken.IsCancellationRequested)
                {
                    onAddonCompleted?.Invoke(group);
                }
                return group;
            });

            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            return results.ToList();
        }

        private async Task<List<StreamItem>> FetchInlineStreamsFromMetaAsync(
            Addon addon,
            string type,
            string videoId,
            CancellationToken cancellationToken)
        {
            var list = new List<StreamItem>();
            try
            {
                string metaId = ExtractMetaId(videoId);
                string path = $"/meta/{Uri.EscapeDataString(type)}/{Uri.EscapeDataString(metaId)}.json";
                string url = BuildAddonUrl(addon.BaseUrl, path);
                using (var metaCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    metaCts.CancelAfter(TimeSpan.FromSeconds(4));
                    using (var response = await _http.GetAsync(url, metaCts.Token))
                    {
                        if (!response.IsSuccessStatusCode) return list;
                        string json = await response.Content.ReadAsStringAsync();
                        var root = JObject.Parse(json);
                        var metaObj = root["meta"] as JObject;
                        if (metaObj == null) return list;

                        if (metaObj["videos"] is JArray videos)
                        {
                            var match = videos.OfType<JObject>()
                                .FirstOrDefault(v => string.Equals(v.Value<string>("id"), videoId, StringComparison.OrdinalIgnoreCase));
                            if (match?["streams"] is JArray vidStreams)
                            {
                                foreach (var token in vidStreams.OfType<JObject>())
                                {
                                    list.Add(ParseStream(token, addon));
                                }
                            }
                        }

                        if (list.Count == 0 && metaObj["streams"] is JArray topStreams)
                        {
                            foreach (var token in topStreams.OfType<JObject>())
                            {
                                list.Add(ParseStream(token, addon));
                            }
                        }
                    }
                }
            }
            catch
            {
                // Best-effort fallback matching NuvioTV.
            }
            return list;
        }

        private static string ExtractMetaId(string videoId)
        {
            if (string.IsNullOrWhiteSpace(videoId)) return videoId;
            var parts = videoId.Split(':');
            if (parts.Length <= 1) return videoId;

            int trailingNumeric = 0;
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                if (int.TryParse(parts[i], out _)) trailingNumeric++;
                else break;
            }

            bool isImdbOrNumeric = parts[0].StartsWith("tt", StringComparison.OrdinalIgnoreCase)
                || int.TryParse(parts[0], out _);
            int minSegments = isImdbOrNumeric ? 1 : 2;
            int toDrop = Math.Min(trailingNumeric, Math.Max(0, parts.Length - minSegments));
            return toDrop > 0 ? string.Join(":", parts.Take(parts.Length - toDrop)) : videoId;
        }

        private static string StreamTypesOf(Addon addon)
        {
            var streamResources = addon.Resources
                .Where(r => string.Equals(r.Name, "stream", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (streamResources.Count == 0) return "none declared";

            var types = streamResources
                .SelectMany(r => r.Types.Count > 0 ? r.Types : addon.Types)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return types.Count > 0 ? string.Join(",", types) : "any";
        }

        // Host + query key names only; never path segments, because token/config
        // data is commonly carried in the first (or later) path segment.
        private static string UrlShapeOf(string baseUrl)
        {
            try
            {
                var uri = new Uri(baseUrl);
                string[] segments = uri.AbsolutePath.Split(
                    new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                string shape = uri.Host
                    + (segments.Length > 0 ? "/<...>" : string.Empty);
                if (!string.IsNullOrEmpty(uri.Query))
                {
                    string keys = string.Join(",", uri.Query.TrimStart('?')
                        .Split('&')
                        .Select(pair => pair.Split('=')[0])
                        .Where(k => k.Length > 0));
                    shape += "?" + keys;
                }
                return shape;
            }
            catch
            {
                return "unparseable";
            }
        }

        public async Task<List<SubtitleTrack>> GetSubtitlesAsync(string type, string videoId, CancellationToken cancellationToken = default)
        {
            var addons = await GetInstalledAddonsAsync(false, null, cancellationToken);
            var subAddons = addons
                .Where(a => a.Enabled && a.SupportsResource("subtitles", type, videoId))
                .ToList();

            var tasks = subAddons.Select(async addon =>
            {
                var list = new List<SubtitleTrack>();
                try
                {
                    string path = $"/subtitles/{Uri.EscapeDataString(type)}/{Uri.EscapeDataString(videoId)}.json";
                    string url = BuildAddonUrl(addon.BaseUrl, path);
                    string json;
                    // Per-addon timeout so one hung subtitle addon can't hold
                    // up every other addon's subtitles for the full 45s.
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(12));
                    using (var response = await _http.GetAsync(url, cts.Token))
                    {
                        response.EnsureSuccessStatusCode();
                        json = await response.Content.ReadAsStringAsync();
                    }
                    }
                    list = await Task.Run(() =>
                    {
                        var parsed = new List<SubtitleTrack>();
                        var root = JObject.Parse(json);
                        var arr = root["subtitles"] as JArray ?? new JArray();
                        foreach (var token in arr)
                        {
                            if (!(token is JObject sub)) continue;
                            string subUrl = sub.Value<string>("url");
                            if (string.IsNullOrWhiteSpace(subUrl)) continue;
                            parsed.Add(new SubtitleTrack
                            {
                                Id = sub.Value<string>("id"),
                                Url = subUrl,
                                Lang = sub.Value<string>("lang") ?? sub.Value<string>("language") ?? "und",
                                AddonName = addon.Name
                            });
                        }
                        return parsed;
                    }).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore failing subtitle addon
                }
                return list;
            });

            var all = await Task.WhenAll(tasks);
            return all.SelectMany(x => x).ToList();
        }

        private static string BuildAddonUrl(string baseUrl, string pathSuffix)
        {
            int qIdx = baseUrl.IndexOf('?');
            string basePath = qIdx >= 0 ? baseUrl.Substring(0, qIdx).TrimEnd('/') : baseUrl.TrimEnd('/');
            string query = qIdx >= 0 ? baseUrl.Substring(qIdx) : string.Empty;
            return basePath + pathSuffix + query;
        }

        private static Addon ParseManifest(JObject obj, string baseUrl)
        {
            var addon = new Addon
            {
                Id = obj.Value<string>("id") ?? baseUrl,
                Name = obj.Value<string>("name") ?? "Addon",
                Version = obj.Value<string>("version") ?? "1.0.0",
                Description = obj.Value<string>("description"),
                Logo = ImageUrlHelper.SanitizeHttpUrl(ReadScalarAsString(obj["logo"])),
                Background = ImageUrlHelper.SanitizeHttpUrl(ReadScalarAsString(obj["background"])),
                BaseUrl = baseUrl,
                Types = ParseStringList(obj["types"]),
                IdPrefixes = ParseStringList(obj["idPrefixes"])
            };

            if (obj["behaviorHints"] is JObject hints)
            {
                addon.BehaviorHints = new AddonBehaviorHints
                {
                    Configurable = hints.Value<bool?>("configurable"),
                    ConfigurationRequired = hints.Value<bool?>("configurationRequired")
                };
            }

            if (obj["resources"] is JArray resArr)
            {
                foreach (var item in resArr)
                {
                    if (item.Type == JTokenType.String)
                    {
                        addon.Resources.Add(new AddonResource { Name = item.Value<string>() });
                    }
                    else if (item is JObject rObj)
                    {
                        addon.Resources.Add(new AddonResource
                        {
                            Name = rObj.Value<string>("name") ?? string.Empty,
                            Types = ParseStringList(rObj["types"]),
                            IdPrefixes = ParseStringList(rObj["idPrefixes"])
                        });
                    }
                }
            }

            if (obj["catalogs"] is JArray catArr)
            {
                foreach (var item in catArr)
                {
                    if (!(item is JObject cObj)) continue;
                    var cat = new AddonCatalogDescriptor
                    {
                        Type = cObj.Value<string>("type") ?? "movie",
                        Id = cObj.Value<string>("id") ?? string.Empty,
                        Name = cObj.Value<string>("name") ?? string.Empty,
                        PageSize = cObj.Value<int?>("pageSize"),
                        ShowInHome = cObj.Value<bool?>("showInHome") ?? true,
                        HasExplicitShowInHome = cObj["showInHome"] != null && cObj["showInHome"].Type == JTokenType.Boolean
                    };
                    if (cObj["extraRequired"] is JArray reqArr)
                    {
                        foreach (var r in reqArr)
                        {
                            string reqName = r.Value<string>();
                            if (!string.IsNullOrWhiteSpace(reqName) && !cat.ExtraRequired.Any(n => string.Equals(n, reqName, StringComparison.OrdinalIgnoreCase)))
                                cat.ExtraRequired.Add(reqName);
                        }
                    }

                    if (cObj["extra"] is JArray exArr)
                    {
                        foreach (var ex in exArr)
                        {
                            if (ex is JObject exObj)
                            {
                                cat.Extra.Add(new AddonCatalogExtra
                                {
                                    Name = exObj.Value<string>("name") ?? string.Empty,
                                    IsRequired = exObj.Value<bool?>("isRequired") ?? false,
                                    Options = ParseStringList(exObj["options"]),
                                    DefaultValue = exObj.Value<string>("default")
                                });
                            }
                            else if (ex.Type == JTokenType.String)
                            {
                                cat.Extra.Add(new AddonCatalogExtra { Name = ex.Value<string>() });
                            }
                        }
                    }

                    if (cObj["extraSupported"] is JArray supArr)
                    {
                        foreach (var s in supArr)
                        {
                            var name = s.Value<string>();
                            if (!string.IsNullOrWhiteSpace(name) && !cat.Extra.Any(e => e.Name == name))
                            {
                                cat.Extra.Add(new AddonCatalogExtra { Name = name });
                            }
                        }
                    }

                    addon.Catalogs.Add(cat);
                }
            }

            return addon;
        }

        private static Meta ParseMeta(JObject m, string fallbackType, string addonBaseUrl)
        {
            var meta = new Meta
            {
                Id = m.Value<string>("id") ?? string.Empty,
                Type = m.Value<string>("type") ?? fallbackType,
                Name = m.Value<string>("name") ?? string.Empty,
                Poster = ImageUrlHelper.SanitizeHttpUrl(ReadScalarAsString(m["poster"])),
                Background = ImageUrlHelper.SanitizeHttpUrl(ReadScalarAsString(m["background"]) ?? ReadScalarAsString(m["landscapePoster"])),
                Logo = ImageUrlHelper.SanitizeHttpUrl(ReadScalarAsString(m["logo"])),
                Description = m.Value<string>("description"),
                ReleaseInfo = m.Value<string>("releaseInfo"),
                Status = m.Value<string>("status"),
                ImdbRating = ReadScalarAsString(m["imdbRating"]),
                ImdbId = m.Value<string>("imdb_id"),
                Genres = ParseStringList(m["genres"]),
                Runtime = ReadScalarAsString(m["runtime"]),
                Directors = ParseStringList(m["director"]),
                Writers = ParseStringList(m["writer"] ?? m["writers"]),
                Country = m.Value<string>("country"),
                Language = m.Value<string>("language"),
                AddonBaseUrl = addonBaseUrl
            };

            if (m["app_extras"]?["cast"] is JArray appCast && appCast.Count > 0)
            {
                foreach (var c in appCast.OfType<JObject>())
                {
                    meta.Cast.Add(new MetaCastMember
                    {
                        Name = c.Value<string>("name") ?? string.Empty,
                        Character = c.Value<string>("character"),
                        Photo = c.Value<string>("photo")
                    });
                }
            }
            else
            {
                foreach (var name in ParseStringList(m["cast"]))
                {
                    meta.Cast.Add(new MetaCastMember { Name = name });
                }
            }

            if (m["videos"] is JArray vids)
            {
                foreach (var v in vids.OfType<JObject>())
                {
                    string released = ReadScalarAsString(v["released"]);
                    if (string.IsNullOrWhiteSpace(released)) released = ReadScalarAsString(v["air_date"]);
                    if (string.IsNullOrWhiteSpace(released)) released = ReadScalarAsString(v["airDate"]);
                    if (string.IsNullOrWhiteSpace(released)) released = ReadScalarAsString(v["first_aired"]);
                    if (string.IsNullOrWhiteSpace(released)) released = ReadScalarAsString(v["firstAired"]);
                    if (string.IsNullOrWhiteSpace(released)) released = ReadScalarAsString(v["release_date"]);
                    if (string.IsNullOrWhiteSpace(released)) released = ReadScalarAsString(v["releaseDate"]);
                    meta.Videos.Add(new VideoEpisode
                    {
                        Id = v.Value<string>("id") ?? string.Empty,
                        Title = v.Value<string>("name") ?? v.Value<string>("title") ?? string.Empty,
                        Released = released,
                        Thumbnail = ImageUrlHelper.SanitizeHttpUrl(ReadScalarAsString(v["thumbnail"])),
                        Season = v.Value<int?>("season"),
                        Episode = v.Value<int?>("episode") ?? v.Value<int?>("number"),
                        Overview = v.Value<string>("overview") ?? v.Value<string>("description"),
                        Runtime = ReadScalarAsString(v["runtime"]),
                        Available = v.Value<bool?>("available")
                    });
                }
            }

            return meta;
        }

        private static StreamItem ParseStream(JObject s, Addon addon)
        {
            var stream = new StreamItem
            {
                Name = s.Value<string>("name"),
                Title = s.Value<string>("title"),
                Description = s.Value<string>("description"),
                Url = s.Value<string>("url"),
                YtId = s.Value<string>("ytId"),
                InfoHash = s.Value<string>("infoHash"),
                FileIdx = s.Value<int?>("fileIdx"),
                ExternalUrl = s.Value<string>("externalUrl"),
                Sources = ParseStringList(s["sources"]),
                AddonName = addon.Name,
                AddonLogo = addon.Logo
            };

            if (s["behaviorHints"] is JObject bh)
            {
                stream.BehaviorHints = new StreamBehaviorHints
                {
                    NotWebReady = bh.Value<bool?>("notWebReady"),
                    BingeGroup = bh.Value<string>("bingeGroup"),
                    Filename = bh.Value<string>("filename"),
                    VideoSize = bh.Value<long?>("videoSize"),
                    VideoHash = bh.Value<string>("videoHash")
                };

                if (bh["proxyHeaders"]?["request"] is JObject reqHeaders)
                {
                    stream.BehaviorHints.ProxyHeaders = new ProxyHeaders();
                    foreach (var prop in reqHeaders.Properties())
                    {
                        stream.BehaviorHints.ProxyHeaders.Request[prop.Name] = prop.Value?.ToString();
                    }
                }
            }

            if (s["clientResolve"] is JObject cr)
            {
                stream.ClientResolve = new StreamClientResolve
                {
                    Type = cr.Value<string>("type"),
                    InfoHash = cr.Value<string>("infoHash"),
                    FileIdx = cr.Value<int?>("fileIdx"),
                    MagnetUri = cr.Value<string>("magnetUri"),
                    Service = cr.Value<string>("service"),
                    IsCached = cr.Value<bool?>("isCached")
                };
            }

            if (s["subtitles"] is JArray subs)
            {
                foreach (var sub in subs.OfType<JObject>())
                {
                    string subUrl = sub.Value<string>("url");
                    if (string.IsNullOrWhiteSpace(subUrl)) continue;
                    stream.InlineSubtitles.Add(new SubtitleTrack
                    {
                        Id = sub.Value<string>("id"),
                        Url = subUrl,
                        Lang = sub.Value<string>("lang") ?? "und",
                        AddonName = addon.Name
                    });
                }
            }

            return stream;
        }

        private static List<string> ParseStringList(JToken token)
        {
            var list = new List<string>();
            if (token == null || token.Type == JTokenType.Null) return list;
            if (token.Type == JTokenType.String)
            {
                var str = token.Value<string>();
                if (!string.IsNullOrWhiteSpace(str)) list.Add(str);
                return list;
            }
            if (token is JArray arr)
            {
                foreach (var item in arr)
                {
                    var val = item?.ToString();
                    if (!string.IsNullOrWhiteSpace(val)) list.Add(val);
                }
            }
            return list;
        }

        private static string ReadScalarAsString(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            return token.ToString();
        }
    }
}
