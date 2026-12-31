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
    private readonly TextBlock _summary = Ui.Label("", 12, false, Ui.Subtle);
    private readonly ComboBox _addonFilter = new() { MinWidth = 170 };
    private readonly ComboBox _qualityFilter = new() { MinWidth = 150 };
    private readonly ComboBox _sortCombo = new() { MinWidth = 190 };
    private readonly Dictionary<string, string> _groupSummary = new(StringComparer.OrdinalIgnoreCase);
    private bool _suppressFilterEvents;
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

        _suppressFilterEvents = true;
        _addonFilter.ItemsSource = new List<string> { "All Addons" };
        _addonFilter.SelectedIndex = 0;
        _qualityFilter.ItemsSource = new List<string> { "All Qualities", "4K", "1440p", "1080p", "720p", "480p" };
        _qualityFilter.SelectedIndex = 0;
        _sortCombo.ItemsSource = new List<string> { "Best (HDR-aware)", "Seeders", "Resolution", "Direct first" };
        _sortCombo.SelectedIndex = 0;
        _suppressFilterEvents = false;
        _addonFilter.SelectionChanged += (_, _) => { if (!_suppressFilterEvents) SortAndRender(); };
        _qualityFilter.SelectionChanged += (_, _) => { if (!_suppressFilterEvents) SortAndRender(); };
        _sortCombo.SelectionChanged += (_, _) => { if (!_suppressFilterEvents) SortAndRender(); };
        var filterRow = Ui.HRow(10);
        filterRow.Children.Add(_addonFilter);
        filterRow.Children.Add(_qualityFilter);
        filterRow.Children.Add(_sortCombo);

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

        var content = new StackPanel { Spacing = 12, Margin = new Thickness(44, 28, 44, 44) };
        content.Children.Add(header);
        content.Children.Add(filterRow);
        content.Children.Add(_summary);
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
        _groupSummary.Clear();
        _summary.Text = "";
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
        string groupName = string.IsNullOrWhiteSpace(group.AddonName) ? "Addon" : group.AddonName;
        if (!group.IsSkippedNonStream && group.Streams != null)
        {
            foreach (var s in group.Streams)
            {
                if (s == null) continue;
                if (string.IsNullOrWhiteSpace(s.AddonName)) s.AddonName = groupName;
                if (!_streams.Any(x => StreamKey(x) == StreamKey(s))) _streams.Add(s);
            }
            _groupSummary[groupName] = string.IsNullOrWhiteSpace(group.ErrorMessage)
                ? $"{groupName}: {group.Streams.Count}"
                : $"{groupName}: error ({group.ErrorMessage})";
        }
        else if (!string.IsNullOrWhiteSpace(group.ErrorMessage))
        {
            _groupSummary[groupName] = $"{groupName}: error ({group.ErrorMessage})";
        }

        _suppressFilterEvents = true;
        string currentAddon = _addonFilter.SelectedItem as string ?? "All Addons";
        var addonNames = new List<string> { "All Addons" };
        addonNames.AddRange(_streams.Select(s => s.AddonName)
            .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase));
        _addonFilter.ItemsSource = addonNames;
        int idx = addonNames.FindIndex(n => string.Equals(n, currentAddon, StringComparison.OrdinalIgnoreCase));
        _addonFilter.SelectedIndex = idx >= 0 ? idx : 0;
        _suppressFilterEvents = false;
        var groupedStreams = _streams
            .Where(s => !string.IsNullOrWhiteSpace(s.AddonName))
            .GroupBy(s => s.AddonName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ToList();
        var summaryParts = groupedStreams.Take(3).Select(g => $"{g.Key}: {g.Count()}").ToList();
        if (groupedStreams.Count > 3) summaryParts.Add($"+{groupedStreams.Count - 3} more");
        int errorAddons = _groupSummary.Values.Count(v => v.Contains("error", StringComparison.OrdinalIgnoreCase));
        if (errorAddons > 0) summaryParts.Add($"{errorAddons} addon(s) errored/timed out");
        _summary.Text = summaryParts.Count > 0 ? string.Join("  ·  ", summaryParts) : "";
        SortAndRender();
    }

    private static int DynamicRangeRank(StreamItem s)
    {
        if (!SettingsService.Instance.Settings.AutoSwitchHdmiHdr) return 3;
        if (s.HasDolbyVision) return 0;
        if (s.HasHdr10) return 1;
        return 2;
    }

    private static int CompareBest(StreamItem a, StreamItem b)
    {
        int c = DynamicRangeRank(a).CompareTo(DynamicRangeRank(b));
        if (c != 0) return c;
        c = string.IsNullOrWhiteSpace(b.PlayableHttpUrl).CompareTo(string.IsNullOrWhiteSpace(a.PlayableHttpUrl));
        if (c != 0) return c;
        c = b.SeedCount.CompareTo(a.SeedCount);
        if (c != 0) return c;
        c = b.ResolutionHeight.CompareTo(a.ResolutionHeight);
        if (c != 0) return c;
        return string.Compare(a.AddonName, b.AddonName, StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareSeeders(StreamItem a, StreamItem b)
    {
        int c = b.SeedCount.CompareTo(a.SeedCount);
        if (c != 0) return c;
        return CompareBest(a, b);
    }

    private static int CompareResolution(StreamItem a, StreamItem b)
    {
        int c = b.ResolutionHeight.CompareTo(a.ResolutionHeight);
        if (c != 0) return c;
        return CompareBest(a, b);
    }

    private static int CompareDirect(StreamItem a, StreamItem b)
    {
        int c = string.IsNullOrWhiteSpace(b.PlayableHttpUrl).CompareTo(string.IsNullOrWhiteSpace(a.PlayableHttpUrl));
        if (c != 0) return c;
        return CompareBest(a, b);
    }

    private static bool MatchesQuality(StreamItem s, string quality)
    {
        if (string.IsNullOrWhiteSpace(quality) || quality == "All Qualities") return true;
        return quality switch
        {
            "4K" => s.ResolutionHeight >= 2160,
            "1440p" => s.ResolutionHeight >= 1440 && s.ResolutionHeight < 2160,
            "1080p" => s.ResolutionHeight >= 1080 && s.ResolutionHeight < 1440,
            "720p" => s.ResolutionHeight >= 720 && s.ResolutionHeight < 1080,
            "480p" => s.ResolutionHeight > 0 && s.ResolutionHeight < 720,
            _ => true
        };
    }

    private void SortAndRender()
    {
        _streams.Sort(CompareBest);
        string addonFilter = _addonFilter.SelectedItem as string ?? "All Addons";
        string qualityFilter = _qualityFilter.SelectedItem as string ?? "All Qualities";
        string sortMode = _sortCombo.SelectedItem as string ?? "Best (HDR-aware)";

        var display = _streams.Where(s =>
        {
            if (addonFilter != "All Addons" && !string.Equals(s.AddonName, addonFilter, StringComparison.OrdinalIgnoreCase))
                return false;
            return MatchesQuality(s, qualityFilter);
        }).ToList();

        Comparison<StreamItem> comparison = sortMode switch
        {
            "Seeders" => CompareSeeders,
            "Resolution" => CompareResolution,
            "Direct first" => CompareDirect,
            _ => CompareBest
        };
        display.Sort(comparison);
        int resultLimit = SettingsService.Instance.Settings.StreamResultLimit;
        if (resultLimit > 0)
        {
            resultLimit = Math.Max(1, Math.Min(200, resultLimit));
            if (display.Count > resultLimit)
                display = display.Take(resultLimit).ToList();
        }

        Ui.Clear(_list);
        if (display.Count == 0 && _streams.Count > 0)
        {
            _list.Children.Add(Ui.Label("No streams match the selected filters.", 13, false, Ui.Subtle));
            return;
        }
        foreach (var stream in display)
        {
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
            Ui.DecorateCard(btn);
            btn.Click += (_, _) => _ = LaunchStreamAsync(captured);
            _list.Children.Add(btn);
        }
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
