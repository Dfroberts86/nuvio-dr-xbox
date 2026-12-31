using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Nuvio.Core.Helpers;

namespace Nuvio.Core.Models
{
    public class MetaPreview : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public string Id { get; set; } = string.Empty;
        public string Type { get; set; } = "movie";
        public string Name { get; set; } = string.Empty;
        public string Poster { get; set; }
        public string PosterShape { get; set; } = "poster";
        public string Background { get; set; }
        public string Logo { get; set; }
        public string Description { get; set; }
        public string ReleaseInfo { get; set; }
        public string ImdbRating { get; set; }
        public List<string> Genres { get; set; } = new List<string>();
        public string Runtime { get; set; }
        public string AddonBaseUrl { get; set; }

        public string DisplayBackdrop => !string.IsNullOrWhiteSpace(Background) ? Background : Poster;
        public string DisplayGenres => Genres != null && Genres.Count > 0 ? string.Join(" • ", Genres.Take(3)) : string.Empty;
        public bool HasRating => !string.IsNullOrWhiteSpace(ImdbRating);
        public bool IsInLibrary => Services.SettingsService.Instance.IsInLibrary(Id, Type);

        /// <summary>Re-raise IsInLibrary after a library/profile change (OneWay bindings).</summary>
        public void RefreshLibraryBadge()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsInLibrary)));
        }
    }

    public class CatalogRow
    {
        public string AddonId { get; set; } = string.Empty;
        public string AddonName { get; set; } = string.Empty;
        public string AddonBaseUrl { get; set; } = string.Empty;
        public string CatalogId { get; set; } = string.Empty;
        public string CatalogName { get; set; } = string.Empty;
        public string Type { get; set; } = "movie";
        public List<MetaPreview> Items { get; set; } = new List<MetaPreview>();
        public string Title => string.IsNullOrWhiteSpace(CatalogName) ? AddonName : $"{CatalogName} • {TypeLabel}";
        private string TypeLabel => string.Equals(Type, "series", StringComparison.OrdinalIgnoreCase) ? "Series"
            : string.Equals(Type, "movie", StringComparison.OrdinalIgnoreCase) ? "Movies"
            : Type;
    }

    public class Meta
    {
        public string Id { get; set; } = string.Empty;
        public string Type { get; set; } = "movie";
        public string Name { get; set; } = string.Empty;
        public string Poster { get; set; }
        public string Background { get; set; }
        public string Logo { get; set; }
        public string Description { get; set; }
        public string ReleaseInfo { get; set; }
        public string Status { get; set; }
        public string ImdbRating { get; set; }
        public string ImdbId { get; set; }
        public List<string> Genres { get; set; } = new List<string>();
        public string Runtime { get; set; }
        public List<string> Directors { get; set; } = new List<string>();
        public List<string> Writers { get; set; } = new List<string>();
        public List<MetaCastMember> Cast { get; set; } = new List<MetaCastMember>();
        public List<VideoEpisode> Videos { get; set; } = new List<VideoEpisode>();
        public string Country { get; set; }
        public string Language { get; set; }
        public string AddonBaseUrl { get; set; }

        public string DisplayBackdrop => !string.IsNullOrWhiteSpace(Background) ? Background : Poster;
        public bool IsSeries => string.Equals(Type, "series", StringComparison.OrdinalIgnoreCase)
            || (Videos != null && Videos.Count > 0);
    }

    public class MetaCastMember
    {
        public string Name { get; set; } = string.Empty;
        public string Character { get; set; }
        public string Photo { get; set; }
    }

    public class VideoEpisode
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Released { get; set; }
        public string Thumbnail { get; set; }
        public int? Season { get; set; }
        public int? Episode { get; set; }
        public string Overview { get; set; }
        public string Runtime { get; set; }
        public bool? Available { get; set; }
        public double ProgressRatio { get; set; }
        public bool IsWatched { get; set; }
        public bool HideThumbnailAsSpoiler { get; set; }

        public string CodeLabel => (Season.HasValue && Episode.HasValue)
            ? $"S{Season.Value:D2}E{Episode.Value:D2}"
            : "EP";

        public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? CodeLabel : $"{Episode ?? 0}. {Title}";
        public string AirDateLabel => EpisodeAirDates.FormatCardLabel(Released, Available != false);
        public string AirDateCompactLabel => EpisodeAirDates.FormatCompactLabel(Released, Available != false);
        public bool HasAired => EpisodeAirDates.IsAired(Released);
        public bool IsUpcoming => !HasAired;
        public bool IsUnavailable => Available == false;
    }
}
