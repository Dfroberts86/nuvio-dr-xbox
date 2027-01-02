using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Nuvio.Core.Helpers;
using Nuvio.Core.Models;

namespace Nuvio.Core.Services
{
    /// <summary>
    /// Pulls per-profile Nuvio collections from the account backend and resolves
    /// addon-catalog folders into MetaPreview items (read-only viewer).
    /// </summary>
    public sealed class CollectionService
    {
        public static readonly CollectionService Instance = new CollectionService();

        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _pullGate = new SemaphoreSlim(1, 1);
        private List<NuvioCollection> _collections = new List<NuvioCollection>();
        private int _loadedProfile = -1;
        private bool _pulledThisProfile;
        private int _pulledProfile = -1;
        private DateTime _lastSuccessfulPullUtc = DateTime.MinValue;
        private DateTime _lastPullAttemptUtc = DateTime.MinValue;

        public event EventHandler CollectionsChanged;

        public IReadOnlyList<NuvioCollection> CachedCollections => _collections;

        private CollectionService() { }

        private static string FileNameFor(int profileIndex)
            => $"nuvio_collections_p{Math.Max(1, profileIndex)}.json";

        private static string FilePathFor(string fileName)
            => Path.Combine(AppPaths.ConfigDir, fileName);

        private static int ActiveProfile()
            => Math.Max(1, NuvioAccountService.Instance.ActiveProfileIndex);

