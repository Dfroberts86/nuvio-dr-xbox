using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Nuvio.Core.Helpers;
using Nuvio.Core.Models;

namespace Nuvio.Core.Services
{
    /// <summary>
    /// Resolves Nuvio collection folder sources that are backed by TMDB or Trakt
    /// rather than a Stremio addon catalog.
    /// </summary>
    public static class CollectionProviderResolver
    {
        private static readonly HttpClient Http = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(20));

        private sealed class RankedPreview
        {
            public MetaPreview Item;
            public int Votes;
        }

        private sealed class TraktResponse
        {
            public bool Ok;
            public int Status;
            public string Body;
        }

        public static string NormalizeMediaType(string raw)
        {
            string value = (raw ?? string.Empty).Trim().ToLowerInvariant();
            if (value == "tv" || value == "series" || value == "show" || value == "shows")
                return "TV";
            return "MOVIE";
        }

        private static string Language()
        {
            try
            {
                string name = CultureInfo.CurrentUICulture?.Name;
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            catch { }
            return "en-US";
        }

        // ---------- TMDB ----------

        public static async Task<List<MetaPreview>> ResolveTmdbAsync(NuvioCollectionSource source)
        {
            if (source == null) return null;
            string apiKey = SettingsService.Instance.Settings.TmdbApiKey?.Trim();
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                Log("[collections] tmdb source skipped: no TMDB API key saved in Settings");
                return null;
            }

            string type = (source.TmdbSourceType ?? string.Empty).Trim().ToUpperInvariant();
            string media = NormalizeMediaType(source.MediaType) == "TV" ? "tv" : "movie";
            if (type == "NETWORK") media = "tv";
            string language = Language();
            var entries = new List<RankedPreview>();

            if (type == "LIST")
            {
                if (!source.TmdbId.HasValue) return null;
                var query = new Dictionary<string, string>
                {
                    ["language"] = language,
                    ["page"] = "1"
                };
                var root = await TmdbGetAsync("/list/" + source.TmdbId.Value, query, apiKey).ConfigureAwait(false);
                if (root?["items"] is JArray items)
                {
                    foreach (JObject item in items.OfType<JObject>())
                    {
                        AddEntry(entries, MapTmdbItem(item, source.MediaType, null));
                    }
                }
            }
            else if (type == "COLLECTION")
            {
                if (!source.TmdbId.HasValue) return null;
                var query = new Dictionary<string, string> { ["language"] = language };
                var root = await TmdbGetAsync("/collection/" + source.TmdbId.Value, query, apiKey).ConfigureAwait(false);
                if (root?["parts"] is JArray parts)
                {
                    foreach (JObject item in parts.OfType<JObject>())
                    {
                        AddEntry(entries, MapTmdbItem(item, "movie", "movie"));
                    }
                }
            }
            else if (type == "PERSON" || type == "DIRECTOR")
            {
                if (!source.TmdbId.HasValue) return null;
                var query = new Dictionary<string, string> { ["language"] = language };
                var root = await TmdbGetAsync("/person/" + source.TmdbId.Value + "/combined_credits", query, apiKey).ConfigureAwait(false);
                var list = type == "DIRECTOR" ? root?["crew"] as JArray : root?["cast"] as JArray;
                string wantedMedia = NormalizeMediaType(source.MediaType);
                if (list != null)
                {
                    foreach (JObject item in list.OfType<JObject>())
                    {
                        if (type == "DIRECTOR")
                        {
                            string job = item.Value<string>("job") ?? string.Empty;
                            if (!string.Equals(job, "Director", StringComparison.OrdinalIgnoreCase)) continue;
                        }
                        string itemMedia = item.Value<string>("media_type");
                        if (NormalizeMediaType(itemMedia) != wantedMedia) continue;
                        AddEntry(entries, MapTmdbItem(item, source.MediaType, itemMedia));
                    }
                }
            }
            else if (type == "COMPANY" || type == "NETWORK" || type == "DISCOVER")
            {
                var query = BuildTmdbDiscoverQuery(source, type, media, language);
                var root = await TmdbGetAsync("/discover/" + media, query, apiKey).ConfigureAwait(false);
                if (root?["results"] is JArray results)
                {
                    foreach (JObject item in results.OfType<JObject>())
                    {
                        AddEntry(entries, MapTmdbItem(item, media == "tv" ? "TV" : "MOVIE", media));
                    }
                }
            }
            else
            {
                Log("[collections] unknown TMDB source type: " + type);
                return null;
            }

            var deduped = new List<RankedPreview>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (entry?.Item == null) continue;
                string key = entry.Item.Type + "|" + entry.Item.Id;
                if (seen.Add(key)) deduped.Add(entry);
            }

