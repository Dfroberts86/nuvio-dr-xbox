using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class StreamSelectionView : UserControl
{
    private readonly MainWindow _shell;
    private readonly StreamArgs _args;
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly TextBlock _status = Ui.Label("", 14, false, Ui.Muted);
    private readonly Border _resolvingOverlay;
    private readonly TextBlock _resolvingText = Ui.Label("", 15, true);
    private readonly List<StreamItem> _streams = new();
    private readonly HashSet<string> _fallbackTried = new(StringComparer.OrdinalIgnoreCase);
    private bool _isResolving;
    private bool _allowAutoPlayBest;
    private bool _autoPlayTriggered;
    private CancellationTokenSource _loadCts;

    public StreamSelectionView(MainWindow shell, StreamArgs args)
    {
        _shell = shell;
        _args = args;
        var back = Ui.Btn("← Back", () => _shell.GoBack());
        var reload = Ui.Btn("Reload Streams", () => _ = LoadStreamsAsync(true));

        string subtitle = (_args.Season.HasValue && _args.EpisodeNumber.HasValue)
            ? $"S{_args.Season:D2}E{_args.EpisodeNumber:D2}  •  {_args.EpisodeTitle}"
            : (_args.ContentType ?? "").ToUpperInvariant();
        var header = new StackPanel { Spacing = 6 };
        header.Children.Add(Ui.Label(_args.Title ?? "Select Stream", 28, true));
        header.Children.Add(Ui.Label(subtitle ?? "", 14, false, Ui.Muted));
        var actions = Ui.HRow();
        actions.Children.Add(back);
        actions.Children.Add(reload);
        header.Children.Add(actions);

        _resolvingText.HorizontalAlignment = HorizontalAlignment.Center;
        _resolvingText.VerticalAlignment = VerticalAlignment.Center;
        _resolvingOverlay = new Border
        {
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#CC0D0D0D")),
            Child = _resolvingText,
            Padding = new Thickness(30),
            IsVisible = false,
            CornerRadius = new CornerRadius(12)
        };

        var content = new StackPanel { Spacing = 14, Margin = new Thickness(44, 28, 44, 44) };
        content.Children.Add(header);
        content.Children.Add(_status);
        content.Children.Add(_list);
        content.Children.Add(_resolvingOverlay);
        Content = Ui.PageScroll(content);

        Loaded += (_, _) => _ = LoadStreamsAsync(false);
    }

    private void SetBusy(string message)
    {
        _resolvingOverlay.IsVisible = !string.IsNullOrEmpty(message);
        _resolvingText.Text = message ?? "";
    }

    private async Task LoadStreamsAsync(bool forceRefreshManifests)
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;
        _streams.Clear();
        _fallbackTried.Clear();
        Ui.Clear(_list);
        _status.Text = "Querying stream addons...";
        _autoPlayTriggered = false;
        _allowAutoPlayBest = SettingsService.Instance.Settings.AutoPlayBestStream;

        try
        {
            var groups = await AddonService.Instance.GetStreamsProgressiveAsync(
                _args.ContentType,
                _args.VideoId,
                group => Dispatcher.UIThread.Post(() => OnGroupArrived(group)),
                forceRefreshManifests,
                token);
            if (token.IsCancellationRequested) return;
            foreach (var g in groups) OnGroupArrived(g);

            // Make sure all streams are shown and sorted with the latest list.
            SortAndRender();
            _status.Text = _streams.Count > 0 ? $"{_streams.Count} stream(s)" : "No streams found.";

            if (_allowAutoPlayBest && !_autoPlayTriggered)
            {
                var best = _streams.FirstOrDefault(IsAutoPlayable);
                if (best != null)
                {
                    _autoPlayTriggered = true;
                    await LaunchStreamAsync(best);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] streams load failed", ex);
            _status.Text = "Failed to load streams: " + ex.Message;
        }
    }

    private void OnGroupArrived(AddonStreamsGroup group)
    {
        if (group == null) return;
        if (!group.IsSkippedNonStream && group.Streams != null)
        {
            foreach (var s in group.Streams)
            {
                if (s == null) continue;
                if (string.IsNullOrWhiteSpace(s.AddonName)) s.AddonName = group.AddonName;
                if (!_streams.Any(x => StreamKey(x) == StreamKey(s))) _streams.Add(s);
            }
        }
        SortAndRender();
    }

    private void SortAndRender()
    {
        _streams.Sort(CompareStreams);
        Ui.Clear(_list);
        int showing = 0;
        foreach (var stream in _streams)
        {
            showing++;
            var captured = stream;
            var info = new StackPanel { Spacing = 3 };
            string title = $"{stream.AddonName}  ·  {(stream.DisplayName ?? "").Replace("\n", " ")}";
            info.Children.Add(Ui.Label(title, 16, true, maxLines: 1, trim: true));
            string desc = (stream.DisplayDescription ?? "").Replace("\r", "").Trim();
            if (desc.Length > 220) desc = desc.Substring(0, 220) + "...";
            if (!string.IsNullOrWhiteSpace(desc))
                info.Children.Add(Ui.Label(desc, 12, false, Ui.Subtle, maxLines: 3, trim: true));
            var badges = new List<string>();
            if (stream.ResolutionHeight > 0) badges.Add($"{stream.ResolutionHeight}p");
            if (!string.IsNullOrWhiteSpace(stream.DynamicRangeBadge)) badges.Add(stream.DynamicRangeBadge);
            if (!string.IsNullOrWhiteSpace(stream.FileSizeLabel)) badges.Add(stream.FileSizeLabel);
            if (stream.SeedCount > 0) badges.Add($"Seeds {stream.SeedCount}");
            if (!string.IsNullOrWhiteSpace(stream.PlayableHttpUrl)) badges.Add("Direct");
            if (badges.Count > 0) info.Children.Add(Ui.Label(string.Join("  ·  ", badges), 12, true, Ui.Accent));

            var btn = new Button
            {
                Content = info,
                Background = Ui.Card,
                BorderBrush = Ui.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0)
            };
            btn.Click += (_, _) => _ = LaunchStreamAsync(captured);
            _list.Children.Add(btn);
        }
    }

    private static int CompareStreams(StreamItem a, StreamItem b)
    {
        // Mirrors the UWP sort: direct HTTP first, then P2P by seeders, then resolution.
        int c = string.IsNullOrWhiteSpace(b.PlayableHttpUrl).CompareTo(string.IsNullOrWhiteSpace(a.PlayableHttpUrl));
        if (c != 0) return c;
        c = b.SeedCount.CompareTo(a.SeedCount);
        if (c != 0) return c;
        c = b.ResolutionHeight.CompareTo(a.ResolutionHeight);
        if (c != 0) return c;
        return string.Compare(a.AddonName, b.AddonName, StringComparison.OrdinalIgnoreCase);
    }

    private static string StreamKey(StreamItem s)
    {
        if (s == null) return "";
        if (!string.IsNullOrWhiteSpace(s.PlayableHttpUrl)) return "url|" + s.PlayableHttpUrl;
        if (!string.IsNullOrWhiteSpace(s.EffectiveInfoHash)) return $"hash|{s.EffectiveInfoHash}|{s.EffectiveFileIdx}";
        return "url|" + (s.Url ?? s.ExternalUrl ?? "");
    }

    private static bool IsAutoPlayable(StreamItem s)
    {
        if (s == null) return false;
        if (!string.IsNullOrWhiteSpace(s.PlayableHttpUrl)) return true;
        return s.NeedsDebridResolve &&
               (DebridService.Instance.HasAnyProviderConfigured() || SettingsService.Instance.Settings.EnableP2PTorrentStreaming);
    }

    public async Task<bool> TryFallbackAsync(StreamItem failed)
    {
        if (!SettingsService.Instance.Settings.AutoFallbackNextStream || failed == null) return false;
        _fallbackTried.Add(StreamKey(failed));
        int idx = _streams.FindIndex(s => ReferenceEquals(s, failed));
        if (idx < 0) idx = _streams.FindIndex(s => StreamKey(s) == StreamKey(failed));
        for (int i = idx + 1; i < _streams.Count; i++)
        {
            var candidate = _streams[i];
            string key = StreamKey(candidate);
            if (string.IsNullOrWhiteSpace(key) || !_fallbackTried.Add(key)) continue;
            _isResolving = false;
            await LaunchStreamAsync(candidate, isFallback: true);
            return true;
        }
        _status.Text = "No more fallback streams. Try another source.";
        return false;
    }

    private async Task LaunchStreamAsync(StreamItem stream, bool isFallback = false)
    {
        if (!isFallback) _fallbackTried.Clear();
        if (_isResolving) return;
        P2PDiagnostics.Log($"[streams] launch addon={stream?.AddonName} seeders={stream?.SeedCount ?? 0} res={stream?.ResolutionHeight ?? 0} direct={!string.IsNullOrWhiteSpace(stream?.PlayableHttpUrl)} fallback={isFallback}");
        _isResolving = true;
        CancellationTokenSource p2pCts = null;
        try
        {
            string resolvedUrl = stream.PlayableHttpUrl;
            if (string.IsNullOrWhiteSpace(resolvedUrl) && stream.NeedsDebridResolve)
            {
                if (DebridService.Instance.HasAnyProviderConfigured())
                {
                    SetBusy("Resolving stream with your Debrid provider...");
                    try { resolvedUrl = await DebridService.Instance.ResolveStreamToUrlAsync(stream); }
                    finally { SetBusy(""); }
                }
                if (string.IsNullOrWhiteSpace(resolvedUrl) && SettingsService.Instance.Settings.EnableP2PTorrentStreaming)
                {
                    SetBusy("Starting P2P torrent stream...");
                    p2pCts = new CancellationTokenSource();
                    try
                    {
                        resolvedUrl = await TorrentStreamingService.Instance.StartStreamAsync(
                            stream,
                            status => Dispatcher.UIThread.Post(() => SetBusy(status)),
                            p2pCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        SetBusy("");
                        if (await TryFallbackAsync(stream)) return;
                        _status.Text = "Timed out waiting for torrent metadata/peers on this source.";
                        return;
                    }
                    finally
                    {
                        SetBusy("");
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(resolvedUrl))
            {
                if (await TryFallbackAsync(stream)) return;
                string message = "Could not start this stream (no peers/seeds available or not cached on Debrid).";
                if (!string.IsNullOrWhiteSpace(DebridService.Instance.LastResolveError))
                    message += " Debrid: " + DebridService.Instance.LastResolveError;
                _status.Text = message;
                return;
            }

            long startPos = 0;
            if (_args.Meta != null)
            {
                var prev = SettingsService.Instance.GetProgressForEpisode(_args.Meta.Id, _args.VideoId);
                if (prev != null && !prev.IsCompleted) startPos = prev.PositionMs;
            }

            SetBusy("");
            _shell.ShowPlayer(new PlayerArgs
            {
                StreamUrl = resolvedUrl,
                Stream = stream,
                Meta = _args.Meta,
                Episode = _args.Episode,
                VideoId = _args.VideoId,
                ContentType = _args.ContentType,
                Title = _args.Title,
                EpisodeTitle = _args.EpisodeTitle,
                Season = _args.Season,
                EpisodeNumber = _args.EpisodeNumber,
                StartPositionMs = startPos
            });
        }
        catch (Exception ex)
        {
            SetBusy("");
            P2PDiagnostics.LogException("[linux] launch stream failed", ex);
            if (await TryFallbackAsync(stream)) return;
            _status.Text = "Could not open stream: " + ex.Message;
        }
        finally
        {
            _isResolving = false;
        }
    }
}
