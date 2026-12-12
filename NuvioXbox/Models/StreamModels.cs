using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NuvioXbox.Models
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

        public string QualityTag
        {
            get
            {
                var text = $"{Name} {Title} {Description} {BehaviorHints?.Filename}";
                if (Regex.IsMatch(text, @"\b(2160p|4k|uhd)\b", RegexOptions.IgnoreCase)) return "4K";
                if (Regex.IsMatch(text, @"\b1080p\b", RegexOptions.IgnoreCase)) return "1080p";
                if (Regex.IsMatch(text, @"\b720p\b", RegexOptions.IgnoreCase)) return "720p";
                if (Regex.IsMatch(text, @"\b480p\b", RegexOptions.IgnoreCase)) return "480p";
                return "SD";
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
                if (NeedsDebridResolve) return "DEBRID/TORRENT";
                if (!string.IsNullOrWhiteSpace(YtId)) return "YOUTUBE";
                return "EXTERNAL";
            }
        }

        public int QualityRank
        {
            get
            {
                switch (QualityTag)
                {
                    case "4K": return 4;
                    case "1080p": return 3;
                    case "720p": return 2;
                    case "480p": return 1;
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
