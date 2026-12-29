using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace NuvioXbox.Models
{
    /// <summary>
    /// Nuvio "collections" (managed by Nuvio TV or addons such as Ultra MAX)
    /// synced per profile through the Nuvio account. A collection has folders,
    /// each folder resolves titles from addon catalogs, TMDB or Trakt sources.
    /// </summary>
    public sealed class NuvioCollection
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string BackdropImageUrl { get; set; }
        public bool PinToTop { get; set; }
        public bool ShowAllTab { get; set; } = true;
        public string ViewMode { get; set; } = "TABBED_GRID";
        public bool FocusGlowEnabled { get; set; } = true;
        public List<NuvioCollectionFolder> Folders { get; set; } = new List<NuvioCollectionFolder>();
    }

    public sealed class NuvioCollectionFolder
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string CoverImageUrl { get; set; }
        public string FocusGifUrl { get; set; }
        public string CoverEmoji { get; set; }
        public bool HideTitle { get; set; }
        public string TileShape { get; set; } = "SQUARE";
        public List<NuvioCollectionSource> Sources { get; set; } = new List<NuvioCollectionSource>();

        // Runtime context populated when collections are loaded.
        [JsonIgnore] public string CollectionId { get; set; } = string.Empty;
        [JsonIgnore] public string CollectionTitle { get; set; } = string.Empty;

        [JsonIgnore]
        public string DisplayFallback
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(CoverEmoji)) return CoverEmoji;
                string title = (Title ?? string.Empty).Trim();
                return title.Length > 0 ? title.Substring(0, 1).ToUpperInvariant() : "?";
            }
        }

        [JsonIgnore]
        public double CardWidth
        {
            get
            {
                string shape = (TileShape ?? string.Empty).Trim().ToUpperInvariant();
                if (shape == "POSTER") return 176;
                if (shape == "SQUARE") return 190;
                return 264;
            }
        }

        [JsonIgnore]
        public double CardHeight
        {
            get
            {
                string shape = (TileShape ?? string.Empty).Trim().ToUpperInvariant();
                if (shape == "POSTER") return 264;
                if (shape == "SQUARE") return 190;
                return 149;
            }
        }

        [JsonIgnore]
        public bool HasCoverImage => !string.IsNullOrWhiteSpace(CoverImageUrl);
    }

    public sealed class NuvioCollectionSource
    {
        public string Provider { get; set; } = "addon";
        public string AddonId { get; set; } = string.Empty;
        public string Type { get; set; } = "movie";
        public string CatalogId { get; set; } = string.Empty;
        public string Genre { get; set; }

        // TMDB-backed source fields.
        public string Title { get; set; }
        public string TmdbSourceType { get; set; }
        public int? TmdbId { get; set; }
        public string MediaType { get; set; }
        public string SortBy { get; set; }
        public string SortHow { get; set; }
        public NuvioTmdbFilters Filters { get; set; } = new NuvioTmdbFilters();

        // Trakt-backed source fields.
        public long? TraktListId { get; set; }

        [JsonIgnore]
        public bool IsAddonSource =>
            string.IsNullOrWhiteSpace(Provider) ||
            string.Equals(Provider, "addon", StringComparison.OrdinalIgnoreCase);

        [JsonIgnore]
        public bool IsTmdbSource => string.Equals(Provider, "tmdb", StringComparison.OrdinalIgnoreCase);

        [JsonIgnore]
        public bool IsTraktSource => string.Equals(Provider, "trakt", StringComparison.OrdinalIgnoreCase);

        [JsonIgnore]
        public string Key
        {
            get
            {
                if (IsTmdbSource)
                    return $"tmdb|{TmdbSourceType}|{TmdbId}|{MediaType}|{SortBy}|{Filters?.CacheKey}";
                if (IsTraktSource)
                    return $"trakt|{TraktListId}|{MediaType}|{SortBy}|{SortHow}";
                return $"addon|{AddonId}|{CatalogId}|{Type}|{Genre}";
            }
        }
    }

    public sealed class NuvioTmdbFilters
    {
        public string WithGenres { get; set; }
        public string WithoutGenres { get; set; }
        public string ReleaseDateGte { get; set; }
        public string ReleaseDateLte { get; set; }
        public double? VoteAverageGte { get; set; }
        public double? VoteAverageLte { get; set; }
        public int? VoteCountGte { get; set; }
        public string WithOriginalLanguage { get; set; }
        public string WithOriginCountry { get; set; }
        public string WithKeywords { get; set; }
        public string WithoutKeywords { get; set; }
        public string WithCompanies { get; set; }
        public string WithoutCompanies { get; set; }
        public string WithNetworks { get; set; }
        public int? Year { get; set; }
        public string WatchRegion { get; set; }
        public string WithWatchProviders { get; set; }
        public string WithoutWatchProviders { get; set; }

        [JsonIgnore]
        public string CacheKey =>
            $"{WithGenres}|{WithoutGenres}|{ReleaseDateGte}|{ReleaseDateLte}|{VoteAverageGte}|{VoteAverageLte}|{VoteCountGte}|" +
            $"{WithOriginalLanguage}|{WithOriginCountry}|{WithKeywords}|{WithoutKeywords}|{WithCompanies}|{WithoutCompanies}|" +
            $"{WithNetworks}|{Year}|{WatchRegion}|{WithWatchProviders}|{WithoutWatchProviders}";
    }
}
