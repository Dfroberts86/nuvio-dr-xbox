using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Nuvio.Core.Models
{
    public class StreamItem
    {
        public string Name { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string Url { get; set; }
        public string YtId { get; set; }
        public string InfoHash { get; set; }
        public int? FileIdx { get; set; }
        public string ExternalUrl { get; set; }
        public List<string> Sources { get; set; } = new List<string>();
        public StreamBehaviorHints BehaviorHints { get; set; }
        public StreamClientResolve ClientResolve { get; set; }
        public List<SubtitleTrack> InlineSubtitles { get; set; } = new List<SubtitleTrack>();
        public string AddonName { get; set; } = string.Empty;
        public string AddonLogo { get; set; }

        public string PlayableHttpUrl
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Url) && !IsMagnet(Url) && !IsTorrentScheme(Url))
                    return Url;
                if (!string.IsNullOrWhiteSpace(ExternalUrl) && !IsMagnet(ExternalUrl) && !IsTorrentScheme(ExternalUrl))
                    return ExternalUrl;
                return null;
            }
        }

        public string MagnetUri
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Url) && IsMagnet(Url)) return Url;
                if (!string.IsNullOrWhiteSpace(ExternalUrl) && IsMagnet(ExternalUrl)) return ExternalUrl;
                if (!string.IsNullOrWhiteSpace(ClientResolve?.MagnetUri)) return ClientResolve.MagnetUri;
                var hash = EffectiveInfoHash;
                if (!string.IsNullOrWhiteSpace(hash))
                {
                    return $"magnet:?xt=urn:btih:{hash}";
                }
                return null;
            }
        }

        public string EffectiveInfoHash
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(InfoHash)) return InfoHash;
                if (!string.IsNullOrWhiteSpace(ClientResolve?.InfoHash)) return ClientResolve.InfoHash;
                var magnet = !string.IsNullOrWhiteSpace(Url) && IsMagnet(Url) ? Url
                    : (!string.IsNullOrWhiteSpace(ExternalUrl) && IsMagnet(ExternalUrl) ? ExternalUrl : null);
                if (!string.IsNullOrWhiteSpace(magnet))
                {
                    var match = Regex.Match(magnet, @"urn:btih:([a-zA-Z0-9]+)", RegexOptions.IgnoreCase);
                    if (match.Success) return match.Groups[1].Value;
                }
                return null;
            }
        }

        public int? EffectiveFileIdx => FileIdx ?? ClientResolve?.FileIdx;

        public bool NeedsDebridResolve => string.IsNullOrWhiteSpace(PlayableHttpUrl) && !string.IsNullOrWhiteSpace(EffectiveInfoHash);

        public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name.Replace("\n", " • ")
            : (!string.IsNullOrWhiteSpace(Title) ? Title : "Stream");

        public string DisplayDescription => !string.IsNullOrWhiteSpace(Description) ? Description
            : (!string.IsNullOrWhiteSpace(Title) ? Title : string.Empty);

        private string MetadataSearchText => $"{Name} {Title} {Description} {BehaviorHints?.Filename}";

        public int ResolutionHeight
        {
            get
            {
                var text = MetadataSearchText;
                if (Regex.IsMatch(text, @"\b(2160p|4k|uhd)\b", RegexOptions.IgnoreCase)) return 2160;
                if (Regex.IsMatch(text, @"\b(1440p|2k|qhd)\b", RegexOptions.IgnoreCase)) return 1440;
                if (Regex.IsMatch(text, @"\b(1080p|fhd)\b", RegexOptions.IgnoreCase)) return 1080;
                if (Regex.IsMatch(text, @"\b720p\b|(?<!dts[\s\-])(?<!true)\bhd\b", RegexOptions.IgnoreCase)) return 720;
                if (Regex.IsMatch(text, @"\b(480p|sd)\b", RegexOptions.IgnoreCase)) return 480;
                return 0;
            }
        }

        public bool HasDolbyVision =>
            Regex.IsMatch(MetadataSearchText, @"\b(dolby[\s.\-_]*vision|dovi|dv)\b", RegexOptions.IgnoreCase);

        public bool HasHdr10 =>
            Regex.IsMatch(
                MetadataSearchText,
                @"(?:\bhdr10\+|\bhdr10\b|\bhdr\b|\b10[\s.\-_]?bit\b[^\r\n]*\bbt\.?2020\b|\bbt\.?2020\b[^\r\n]*\b10[\s.\-_]?bit\b)",
                RegexOptions.IgnoreCase);

        public bool IsSdr => !HasDolbyVision && !HasHdr10;

        public string DynamicRangeBadge
        {
            get
            {
                if (HasDolbyVision && HasHdr10) return "DV • HDR10";
                if (HasDolbyVision) return "DV";
                if (HasHdr10) return "HDR10";
                return string.Empty;
            }
        }

        public bool HasDynamicRangeBadge => !string.IsNullOrEmpty(DynamicRangeBadge);

        public string FileSizeLabel
        {
            get
            {
                if (BehaviorHints?.VideoSize != null && BehaviorHints.VideoSize.Value > 0)
                {
                    double bytes = BehaviorHints.VideoSize.Value;
                    if (bytes >= 1024.0 * 1024.0 * 1024.0)
                        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F1} GB";
                    if (bytes >= 1024.0 * 1024.0)
                        return $"{bytes / (1024.0 * 1024.0):F0} MB";
                }

                var m = Regex.Match(MetadataSearchText, @"\b(\d+(?:\.\d+)?)\s*(GB|GiB|MB|MiB)\b", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string unit = m.Groups[2].Value.ToUpperInvariant().Replace("IB", "B");
                    return $"{m.Groups[1].Value} {unit}";
                }
                return string.Empty;
            }
        }

        public bool HasFileSizeLabel => !string.IsNullOrEmpty(FileSizeLabel);

        public int SeedCount
        {
            get
            {
                // Torrentio titles look like "👤 1061 💾 956.29 MB ⚙️ ThePirateBay"
                // (the count is separated from the emoji by a space).
                var m = Regex.Match(MetadataSearchText, @"(?:\uD83D\uDC64\s*|\bseeds?\s*[:=]?\s*|\bS:\s*)\s*(\d+)", RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int seeds))
                    return seeds;
                return 0;
            }
        }

        public string QualityTag
        {
            get
            {
                switch (ResolutionHeight)
                {
                    case 2160: return "4K";
                    case 1440: return "1440p";
                    case 1080: return "1080p";
                    case 720: return "720p";
                    case 480: return "480p";
                    default: return "SD";
                }
            }
        }

        public string SourceKindTag
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(PlayableHttpUrl))
                {
                    if (ClientResolve?.IsCached == true) return "DEBRID";
                    return "DIRECT";
                }
                if (NeedsDebridResolve) return "P2P / TORRENT";
                if (!string.IsNullOrWhiteSpace(YtId)) return "YOUTUBE";
                return "EXTERNAL";
            }
        }

        public int QualityRank
        {
            get
            {
                switch (ResolutionHeight)
                {
                    case 2160: return 5;
                    case 1440: return 4;
                    case 1080: return 3;
                    case 720: return 2;
                    case 480: return 1;
                    default: return 0;
                }
            }
        }

        private static bool IsMagnet(string value) =>
            value.TrimStart().StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);

        private static bool IsTorrentScheme(string value) =>
            value.TrimStart().StartsWith("torrent:", StringComparison.OrdinalIgnoreCase);
    }

    public class StreamBehaviorHints
    {
        public bool? NotWebReady { get; set; }
        public string BingeGroup { get; set; }
        public string Filename { get; set; }
        public long? VideoSize { get; set; }
        public string VideoHash { get; set; }
        public ProxyHeaders ProxyHeaders { get; set; }
    }

    public class ProxyHeaders
    {
        public Dictionary<string, string> Request { get; set; } = new Dictionary<string, string>();
    }

    public class StreamClientResolve
    {
        public string Type { get; set; }
        public string InfoHash { get; set; }
        public int? FileIdx { get; set; }
        public string MagnetUri { get; set; }
        public string Service { get; set; }
        public bool? IsCached { get; set; }
    }

    public class AddonStreamsGroup
    {
        public string AddonName { get; set; } = string.Empty;
        public string AddonLogo { get; set; }
        public List<StreamItem> Streams { get; set; } = new List<StreamItem>();
        public string ErrorMessage { get; set; }
        /// <summary>Addon is installed (e.g. catalogs/meta/subtitles only) but declares no stream resource.</summary>
        public bool IsSkippedNonStream { get; set; }
    }

    public class SubtitleTrack
    {
        public string Id { get; set; }
        public string Url { get; set; } = string.Empty;
        public string Lang { get; set; } = "en";
        public string AddonName { get; set; } = string.Empty;
        public string DisplayLabel => string.IsNullOrWhiteSpace(AddonName)
            ? Lang.ToUpperInvariant()
            : $"{Lang.ToUpperInvariant()} ({AddonName})";
    }
}