            if (type == "LIST" || type == "COLLECTION" || type == "PERSON" || type == "DIRECTOR")
                deduped = SortRanked(deduped, source.SortBy, type == "LIST" || type == "COLLECTION");

            return deduped.Select(e => e.Item).ToList();
        }

        private static void AddEntry(List<RankedPreview> entries, RankedPreview entry)
        {
            if (entry?.Item != null) entries.Add(entry);
        }

        private static Dictionary<string, string> BuildTmdbDiscoverQuery(
            NuvioCollectionSource source,
            string sourceType,
            string media,
            string language)
        {
            var filters = source.Filters ?? new NuvioTmdbFilters();
            bool tv = media == "tv";
            var q = new Dictionary<string, string>
            {
                ["language"] = language,
                ["page"] = "1",
                ["sort_by"] = NormalizeTmdbSortBy(source.SortBy, tv, isDiscover: true)
            };

            if (sourceType == "COMPANY" && source.TmdbId.HasValue)
                q["with_companies"] = source.TmdbId.Value.ToString(CultureInfo.InvariantCulture);
            else if (!string.IsNullOrWhiteSpace(filters.WithCompanies))
                q["with_companies"] = filters.WithCompanies.Trim();

            if (tv)
            {
                if (sourceType == "NETWORK" && source.TmdbId.HasValue)
                    q["with_networks"] = source.TmdbId.Value.ToString(CultureInfo.InvariantCulture);
                else if (!string.IsNullOrWhiteSpace(filters.WithNetworks))
                    q["with_networks"] = filters.WithNetworks.Trim();
            }

            SetIf(q, tv ? "first_air_date.gte" : "primary_release_date.gte", filters.ReleaseDateGte);
            string lte = filters.ReleaseDateLte;
            if (tv && sourceType == "NETWORK" && string.IsNullOrWhiteSpace(lte))
                lte = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            SetIf(q, tv ? "first_air_date.lte" : "primary_release_date.lte", lte);
            if (tv && sourceType == "NETWORK") q["with_status"] = "0|3|4";
            if (filters.Year.HasValue)
                q[tv ? "first_air_date_year" : "year"] = filters.Year.Value.ToString(CultureInfo.InvariantCulture);
            if (filters.VoteCountGte.HasValue)
                q["vote_count.gte"] = filters.VoteCountGte.Value.ToString(CultureInfo.InvariantCulture);
            if (filters.VoteAverageGte.HasValue)
                q["vote_average.gte"] = filters.VoteAverageGte.Value.ToString(CultureInfo.InvariantCulture);
            if (filters.VoteAverageLte.HasValue)
                q["vote_average.lte"] = filters.VoteAverageLte.Value.ToString(CultureInfo.InvariantCulture);
            SetIf(q, "with_genres", filters.WithGenres);
            SetIf(q, "without_genres", filters.WithoutGenres);
            SetIf(q, "with_original_language", filters.WithOriginalLanguage);
            SetIf(q, "with_origin_country", filters.WithOriginCountry);
            SetIf(q, "with_keywords", filters.WithKeywords);
            SetIf(q, "without_keywords", filters.WithoutKeywords);
            if (string.IsNullOrWhiteSpace(filters.WithCompanies) || sourceType != "COMPANY")
                SetIf(q, "without_companies", filters.WithoutCompanies);

            bool hasWithProviders = !string.IsNullOrWhiteSpace(filters.WithWatchProviders);
            bool hasWithoutProviders = !string.IsNullOrWhiteSpace(filters.WithoutWatchProviders);
            if (hasWithProviders || hasWithoutProviders)
            {
                q["watch_region"] = string.IsNullOrWhiteSpace(filters.WatchRegion)
                    ? "US"
                    : filters.WatchRegion.Trim();
                if (hasWithProviders)
                {
                    q["with_watch_providers"] = filters.WithWatchProviders.Trim();
                    q["with_watch_monetization_types"] = "flatrate|free|ads|rent|buy";
                }
                if (hasWithoutProviders)
                    q["without_watch_providers"] = filters.WithoutWatchProviders.Trim();
            }
            return q;
        }

        private static string NormalizeTmdbSortBy(string sortBy, bool isTv, bool isDiscover)
        {
            string value = (sortBy ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(value)) return "popularity.desc";
            if (value == "original")
                return isDiscover ? "popularity.desc" : "original";
            if (!isTv && value == "first_air_date.desc") return "primary_release_date.desc";
            if (isTv && value == "primary_release_date.desc") return "first_air_date.desc";
            return value;
        }

        private static List<RankedPreview> SortRanked(List<RankedPreview> entries, string sortBy, bool normalizePopularityToOriginal)
        {
            string sort = (sortBy ?? string.Empty).Trim().ToLowerInvariant();
            if (normalizePopularityToOriginal && (string.IsNullOrWhiteSpace(sort) || sort == "popularity.desc"))
                sort = "original";
            if (sort == "vote_average.desc")
            {
                return entries
                    .OrderByDescending(e => ParseRating(e.Item.ImdbRating))
                    .ThenByDescending(e => e.Item.ReleaseInfo ?? string.Empty)
                    .ToList();
            }
            if (sort == "vote_count.desc")
            {
                return entries
                    .OrderByDescending(e => e.Votes)
                    .ThenByDescending(e => ParseRating(e.Item.ImdbRating))
                    .ToList();
            }
            if (sort == "release_date.desc" || sort == "first_air_date.desc" || sort == "primary_release_date.desc")
            {
                return entries.OrderByDescending(e => e.Item.ReleaseInfo ?? string.Empty).ToList();
            }
            return entries;
        }

        private static double ParseRating(string text)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value
                : -1.0;
        }

        private static RankedPreview MapTmdbItem(JObject item, string fallbackMedia, string forcedMedia)
        {
            if (item == null) return null;
            int id = item.Value<int?>("id") ?? 0;
            if (id <= 0) return null;

            string rawMedia = forcedMedia
                ?? item.Value<string>("media_type")
                ?? item.Value<string>("mediaType")
                ?? fallbackMedia;
            bool tv = NormalizeMediaType(rawMedia) == "TV";
            string name = item.Value<string>("title")
                ?? item.Value<string>("name")
                ?? item.Value<string>("original_title")
                ?? item.Value<string>("original_name");
            if (string.IsNullOrWhiteSpace(name)) return null;

            string date = tv
                ? (item.Value<string>("first_air_date") ?? item.Value<string>("release_date"))
                : (item.Value<string>("release_date") ?? item.Value<string>("first_air_date"));
            string poster = TmdbImage(item.Value<string>("poster_path"), "w500")
                ?? TmdbImage(item.Value<string>("backdrop_path"), "w780");
            string backdrop = TmdbImage(item.Value<string>("backdrop_path"), "w1280");
            string rating = FormatRating(item.Value<double?>("vote_average"));

            return new RankedPreview
            {
                Item = new MetaPreview
                {
                    Id = "tmdb:" + id.ToString(CultureInfo.InvariantCulture),
                    Type = tv ? "series" : "movie",
                    Name = name.Trim(),
                    Poster = ImageUrlHelper.SanitizeHttpUrl(poster),
                    Background = ImageUrlHelper.SanitizeHttpUrl(backdrop),
                    Description = item.Value<string>("overview"),
                    ReleaseInfo = !string.IsNullOrWhiteSpace(date) && date.Length >= 4 ? date.Substring(0, 4) : null,
                    ImdbRating = rating
                },
                Votes = item.Value<int?>("vote_count") ?? 0
            };
        }

        private static string TmdbImage(string path, string size)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string trimmed = path.Trim();
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return trimmed;
            return "https://image.tmdb.org/t/p/" + size + "/" + trimmed.TrimStart('/');
        }

        private static string FormatRating(double? rating)
        {
            if (!rating.HasValue || rating.Value <= 0) return null;
            return rating.Value.ToString("0.0", CultureInfo.InvariantCulture);
        }

        private static void SetIf(Dictionary<string, string> q, string key, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) q[key] = value.Trim();
        }

        private static async Task<JObject> TmdbGetAsync(string path, Dictionary<string, string> query, string apiKey)
        {
            var parts = new List<string>();
            if (query != null)
            {
                foreach (var kv in query)
                {
                    if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                    parts.Add(Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value));
                }
            }
            bool bearer = apiKey.StartsWith("eyJ", StringComparison.OrdinalIgnoreCase);
            if (!bearer) parts.Add("api_key=" + Uri.EscapeDataString(apiKey));

            string url = "https://api.themoviedb.org/3" + path + (parts.Count > 0 ? "?" + string.Join("&", parts) : string.Empty);
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                if (bearer) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                using (var resp = await Http.SendAsync(req))
                {
                    string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        Log($"[collections] tmdb {path} HTTP {(int)resp.StatusCode}");
                        return null;
                    }
                    return string.IsNullOrWhiteSpace(text) ? null : JObject.Parse(text);
                }
            }
        }

        // ---------- Trakt ----------

        public static async Task<List<MetaPreview>> ResolveTraktAsync(NuvioCollectionSource source)
        {
            if (source == null || !source.TraktListId.HasValue || source.TraktListId.Value <= 0) return null;
            string clientId = SettingsService.Instance.Settings.TraktClientId?.Trim();
            if (string.IsNullOrWhiteSpace(clientId))
            {
                Log("[collections] trakt source skipped: no Trakt Client ID saved in Settings");
                return null;
            }

            bool tv = NormalizeMediaType(source.MediaType) == "TV";
            string type = tv ? "shows" : "movies";
            string sortBy = NormalizeTraktSortBy(source.SortBy);
            string sortHow = NormalizeTraktSortHow(source.SortHow);
            string query = "extended=full%2Cimages&page=1&limit=1000&sort_by=" + sortBy + "&sort_how=" + sortHow;
            string publicPath = "https://api.trakt.tv/lists/" + source.TraktListId.Value.ToString(CultureInfo.InvariantCulture)
                + "/items/" + type + "?" + query;
            string userPath = "https://api.trakt.tv/users/me/lists/" + source.TraktListId.Value.ToString(CultureInfo.InvariantCulture)
                + "/items/" + type + "?" + query;

            string token = SettingsService.Instance.Settings.TraktAccessToken?.Trim();
            TraktResponse response = await TraktGetAsync(publicPath, clientId, null).ConfigureAwait(false);
            if (!response.Ok && !string.IsNullOrWhiteSpace(token))
            {
                response = await TraktGetAsync(publicPath, clientId, token).ConfigureAwait(false);
                if (!response.Ok && response.Status != 401)
                    response = await TraktGetAsync(userPath, clientId, token).ConfigureAwait(false);
                if (!response.Ok && response.Status == 401 && await TraktService.Instance.RefreshAccessTokenAsync())
                {
                    token = SettingsService.Instance.Settings.TraktAccessToken?.Trim();
                    response = await TraktGetAsync(publicPath, clientId, token).ConfigureAwait(false);
                    if (!response.Ok)
                        response = await TraktGetAsync(userPath, clientId, token).ConfigureAwait(false);
                }
            }
            if (!response.Ok)
            {
                Log($"[collections] trakt list {source.TraktListId} failed HTTP {response.Status}");
                return null;
            }

            JArray rows;
            try { rows = JArray.Parse(response.Body); }
            catch { return null; }
            var items = new List<MetaPreview>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JObject wrapper in rows.OfType<JObject>())
            {
                var media = (tv ? wrapper["show"] : wrapper["movie"]) as JObject;
                if (media == null) continue;
                var preview = MapTraktItem(media, tv);
                if (preview == null) continue;
                if (seen.Add(preview.Type + "|" + preview.Id)) items.Add(preview);
            }
            return items;
        }

        private static MetaPreview MapTraktItem(JObject media, bool tv)
        {
            var ids = media["ids"] as JObject;
            string imdb = ids?.Value<string>("imdb");
            int? tmdb = ids?.Value<int?>("tmdb");
            int? trakt = ids?.Value<int?>("trakt");
            string slug = ids?.Value<string>("slug");
            string id = !string.IsNullOrWhiteSpace(imdb)
                ? imdb.Trim()
                : (tmdb.HasValue
                    ? "tmdb:" + tmdb.Value.ToString(CultureInfo.InvariantCulture)
                    : (trakt.HasValue
                        ? "trakt:" + trakt.Value.ToString(CultureInfo.InvariantCulture)
                        : (!string.IsNullOrWhiteSpace(slug)
                            ? (tv ? "series:" : "movie:") + slug.Trim()
                            : null)));
            if (string.IsNullOrWhiteSpace(id)) return null;

            string title = media.Value<string>("title") ?? media.Value<string>("original_title");
            if (string.IsNullOrWhiteSpace(title)) return null;
            var images = media["images"] as JObject;
            string poster = TraktImage(images?["poster"]);
            string backdrop = TraktImage(images?["fanart"]);
            string logo = TraktImage(images?["logo"]);
            string released = media.Value<string>("released") ?? media.Value<string>("first_aired");
            int? year = media.Value<int?>("year");
            int? runtime = media.Value<int?>("runtime");
            var genres = new List<string>();
            if (media["genres"] is JArray genreArr)
            {
                foreach (var g in genreArr) if (g.Type == JTokenType.String) genres.Add(g.Value<string>());
            }

            return new MetaPreview
            {
                Id = id,
                Type = tv ? "series" : "movie",
                Name = title.Trim(),
                Poster = poster,
                Background = backdrop,
                Logo = logo,
                Description = media.Value<string>("overview"),
                ReleaseInfo = year.HasValue
                    ? year.Value.ToString(CultureInfo.InvariantCulture)
                    : (!string.IsNullOrWhiteSpace(released) && released.Length >= 4 ? released.Substring(0, 4) : null),
                ImdbRating = FormatRating(media.Value<double?>("rating")),
                Genres = genres,
                Runtime = runtime.HasValue && runtime.Value > 0
                    ? runtime.Value.ToString(CultureInfo.InvariantCulture) + " min"
                    : null
            };
        }

        private static string TraktImage(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type == JTokenType.String)
                return ImageUrlHelper.SanitizeHttpUrl(token.Value<string>());
            if (token is JArray arr)
            {
                foreach (var item in arr)
                {
                    string url = item.Type == JTokenType.String
                        ? item.Value<string>()
                        : (item as JObject)?.Value<string>("full") ?? (item as JObject)?.Value<string>("url");
                    string safe = ImageUrlHelper.SanitizeHttpUrl(url);
                    if (safe != null) return safe;
                }
                return null;
            }
            if (token is JObject obj)
            {
                return ImageUrlHelper.SanitizeHttpUrl(obj.Value<string>("full") ?? obj.Value<string>("url"));
            }
            return null;
        }

        private static string NormalizeTraktSortBy(string value)
        {
            string v = (value ?? string.Empty).Trim().ToLowerInvariant();
            switch (v)
            {
                case "rank":
                case "added":
                case "title":
                case "released":
                case "runtime":
                case "popularity":
                case "percentage":
                case "votes":
                    return v;
                default:
                    return "rank";
            }
        }

        private static string NormalizeTraktSortHow(string value)
        {
            string v = (value ?? string.Empty).Trim().ToLowerInvariant();
            return v == "desc" ? "desc" : "asc";
        }

        private static async Task<TraktResponse> TraktGetAsync(string url, string clientId, string accessToken)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("trakt-api-version", "2");
                    req.Headers.TryAddWithoutValidation("trakt-api-key", clientId);
                    req.Headers.TryAddWithoutValidation("Accept", "application/json");
                    if (!string.IsNullOrWhiteSpace(accessToken))
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                    using (var resp = await Http.SendAsync(req))
                    {
                        return new TraktResponse
                        {
                            Ok = resp.IsSuccessStatusCode,
                            Status = (int)resp.StatusCode,
                            Body = await resp.Content.ReadAsStringAsync()
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                Log("[collections] trakt request failed: " + ex.Message);
                return new TraktResponse { Ok = false, Status = 0, Body = string.Empty };
            }
        }

        private static void Log(string message)
        {
            try { P2PDiagnostics.Log(message); } catch { }
        }
    }
}

