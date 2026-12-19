using System;
using System.Collections.Generic;

namespace NuvioXbox.Models
{
    public enum AppThemeName
    {
        Crimson,
        Ocean,
        Violet,
        Emerald,
        Amber,
        Rose,
        White
    }

    public class WatchProgressItem
    {
        public string ContentId { get; set; } = string.Empty;
        public string VideoId { get; set; } = string.Empty;
        public string ContentType { get; set; } = "movie";
        public string Title { get; set; } = string.Empty;
        public string EpisodeTitle { get; set; }
        public int? Season { get; set; }
        public int? Episode { get; set; }
        public string Poster { get; set; }
        public string Backdrop { get; set; }
        public long PositionMs { get; set; }
        public long DurationMs { get; set; }
        public DateTimeOffset LastWatchedUtc { get; set; } = DateTimeOffset.UtcNow;

        public double ProgressRatio => DurationMs > 0 ? Math.Min(1.0, Math.Max(0.0, (double)PositionMs / DurationMs)) : 0.0;
        public bool IsCompleted => DurationMs > 0 && ProgressRatio >= 0.90;

        public string ResumeSubtitle
        {
            get
            {
                var pos = TimeSpan.FromMilliseconds(PositionMs);
                var dur = TimeSpan.FromMilliseconds(DurationMs);
                var ep = (Season.HasValue && Episode.HasValue) ? $"S{Season:D2}E{Episode:D2} • " : string.Empty;
                return DurationMs > 0
                    ? $"{ep}{(int)pos.TotalMinutes}m / {(int)dur.TotalMinutes}m"
                    : $"{ep}Resume";
            }
        }
    }

    public static class LibraryStatus
    {
        public const string All = "all";
        public const string Watchlist = "watchlist";
        public const string Watching = "watching";
        public const string Paused = "paused";
        public const string Dropped = "dropped";
        public const string Completed = "completed";

        public static string Normalize(string status)
        {
            if (string.IsNullOrWhiteSpace(status)) return Watchlist;
            switch (status.Trim().ToLowerInvariant())
            {
                case Watching: return Watching;
                case Paused: return Paused;
                case Dropped: return Dropped;
                case Completed: return Completed;
                case Watchlist: return Watchlist;
                default: return Watchlist;
            }
        }

        public static string Label(string status)
        {
            switch (Normalize(status))
            {
                case Watching: return "Watching";
                case Paused: return "Paused";
                case Dropped: return "Dropped";
                case Completed: return "Completed";
                default: return "Watchlist";
            }
        }
    }

    public class SavedLibraryItem
    {
        public string Id { get; set; } = string.Empty;
        public string Type { get; set; } = "movie";
        public string Name { get; set; } = string.Empty;
        public string Poster { get; set; }
        public string Background { get; set; }
        public string ReleaseInfo { get; set; }
        public string ImdbRating { get; set; }
        public string AddonBaseUrl { get; set; }
        public string Status { get; set; } = LibraryStatus.Watchlist;
        public DateTimeOffset AddedUtc { get; set; } = DateTimeOffset.UtcNow;

        public string StatusLabel => LibraryStatus.Label(Status);
    }

    public class AppSettings
    {
        public AppThemeName Theme { get; set; } = AppThemeName.Crimson;
        public bool AmoledMode { get; set; } = true;
        public bool HardwareDecoding { get; set; } = true;
        public bool AutoPlayNextEpisode { get; set; } = true;
        public int SeekStepSeconds { get; set; } = 10;
        public string PreferredSubtitleLanguage { get; set; } = "eng";
        public string RealDebridApiKey { get; set; } = string.Empty;
        public string TorboxApiKey { get; set; } = string.Empty;
        public string PremiumizeApiKey { get; set; } = string.Empty;
        public string TraktAccessToken { get; set; } = string.Empty;
        public string TraktRefreshToken { get; set; } = string.Empty;
        public string TraktClientId { get; set; } = string.Empty;
        public string TraktClientSecret { get; set; } = string.Empty;
        public bool TraktScrobblingEnabled { get; set; } = true;
        public int TraktCompletionThresholdPercent { get; set; } = 85;
        public bool AskProfileAtLaunch { get; set; } = true;
        public int VideoBrightnessPercent { get; set; } = 100;
        public bool AutoPlayBestStream { get; set; } = false;
        public string PlayerEnginePreference { get; set; } = "Auto";
        public bool AutoSwitchHdmiHdr { get; set; } = true;
        public bool BlurUnwatchedEpisodes { get; set; } = false;
        public bool EnableP2PTorrentStreaming { get; set; } = true;
    }
}