        public async Task<List<NuvioCollection>> GetCollectionsAsync(bool forceRemote = false)
        {
            int profile = ActiveProfile();
            await _gate.WaitAsync();
            try
            {
                if (_loadedProfile != profile)
                {
                    _loadedProfile = profile;
                    _pulledThisProfile = false;
                    _lastPullAttemptUtc = DateTime.MinValue;
                    var cached = await ReadCollectionsAsync(FileNameFor(profile));
                    _collections = cached ?? new List<NuvioCollection>();
                }
                var snapshot = _collections.ToList();

                bool shouldPull = NuvioAccountService.Instance.IsSignedIn
                    && (forceRemote || !_pulledThisProfile)
                    && (forceRemote || DateTime.UtcNow - _lastPullAttemptUtc > TimeSpan.FromSeconds(20));
                if (shouldPull)
                {
                    _lastPullAttemptUtc = DateTime.UtcNow;
                    var ignored = RefreshAsync();
                }
                return snapshot;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<bool> RefreshAsync()
        {
            if (!NuvioAccountService.Instance.IsSignedIn) return false;

            await _pullGate.WaitAsync();
            try
            {
                int profile = ActiveProfile();
                if (_pulledThisProfile && _pulledProfile == profile &&
                    (DateTime.UtcNow - _lastSuccessfulPullUtc) < TimeSpan.FromSeconds(60))
                {
                    return true;
                }
                JArray raw = await NuvioAccountService.Instance.PullCollectionsRawAsync(profile);
                if (raw == null) return false;

                List<NuvioCollection> parsed = ParseCollections(raw);
                await _gate.WaitAsync();
                try
                {
                    if (parsed.Count == 0 && _collections.Count > 0 && _loadedProfile == profile)
                        return false;
                    _collections = parsed;
                    _loadedProfile = profile;
                    _pulledThisProfile = true;
                    _pulledProfile = profile;
                    _lastSuccessfulPullUtc = DateTime.UtcNow;
                    await WriteCollectionsAsync(FileNameFor(profile), parsed);
                }
                finally
                {
                    _gate.Release();
                }

                try
                {
                    P2PDiagnostics.Log($"[linux] collections pulled profile={profile} collections={parsed.Count} folders={parsed.Sum(c => c.Folders.Count)}");
                }
                catch { }

                CollectionsChanged?.Invoke(this, EventArgs.Empty);
                return true;
            }
            catch (Exception ex)
            {
                try { P2PDiagnostics.Log($"[linux] collections pull failed {ex.GetType().Name}: {ex.Message}"); } catch { }
                return false;
            }
            finally
            {
                _pullGate.Release();
            }
        }

        public async Task ReloadForActiveProfileAsync()
        {
            await _gate.WaitAsync();
            try
            {
                _loadedProfile = -1;
                _lastPullAttemptUtc = DateTime.MinValue;
            }
            finally
            {
                _gate.Release();
            }
            await RefreshAsync();
        }

        public static List<NuvioCollection> ParseCollections(JArray raw)
        {
            var result = new List<NuvioCollection>();
            if (raw == null) return result;
            var seenCollections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (JObject cObj in raw.OfType<JObject>())
            {
                string id = (cObj.Value<string>("id") ?? string.Empty).Trim();
                string title = (cObj.Value<string>("title") ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(id) || !seenCollections.Add(id)) continue;
                if (string.IsNullOrWhiteSpace(title)) title = "Collection";

                var collection = new NuvioCollection
                {
                    Id = id,
                    Title = title,
                    BackdropImageUrl = ImageUrlHelper.SanitizeHttpUrl(cObj.Value<string>("backdropImageUrl")),
                    PinToTop = cObj.Value<bool?>("pinToTop") ?? false,
                    ShowAllTab = cObj.Value<bool?>("showAllTab") ?? true,
                    ViewMode = cObj.Value<string>("viewMode") ?? "TABBED_GRID",
                    FocusGlowEnabled = cObj.Value<bool?>("focusGlowEnabled") ?? true
                };

                if (cObj["folders"] is JArray folderArr)
                {
                    var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (JObject fObj in folderArr.OfType<JObject>())
                    {
                        string folderId = (fObj.Value<string>("id") ?? string.Empty).Trim();
                        if (string.IsNullOrWhiteSpace(folderId) || !seenFolders.Add(folderId)) continue;
                        string folderTitle = (fObj.Value<string>("title") ?? string.Empty).Trim();
                        if (string.IsNullOrWhiteSpace(folderTitle)) folderTitle = "Folder";

                        var folder = new NuvioCollectionFolder
                        {
                            Id = folderId,
                            Title = folderTitle,
                            CoverImageUrl = ImageUrlHelper.SanitizeHttpUrl(fObj.Value<string>("coverImageUrl")),
                            FocusGifUrl = ImageUrlHelper.SanitizeHttpUrl(fObj.Value<string>("focusGifUrl")),
                            CoverEmoji = fObj.Value<string>("coverEmoji"),
                            HideTitle = fObj.Value<bool?>("hideTitle") ?? false,
                            TileShape = fObj.Value<string>("tileShape") ?? "SQUARE",
                            CollectionId = collection.Id,
                            CollectionTitle = collection.Title
                        };

                        var sourceKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        AddSources(folder, fObj["sources"] as JArray, sourceKeys);
                        AddSources(folder, fObj["catalogSources"] as JArray, sourceKeys);
                        collection.Folders.Add(folder);
                    }
                }

                result.Add(collection);
            }

            return result;
        }

        private static void AddSources(NuvioCollectionFolder folder, JArray sources, HashSet<string> seenKeys)
        {
            if (sources == null) return;
            foreach (JObject sObj in sources.OfType<JObject>())
            {
                string provider = (ReadString(sObj, "provider") ?? "addon").Trim().ToLowerInvariant();
                if (provider == "tmdb")
                {
                    var tmdb = ParseTmdbSource(sObj);
                    if (tmdb != null && seenKeys.Add(tmdb.Key)) folder.Sources.Add(tmdb);
                    continue;
                }
                if (provider == "trakt")
                {
                    var trakt = ParseTraktSource(sObj);
                    if (trakt != null && seenKeys.Add(trakt.Key)) folder.Sources.Add(trakt);
                    continue;
                }
                if (provider != "addon" && provider != "stremio" && !string.IsNullOrEmpty(provider))
                    continue;

                string catalogId = (ReadString(sObj, "catalogId") ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(catalogId)) continue;
                string addonId = (ReadString(sObj, "addonId") ?? string.Empty).Trim();
                string type = (ReadString(sObj, "type") ?? "movie").Trim();
                string genre = ReadString(sObj, "genre");
                var source = new NuvioCollectionSource
                {
                    Provider = "addon",
                    AddonId = addonId,
                    Type = string.IsNullOrWhiteSpace(type) ? "movie" : type,
                    CatalogId = catalogId,
                    Genre = string.IsNullOrWhiteSpace(genre) ? null : genre.Trim()
                };
                if (seenKeys.Add(source.Key)) folder.Sources.Add(source);
            }
        }

        private static NuvioCollectionSource ParseTmdbSource(JObject sObj)
        {
            string sourceType = (ReadString(sObj, "tmdbSourceType") ?? string.Empty).Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(sourceType)) return null;
            string sortBy = ReadString(sObj, "sortBy");
            if ((sourceType == "LIST" || sourceType == "COLLECTION")
                && (string.IsNullOrWhiteSpace(sortBy)
                    || string.Equals(sortBy.Trim(), "popularity.desc", StringComparison.OrdinalIgnoreCase)))
            {
                sortBy = "original";
            }
            var filters = new NuvioTmdbFilters();
            if (sObj["filters"] is JObject fObj)
            {
                filters.WithGenres = ReadString(fObj, "withGenres");
                filters.WithoutGenres = ReadString(fObj, "withoutGenres");
                filters.ReleaseDateGte = ReadString(fObj, "releaseDateGte");
                filters.ReleaseDateLte = ReadString(fObj, "releaseDateLte");
                filters.VoteAverageGte = ReadDouble(fObj, "voteAverageGte");
                filters.VoteAverageLte = ReadDouble(fObj, "voteAverageLte");
                filters.VoteCountGte = ReadInt(fObj, "voteCountGte");
                filters.WithOriginalLanguage = ReadString(fObj, "withOriginalLanguage");
                filters.WithOriginCountry = ReadString(fObj, "withOriginCountry");
                filters.WithKeywords = ReadString(fObj, "withKeywords");
                filters.WithoutKeywords = ReadString(fObj, "withoutKeywords");
                filters.WithCompanies = ReadString(fObj, "withCompanies");
                filters.WithoutCompanies = ReadString(fObj, "withoutCompanies");
                filters.WithNetworks = ReadString(fObj, "withNetworks");
                filters.Year = ReadInt(fObj, "year");
                filters.WatchRegion = ReadString(fObj, "watchRegion");
                filters.WithWatchProviders = ReadString(fObj, "withWatchProviders");
                filters.WithoutWatchProviders = ReadString(fObj, "withoutWatchProviders");
            }
            return new NuvioCollectionSource
            {
                Provider = "tmdb",
                Title = ReadString(sObj, "title"),
                TmdbSourceType = sourceType,
                TmdbId = ReadInt(sObj, "tmdbId"),
                MediaType = CollectionProviderResolver.NormalizeMediaType(ReadString(sObj, "mediaType")),
                SortBy = string.IsNullOrWhiteSpace(sortBy) ? "popularity.desc" : sortBy.Trim(),
                Filters = filters
            };
        }

        private static NuvioCollectionSource ParseTraktSource(JObject sObj)
        {
            long? listId = ReadLong(sObj, "traktListId");
            if (!listId.HasValue || listId.Value <= 0) return null;
            string sortBy = (ReadString(sObj, "sortBy") ?? "rank").Trim().ToLowerInvariant();
            string sortHow = (ReadString(sObj, "sortHow") ?? "asc").Trim().ToLowerInvariant();
            return new NuvioCollectionSource
            {
                Provider = "trakt",
                Title = ReadString(sObj, "title"),
                TraktListId = listId,
                MediaType = CollectionProviderResolver.NormalizeMediaType(ReadString(sObj, "mediaType")),
                SortBy = sortBy,
                SortHow = sortHow
            };
        }

        private static string ReadString(JObject obj, string name)
        {
            var token = obj?[name];
            if (token == null || token.Type == JTokenType.Null) return null;
            return token.Type == JTokenType.String ? token.Value<string>() : token.ToString();
        }

        private static int? ReadInt(JObject obj, string name)
        {
            var token = obj?[name];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type == JTokenType.Integer) return token.Value<int>();
            return int.TryParse(token.ToString(), out int value) ? (int?)value : null;
        }

