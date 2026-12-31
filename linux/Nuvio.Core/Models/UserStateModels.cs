using System;
using System.Collections.Generic;

namespace Nuvio.Core.Models
{
    public enum AppThemeName
    {
        Crimson,
        Ocean,
        Violet,
        Emerald,
        Amber,
        Rose,
        White,
        // Appended after White so existing serialized theme values stay stable.
        Gold,
        Jade,
        ArcticBlue,
        Graphite,
        RoseGold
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

        public string TimeLeftLabel
        {
            get
            {
                if (DurationMs <= 0) return "Resume";
                long remainingMs = Math.Max(0, DurationMs - PositionMs);
                int mins = (int)Math.Ceiling(remainingMs / 60000.0);
                if (mins <= 0) return "Finished";
                if (mins >= 60) return $"{mins / 60}h {mins % 60}m left";
                return $"{Math.Max(1, mins)}m left";
            }
        }

        public string DisplayImage => !string.IsNullOrWhiteSpace(Backdrop) ? Backdrop : Poster;

        public string EpisodeLine
        {
            get
            {
                if (!Season.HasValue || !Episode.HasValue) return string.Empty;
                string code = $"S{Season.Value:D2}E{Episode.Value:D2}";
                return string.IsNullOrWhiteSpace(EpisodeTitle) ? code : $"{code}  •  {EpisodeTitle}";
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
        public int NetworkBufferSeconds { get; set; } = 5;
        public bool AutoSkipIntro { get; set; } = false;
        public bool AutoSkipOutro { get; set; } = false;
        public string PreferredSubtitleLanguage { get; set; } = "system";
        public string RealDebridApiKey { get; set; } = string.Empty;
        public string TorboxApiKey { get; set; } = string.Empty;
        public string PremiumizeApiKey { get; set; } = string.Empty;
        public string TraktAccessToken { get; set; } = string.Empty;
        public string TraktRefreshToken { get; set; } = string.Empty;
        public string TraktClientId { get; set; } = string.Empty;
        public string TraktClientSecret { get; set; } = string.Empty;
        public string TmdbApiKey { get; set; } = string.Empty;
        public bool TraktScrobblingEnabled { get; set; } = true;
        public int TraktCompletionThresholdPercent { get; set; } = 85;
        public bool AskProfileAtLaunch { get; set; } = true;
        public bool AutoPlayBestStream { get; set; } = false;
        public string PlayerEnginePreference { get; set; } = "Auto";
        public bool AutoSwitchHdmiHdr { get; set; } = true;
        public bool BlurUnwatchedEpisodes { get; set; } = false;
        public bool EnableP2PTorrentStreaming { get; set; } = true;
        public bool AutoFallbackNextStream { get; set; } = true;
        // Legacy global stream limit retained for settings compatibility.
        public int StreamResultLimit { get; set; } = 20;
        // Maximum best-matching streams shown from each stream addon (0 = all).
        public int StreamsPerAddonLimit { get; set; } = 5;
        // Maximum number of Home catalog rows fetched/rendered (0 = all).
        public int HomeCatalogLimit { get; set; } = 30;
        public int AudioDelayMs { get; set; } = 0;
        public int SubtitleDelayMs { get; set; } = 0;
        public Dictionary<string, int> SubtitleDelayMsByLanguage { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public string SubtitleFontFamily { get; set; } = "Segoe UI";
        public int SubtitleFontSize { get; set; } = 22;
        public string SubtitleTextColor { get; set; } = "#FFFFFFFF";
        public string SubtitleBackgroundColor { get; set; } = "#B3000000";
        public string SubtitleOutlineColor { get; set; } = "#FF000000";
        public int SubtitleOutlineThickness { get; set; } = 1;
        public string SubtitleShadowStrength { get; set; } = "Soft";
        public DateTimeOffset LastUpdateCheckUtc { get; set; } = DateTimeOffset.MinValue;
        public string DismissedUpdateVersion { get; set; } = string.Empty;
        // Linux desktop / mpv preferences.
        public bool LinuxStartMpvFullscreen { get; set; } = false;
        public double LinuxWindowWidth { get; set; } = 1366;
        public double LinuxWindowHeight { get; set; } = 820;
        public string LinuxWindowState { get; set; } = "Maximized";
    }
}
