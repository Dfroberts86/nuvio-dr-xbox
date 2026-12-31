using Nuvio.Core.Models;

namespace Nuvio.Linux;

public sealed class DetailArgs
{
    public string Id { get; set; }
    public string Type { get; set; }
    public string AddonBaseUrl { get; set; }
    public MetaPreview Preview { get; set; }
    public string FocusEpisodeId { get; set; }
}

public sealed class StreamArgs
{
    public Meta Meta { get; set; }
    public VideoEpisode Episode { get; set; }
    public string VideoId { get; set; }
    public string ContentType { get; set; }
    public string Title { get; set; }
    public string EpisodeTitle { get; set; }
    public int? Season { get; set; }
    public int? EpisodeNumber { get; set; }
    public string PreferredAddonName { get; set; }
    public string PreferredBingeGroup { get; set; }
    public bool AutoPlayBest { get; set; }
}

public sealed class PlayerArgs
{
    public string StreamUrl { get; set; }
    public StreamItem Stream { get; set; }
    public Meta Meta { get; set; }
    public VideoEpisode Episode { get; set; }
    public string VideoId { get; set; }
    public string ContentType { get; set; }
    public string Title { get; set; }
    public string EpisodeTitle { get; set; }
    public int? Season { get; set; }
    public int? EpisodeNumber { get; set; }
    public long StartPositionMs { get; set; }
}