        private static long? ReadLong(JObject obj, string name)
        {
            var token = obj?[name];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type == JTokenType.Integer) return token.Value<long>();
            return long.TryParse(token.ToString(), out long value) ? (long?)value : null;
        }

        private static double? ReadDouble(JObject obj, string name)
        {
            var token = obj?[name];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type == JTokenType.Float || token.Type == JTokenType.Integer) return token.Value<double>();
            return double.TryParse(token.ToString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double value) ? (double?)value : null;
        }

        public async Task<List<MetaPreview>> GetFolderSourceItemsAsync(NuvioCollectionSource source)
        {
            if (source == null) return new List<MetaPreview>();
            var addons = (await AddonService.Instance.GetInstalledAddonsAsync())
                .Where(a => a.Enabled)
                .ToList();
            return await FetchSourceAsync(addons, source) ?? new List<MetaPreview>();
        }

        public async Task<List<MetaPreview>> GetFolderItemsAsync(NuvioCollectionFolder folder)
        {
            var result = new List<MetaPreview>();
            if (folder == null || folder.Sources == null || folder.Sources.Count == 0)
                return result;

            var addons = (await AddonService.Instance.GetInstalledAddonsAsync())
                .Where(a => a.Enabled)
                .ToList();

            var tasks = new List<Task<List<MetaPreview>>>();
            foreach (var source in folder.Sources)
                tasks.Add(FetchSourceAsync(addons, source));

            var groups = await Task.WhenAll(tasks);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                if (group == null) continue;
                foreach (var item in group)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.Id)) continue;
                    string key = $"{item.Type}|{item.Id}";
                    if (seen.Add(key)) result.Add(item);
                }
            }
            return result;
        }

        private static async Task<List<MetaPreview>> FetchSourceAsync(List<Addon> addons, NuvioCollectionSource source)
        {
            try
            {
                if (source.IsTmdbSource)
                    return await CollectionProviderResolver.ResolveTmdbAsync(source);
                if (source.IsTraktSource)
                    return await CollectionProviderResolver.ResolveTraktAsync(source);
                if (!source.IsAddonSource)
                    return null;

                Addon addon = FindAddonForSource(addons, source);
                if (addon == null) return null;
                AddonCatalogDescriptor catalog = FindCatalogForSource(addon, source);
                if (catalog == null) return null;

                Dictionary<string, string> extra = null;
                if (!string.IsNullOrWhiteSpace(source.Genre))
                {
                    extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["genre"] = source.Genre
                    };
                }
                var row = await AddonService.Instance.GetCatalogAsync(addon, catalog, 0, extra);
                return row?.Items;
            }
            catch (Exception ex)
            {
                try { P2PDiagnostics.Log($"[linux] collection source {source.CatalogId} failed: {ex.Message}"); } catch { }
                return null;
            }
        }

        private static Addon FindAddonForSource(List<Addon> addons, NuvioCollectionSource source)
        {
            var matching = addons.Where(a => FindCatalogForSource(a, source) != null).ToList();
            if (matching.Count == 0) return null;

            if (!string.IsNullOrWhiteSpace(source.AddonId))
            {
                var exact = matching.FirstOrDefault(a =>
                    string.Equals(a.Id, source.AddonId, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;

                var prefixed = matching.FirstOrDefault(a =>
                    (!string.IsNullOrWhiteSpace(a.Id) && a.Id.StartsWith(source.AddonId + ".", StringComparison.OrdinalIgnoreCase))
                    || source.AddonId.StartsWith((a.Id ?? string.Empty) + ".", StringComparison.OrdinalIgnoreCase));
                if (prefixed != null) return prefixed;

                if (source.AddonId.IndexOf("ultramax", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var um = matching.FirstOrDefault(a =>
                        (a.Id ?? string.Empty).IndexOf("ultramax", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (um != null) return um;
                }
            }

            return matching[0];
        }

        private static AddonCatalogDescriptor FindCatalogForSource(Addon addon, NuvioCollectionSource source)
        {
            if (addon?.Catalogs == null || string.IsNullOrWhiteSpace(source.CatalogId)) return null;
            var exact = addon.Catalogs.FirstOrDefault(c =>
                string.Equals(c.Id, source.CatalogId, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(source.Type)
                    || string.Equals(c.Type, source.Type, StringComparison.OrdinalIgnoreCase)));
            if (exact != null) return exact;
            return addon.Catalogs.FirstOrDefault(c =>
                string.Equals(c.Id, source.CatalogId, StringComparison.OrdinalIgnoreCase));
        }

        private static async Task<List<NuvioCollection>> ReadCollectionsAsync(string fileName)
        {
            try
            {
                string path = FilePathFor(fileName);
                if (!File.Exists(path)) return null;
                string text = await File.ReadAllTextAsync(path);
                if (string.IsNullOrWhiteSpace(text)) return null;
                var list = JsonConvert.DeserializeObject<List<NuvioCollection>>(text) ?? new List<NuvioCollection>();
                NormalizeRuntimeContext(list);
                return list;
            }
            catch
            {
                return null;
            }
        }

        private static async Task WriteCollectionsAsync(string fileName, List<NuvioCollection> collections)
        {
            try
            {
                AppPaths.EnsureCreated();
                string json = await Task.Run(() => JsonConvert.SerializeObject(collections ?? new List<NuvioCollection>(), Formatting.None));
                string path = FilePathFor(fileName);
                string temp = path + ".tmp";
                await File.WriteAllTextAsync(temp, json).ConfigureAwait(false);
                SecureFiles.EnsurePrivateFile(temp);
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
            }
        }

        private static void NormalizeRuntimeContext(List<NuvioCollection> collections)
        {
            if (collections == null) return;
            foreach (var collection in collections)
            {
                foreach (var folder in collection.Folders ?? new List<NuvioCollectionFolder>())
                {
                    folder.CollectionId = collection.Id;
                    folder.CollectionTitle = collection.Title;
                    folder.Sources = folder.Sources ?? new List<NuvioCollectionSource>();
                }
            }
        }
    }
}
