using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class DetailView : UserControl
{
    private readonly MainWindow _shell;
    private readonly DetailArgs _args;
    private Meta _meta;
    private List<IGrouping<int, VideoEpisode>> _seasons = new();
    private Dictionary<string, WatchProgressItem> _progressByVideoId = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, WatchProgressItem> _progressByNumber = new(StringComparer.OrdinalIgnoreCase);
    private int _selectedSeason;

    private readonly BackdropBanner _backdrop = new(260, 12);
    private readonly Image _poster = new() { Width = 150, Height = 225, Stretch = Stretch.UniformToFill };
    private readonly TextBlock _title = Ui.Label("", 32, true);
    private readonly TextBlock _metaLine = Ui.Label("", 14, true, Ui.Accent);
    private readonly TextBlock _desc = Ui.Label("", 14, false, Ui.Muted, maxLines: 3, trim: true);
    private readonly Button _descMore;
    private readonly TextBlock _status = Ui.Label("", 13, false, Ui.Subtle);
    private readonly TextBlock _nextUp = Ui.Label("", 14, true, Ui.Accent);
    private readonly TextBox _episodeFilter = new() { Watermark = "Filter episodes...", IsVisible = false, MinWidth = 280 };
    private readonly Button _playButton;
    private readonly Button _libraryButton;
    private readonly Button _watchedButton;
    private readonly StackPanel _seasonRow = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly StackPanel _episodes = new() { Spacing = 8 };
    private bool _descExpanded;
    private int _episodeRenderLimit = 60;
    private string _pendingEpisodeFocus;

    public DetailView(MainWindow shell, DetailArgs args)
    {
        _shell = shell;
        _args = args;
        _playButton = Ui.Btn("▶ Play", () => PlayPrimary(), primary: true, width: 170);
        _libraryButton = Ui.Btn("+ Add to Library", () => _ = ToggleLibraryAsync(), width: 190);
        _watchedButton = Ui.Btn("Mark as Watched", () => _ = ToggleWatchedAsync(), width: 190);
        _descMore = Ui.SmallBtn("More", () => { _descExpanded = !_descExpanded; UpdateDescription(); });
        _descMore.IsVisible = false;
        _episodeFilter.TextChanged += (_, _) => { _episodeRenderLimit = 60; RenderEpisodes(); };

        var back = Ui.Btn("← Back", () => _shell.GoBack());
        var backdropBorder = _backdrop;
        var posterBorder = new Border
        {
            Width = 150,
            Height = 225,
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Background = Ui.Card,
            Child = _poster
        };
        var info = new StackPanel { Spacing = 10 };
        info.Children.Add(_metaLine);
        info.Children.Add(_title);
        info.Children.Add(_desc);
        info.Children.Add(_descMore);
        info.Children.Add(_status);
        var buttons = Ui.HRow();
        buttons.Children.Add(_playButton);
        buttons.Children.Add(_libraryButton);
        buttons.Children.Add(_watchedButton);
        info.Children.Add(buttons);
        info.Children.Add(_nextUp);

        var hero = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 20 };
        Grid.SetColumn(posterBorder, 0);
        Grid.SetColumn(info, 1);
        hero.Children.Add(posterBorder);
        hero.Children.Add(info);

        var content = new StackPanel { Spacing = 16, Margin = new Thickness(44, 24, 44, 44) };
        content.Children.Add(back);
        content.Children.Add(backdropBorder);
        content.Children.Add(hero);
        content.Children.Add(_episodeFilter);
        content.Children.Add(_seasonRow);
        content.Children.Add(_episodes);
        Content = Ui.PageScroll(content);

        if (_args.Preview != null) ApplyPreview(_args.Preview);
        Loaded += (_, _) => _ = LoadAsync();
    }

    private void UpdateDescription()
    {
        var text = _desc.Text ?? string.Empty;
        _desc.MaxLines = _descExpanded ? 0 : 3;
        _desc.TextTrimming = _descExpanded ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        _descMore.IsVisible = text.Length > 260;
        _descMore.Content = _descExpanded ? "Less" : "More";
    }

    private void ApplyPreview(MetaPreview preview)
    {
        _title.Text = preview.Name ?? "";
        _desc.Text = preview.Description ?? "";
        UpdateDescription();
        _metaLine.Text = BuildMetaLine(preview.Type, preview.ReleaseInfo, preview.ImdbRating, preview.Genres);
        _backdrop.SetImage(preview.DisplayBackdrop);
        RemoteImages.Set(_poster, preview.Poster, 600);
    }

    private static string BuildMetaLine(string type, string releaseInfo, string imdbRating, IEnumerable<string> genres)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(type)) parts.Add(type.ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(releaseInfo)) parts.Add(releaseInfo);
        if (!string.IsNullOrWhiteSpace(imdbRating)) parts.Add("★ " + imdbRating);
        if (genres != null)
        {
            var g = string.Join(", ", genres.Take(3));
            if (!string.IsNullOrWhiteSpace(g)) parts.Add(g);
        }
        return string.Join("  •  ", parts);
    }

    private async Task LoadAsync()
    {
        _status.Text = "Loading details...";
        try
        {
            var meta = await AddonService.Instance.GetMetaAsync(_args.Type, _args.Id, _args.AddonBaseUrl);
            if (meta == null && _args.Preview != null)
            {
                meta = new Meta
                {
                    Id = _args.Preview.Id,
                    Type = _args.Preview.Type,
                    Name = _args.Preview.Name,
                    Poster = _args.Preview.Poster,
                    Background = _args.Preview.Background,
                    Description = _args.Preview.Description,
                    ReleaseInfo = _args.Preview.ReleaseInfo,
                    ImdbRating = _args.Preview.ImdbRating,
                    Genres = _args.Preview.Genres,
                    AddonBaseUrl = _args.AddonBaseUrl
                };
            }
            if (meta == null)
            {
                _status.Text = "Could not load metadata.";
                return;
            }
            _meta = meta;
            RebuildProgressLookup(meta.Id);
            _status.Text = "";
            _title.Text = meta.Name ?? "";
            _desc.Text = meta.Description ?? "";
            UpdateDescription();
            _metaLine.Text = BuildMetaLine(meta.Type, meta.ReleaseInfo, meta.ImdbRating, meta.Genres);
            _backdrop.SetImage(meta.DisplayBackdrop);
            RemoteImages.Set(_poster, meta.Poster, 600);
            BuildSeasons();
            UpdateButtons();
            _episodeFilter.IsVisible = _seasons.Count > 0;
            if (!string.IsNullOrWhiteSpace(_args.FocusEpisodeId))
            {
                _pendingEpisodeFocus = _args.FocusEpisodeId;
                foreach (var group in _seasons)
                {
                    if (group.Any(v => v.Id == _args.FocusEpisodeId))
                    {
                        _selectedSeason = group.Key;
                        break;
                    }
                }
            }
            RenderSeasonTabs();
            RenderEpisodes();
            Dispatcher.UIThread.Post(() => _playButton.Focus(), DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] detail load failed", ex);
            _status.Text = "Could not load details: " + ex.Message;
        }
    }

    private void BuildSeasons()
    {
        if (_meta == null)
        {
            _seasons = new();
            return;
        }
        var all = _meta.Videos ?? new List<VideoEpisode>();
        var withSeason = all.Where(v => (v.Season ?? 0) > 0).ToList();
        var source = withSeason.Count > 0 ? withSeason : all;
        _seasons = source
            .OrderBy(v => v.Season ?? 0)
            .ThenBy(v => v.Episode ?? int.MaxValue)
            .GroupBy(v => v.Season ?? 1)
            .ToList();
        _selectedSeason = _seasons.Count > 0 ? _seasons[0].Key : 1;
    }

    private void RenderSeasonTabs()
    {
        Ui.Clear(_seasonRow);
        _seasonRow.IsVisible = _seasons.Count > 0;
        foreach (var group in _seasons)
        {
            int key = group.Key;
            bool selected = key == _selectedSeason;
            var btn = Ui.Btn($"Season {key}", () =>
            {
                _selectedSeason = key;
                _episodeRenderLimit = 60;
                RenderSeasonTabs();
                RenderEpisodes();
            }, primary: selected);
            _seasonRow.Children.Add(btn);
        }
    }

    private void RenderEpisodes()
    {
        Ui.Clear(_episodes);
        var group = _seasons.FirstOrDefault(g => g.Key == _selectedSeason);
        if (group == null) return;
        string filter = (_episodeFilter.Text ?? string.Empty).Trim();
        var episodes = string.IsNullOrWhiteSpace(filter)
            ? group.ToList()
            : group.Where(e => (e.Title ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                || (e.Overview ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                || (e.CodeLabel ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                || (e.AirDateLabel ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        if (episodes.Count == 0)
        {
            _episodes.Children.Add(Ui.Label("No episodes match your filter.", 13, false, Ui.Subtle));
            return;
        }
        // Keep the visual tree bounded for long seasons; the rest load on demand.
        if (!string.IsNullOrWhiteSpace(_pendingEpisodeFocus))
        {
            int focusIdx = episodes.FindIndex(e => string.Equals(e.Id, _pendingEpisodeFocus, StringComparison.OrdinalIgnoreCase));
            if (focusIdx >= _episodeRenderLimit) _episodeRenderLimit = focusIdx + 1;
        }
        var visibleEpisodes = episodes.Take(_episodeRenderLimit).ToList();
        foreach (var ep in visibleEpisodes)
        {
            var captured = ep;
            var prog = GetEpisodeProgress(ep);
            string progress = "";
            if (prog != null)
            {
                progress = prog.IsCompleted ? "  ✓ Watched" : $"  Resume {Ui.FormatTime(prog.PositionMs)}";
            }
            var text = new StackPanel { Spacing = 3 };
            text.Children.Add(Ui.Label($"{ep.CodeLabel}  {ep.Title}{progress}", 15, true, maxLines: 1, trim: true));
            if (!string.IsNullOrWhiteSpace(ep.AirDateLabel))
                text.Children.Add(Ui.Label(ep.AirDateLabel, 12, true, ep.IsUpcoming ? Ui.Accent : Ui.Muted, maxLines: 1, trim: true));
            if (!string.IsNullOrWhiteSpace(ep.Overview))
                text.Children.Add(Ui.Label(ep.Overview, 12, false, Ui.Subtle, maxLines: 2, trim: true));
            if (prog != null && !prog.IsCompleted && prog.ProgressRatio > 0.01)
            {
                text.Children.Add(new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 1,
                    Value = Math.Min(1, Math.Max(0, prog.ProgressRatio)),
                    Height = 5,
                    Width = 240,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Foreground = Ui.Accent,
                    Background = Ui.CardHover,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14 };
            var thumb = new Border
            {
                Width = 130,
                Height = 74,
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                Background = Ui.Card,
                Child = Ui.Poster(ep.Thumbnail, 130, 74)
            };
            Grid.SetColumn(thumb, 0);
            Grid.SetColumn(text, 1);
            row.Children.Add(thumb);
            row.Children.Add(text);

            var btn = new Button
            {
                Content = row,
                Background = Ui.Card,
                BorderBrush = Ui.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0)
            };
            Ui.DecorateCard(btn);
            btn.Click += (_, _) => OpenStreams(captured);
            btn.GotFocus += (_, _) => { try { btn.BringIntoView(); } catch { } };
            _episodes.Children.Add(btn);
            if (!string.IsNullOrWhiteSpace(_pendingEpisodeFocus)
                && string.Equals(ep.Id, _pendingEpisodeFocus, StringComparison.OrdinalIgnoreCase))
            {
                _pendingEpisodeFocus = null;
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        btn.BringIntoView();
                        btn.Focus();
                    }
                    catch { }
                }, DispatcherPriority.Background);
            }
        }
        if (visibleEpisodes.Count < episodes.Count)
        {
            var more = Ui.Btn($"Show more episodes ({visibleEpisodes.Count} of {episodes.Count})", () =>
            {
                _episodeRenderLimit += 60;
                RenderEpisodes();
            }, width: 280);
            more.HorizontalAlignment = HorizontalAlignment.Left;
            _episodes.Children.Add(more);
        }
    }

    private void RebuildProgressLookup(string contentId)
    {
        var byVideoId = new Dictionary<string, WatchProgressItem>(StringComparer.OrdinalIgnoreCase);
        var byNumber = new Dictionary<string, WatchProgressItem>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(contentId))
        {
            foreach (var p in SettingsService.Instance.WatchProgress)
            {
                if (p == null || !string.Equals(p.ContentId, contentId, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(p.VideoId) && !byVideoId.ContainsKey(p.VideoId))
                    byVideoId[p.VideoId] = p;
                if (p.Season.HasValue && p.Episode.HasValue)
                {
                    string key = $"{p.Season.Value}|{p.Episode.Value}";
                    if (!byNumber.ContainsKey(key)) byNumber[key] = p;
                }
            }
        }
        _progressByVideoId = byVideoId;
        _progressByNumber = byNumber;
    }

    private WatchProgressItem GetEpisodeProgress(VideoEpisode ep)
    {
        if (ep == null || _meta == null) return null;
        if (!string.IsNullOrWhiteSpace(ep.Id) && _progressByVideoId.TryGetValue(ep.Id, out var byId))
            return byId;
        if (ep.Season.HasValue && ep.Episode.HasValue &&
            _progressByNumber.TryGetValue($"{ep.Season.Value}|{ep.Episode.Value}", out var byNumber))
            return byNumber;
        return null;
    }

    private VideoEpisode GetPrimaryEpisode()
    {
        if (_meta == null || _seasons.Count == 0) return null;
        var ordered = _seasons.SelectMany(g => g).ToList();
        if (ordered.Count == 0) return null;
        var entries = new List<(VideoEpisode Ep, WatchProgressItem Prog, int Index)>();
        for (int i = 0; i < ordered.Count; i++)
        {
            var prog = GetEpisodeProgress(ordered[i]);
            if (prog != null) entries.Add((ordered[i], prog, i));
        }
        VideoEpisode bestPartial = null;
        DateTimeOffset bestTime = DateTimeOffset.MinValue;
        int bestIndex = -1;
        foreach (var entry in entries)
        {
            var prog = entry.Prog;
            if (prog.IsCompleted || prog.PositionMs <= 5000) continue;
            bool superseded = false;
            foreach (var seed in entries)
            {
                if (!seed.Prog.IsCompleted) continue;
                if (seed.Prog.LastWatchedUtc <= prog.LastWatchedUtc) continue;
                if (seed.Index >= entry.Index) { superseded = true; break; }
            }
            if (superseded) continue;
            if (prog.LastWatchedUtc > bestTime || (prog.LastWatchedUtc == bestTime && entry.Index > bestIndex))
            {
                bestPartial = entry.Ep;
                bestTime = prog.LastWatchedUtc;
                bestIndex = entry.Index;
            }
        }
        if (bestPartial != null) return bestPartial;

        int latestCompletedIndex = -1;
        DateTimeOffset latestCompletedTime = DateTimeOffset.MinValue;
        foreach (var entry in entries)
        {
            if (!entry.Prog.IsCompleted) continue;
            if (entry.Prog.LastWatchedUtc > latestCompletedTime)
            {
                latestCompletedTime = entry.Prog.LastWatchedUtc;
                latestCompletedIndex = entry.Index;
            }
        }
        if (latestCompletedIndex >= 0 && latestCompletedIndex + 1 < ordered.Count)
            return ordered[latestCompletedIndex + 1];
        foreach (var ep in ordered)
        {
            var prog = GetEpisodeProgress(ep);
            if (prog == null || !prog.IsCompleted) return ep;
        }
        return ordered[0];
    }

    private bool IsFullyWatched()
    {
        if (_meta == null) return false;
        if (!string.Equals(_meta.Type, "series", StringComparison.OrdinalIgnoreCase))
            return SettingsService.Instance.GetProgressForEpisode(_meta.Id, _meta.Id)?.IsCompleted == true;
        var eps = _meta.Videos ?? new List<VideoEpisode>();
        if (eps.Count == 0) return false;
        return eps.All(e => GetEpisodeProgress(e)?.IsCompleted == true);
    }

    private void UpdateButtons()
    {
        if (_meta == null) return;
        bool inLib = SettingsService.Instance.IsInLibrary(_meta.Id, _meta.Type);
        _libraryButton.Content = inLib ? "✓ In Library" : "+ Add to Library";
        _watchedButton.Content = IsFullyWatched() ? "✓ Watched" : "Mark as Watched";
        var primary = GetPrimaryEpisode();
        if (primary != null)
        {
            var prog = GetEpisodeProgress(primary);
            if (prog != null && !prog.IsCompleted && prog.PositionMs > 5000)
                _playButton.Content = $"▶ Resume {primary.CodeLabel}";
            else
                _playButton.Content = $"▶ Play {primary.CodeLabel}";
        }
        else
        {
            var movieProgress = SettingsService.Instance.GetProgressForEpisode(_meta.Id, _meta.Id);
            _playButton.Content = movieProgress != null && !movieProgress.IsCompleted && movieProgress.PositionMs > 5000
                ? "▶ Resume"
                : "▶ Play";
        }

        if (string.Equals(_meta.Type, "series", StringComparison.OrdinalIgnoreCase) && primary != null)
        {
            var p = GetEpisodeProgress(primary);
            if (p != null && !p.IsCompleted && p.PositionMs > 5000)
                _nextUp.Text = $"Resume {primary.CodeLabel} · {primary.Title} from {Ui.FormatTime(p.PositionMs)}";
            else
            {
                _nextUp.Text = $"Next Up: {primary.CodeLabel} · {primary.Title}";
                if (primary.IsUpcoming && !string.IsNullOrWhiteSpace(primary.AirDateCompactLabel))
                    _nextUp.Text += $" · {primary.AirDateCompactLabel}";
            }
            _nextUp.IsVisible = true;
        }
        else
        {
            var p = SettingsService.Instance.GetProgressForEpisode(_meta.Id, _meta.Id);
            if (p != null && !p.IsCompleted && p.PositionMs > 5000)
            {
                _nextUp.Text = $"Resume from {Ui.FormatTime(p.PositionMs)}";
                _nextUp.IsVisible = true;
            }
            else
            {
                _nextUp.IsVisible = false;
            }
        }
    }

    private void PlayPrimary()
    {
        if (_meta == null) return;
        if (string.Equals(_meta.Type, "series", StringComparison.OrdinalIgnoreCase))
        {
            var ep = GetPrimaryEpisode();
            if (ep != null)
            {
                OpenStreams(ep);
                return;
            }
        }
        OpenStreams(null);
    }

    private void OpenStreams(VideoEpisode ep)
    {
        if (_meta == null) return;
        _shell.ShowStreams(new StreamArgs
        {
            Meta = _meta,
            Episode = ep,
            VideoId = ep?.Id ?? _meta.Id,
            ContentType = _meta.Type,
            Title = _meta.Name,
            EpisodeTitle = ep?.Title,
            Season = ep?.Season,
            EpisodeNumber = ep?.Episode
        });
    }

    private async Task ToggleLibraryAsync()
    {
        if (_meta == null) return;
        try
        {
            await SettingsService.Instance.ToggleLibraryAsync(new SavedLibraryItem
            {
                Id = _meta.Id,
                Type = _meta.Type,
                Name = _meta.Name,
                Poster = _meta.Poster,
                Background = _meta.Background,
                ReleaseInfo = _meta.ReleaseInfo,
                ImdbRating = _meta.ImdbRating,
                AddonBaseUrl = _meta.AddonBaseUrl
            });
            UpdateButtons();
            _shell.ShowToast(SettingsService.Instance.IsInLibrary(_meta.Id, _meta.Type) ? "Added to Library" : "Removed from Library");
        }
        catch (Exception ex)
        {
            _status.Text = "Library update failed: " + ex.Message;
        }
    }

    private async Task ToggleWatchedAsync()
    {
        if (_meta == null) return;
        try
        {
            await SettingsService.Instance.SetContentWatchedAsync(_meta, !IsFullyWatched());
            RebuildProgressLookup(_meta.Id);
            RenderEpisodes();
            UpdateButtons();
            _shell.ShowToast(IsFullyWatched() ? "Marked watched" : "Marked unwatched");
        }
        catch (Exception ex)
        {
            _status.Text = "Watched update failed: " + ex.Message;
        }
    }
}
