using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NuvioXbox.Helpers;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed partial class DetailPage : Page
    {
        private DetailNavigationArgs _args;
        private Meta _meta;
        private List<IGrouping<int, VideoEpisode>> _seasonGroups = new List<IGrouping<int, VideoEpisode>>();
        private Dictionary<string, WatchProgressItem> _progressByVideoId =
            new Dictionary<string, WatchProgressItem>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, WatchProgressItem> _progressByNumber =
            new Dictionary<string, WatchProgressItem>(StringComparer.OrdinalIgnoreCase);
        private bool _isActive;
        private string _posterUrl;
        private string _backdropUrl;

        public DetailPage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
          try
          {
            base.OnNavigatedTo(e);
            _isActive = true;
            _args = e.Parameter as DetailNavigationArgs;
            Services.P2PDiagnostics.SetVerboseImageLog(true);
            Services.P2PDiagnostics.Log(
                $"[detail] navigatedTo id={_args?.Id} type={_args?.Type} focusEp={_args?.FocusEpisodeId} preview={_args?.Preview != null}");
            Services.P2PDiagnostics.LogMemory("[detail] enter");
            if (_args == null)
            {
                Services.P2PDiagnostics.Log("[detail] no navigation args");
                return;
            }

            if (_args.Preview != null)
            {
                ApplyPreview(_args.Preview);
            }

            await LoadMetaAsync();
            Services.P2PDiagnostics.Log($"[detail] LoadMetaAsync returned active={_isActive}");
          }
          catch (Exception ex) { Services.P2PDiagnostics.LogException("[detail] OnNavigatedTo", ex); }
        }

        private void ApplyPreview(MetaPreview preview)
        {
            Services.P2PDiagnostics.Log("[detail] ApplyPreview start");
            TitleText.Text = preview.Name;
            DescriptionText.Text = preview.Description ?? string.Empty;
            SetImage(PosterImage, preview.Poster, false);
            SetImage(BackdropImage, preview.DisplayBackdrop, true);
            Services.P2PDiagnostics.Log("[detail] ApplyPreview done");
        }

        private async Task LoadMetaAsync()
        {
            var args = _args;
            if (args == null) return;

            // Delay the loading ring ~300 ms: cached/fast metas open without a flash.
            var fetchTask = AddonService.Instance.GetMetaAsync(args.Type, args.Id, args.AddonBaseUrl);
            _ = fetchTask.ContinueWith(t =>
            {
                var ignored = t.Exception;
                if (ignored != null)
                    Services.P2PDiagnostics.Log($"[detail] meta fetch faulted: {ignored.GetBaseException().GetType().Name}: {ignored.GetBaseException().Message}");
            }, TaskScheduler.Default);
            try
            {
                var completed = await Task.WhenAny(fetchTask, Task.Delay(300));
                if (!_isActive)
                {
                    Services.P2PDiagnostics.Log("[detail] LoadMetaAsync abandoned before meta returned; skipping UI updates");
                    return;
                }
                if (completed != fetchTask)
                {
                    DetailLoading.IsActive = true;
                    DetailLoading.Visibility = Visibility.Visible;
                }
                var meta = await fetchTask;
                Services.P2PDiagnostics.Log(
                    $"[detail] meta fetch done null={meta == null} videos={meta?.Videos?.Count} active={_isActive}");
                if (!_isActive)
                {
                    Services.P2PDiagnostics.Log("[detail] LATE meta fetch completed after leave; skipping RenderMeta");
                    return;
                }
                if (meta == null && args.Preview != null)
                {
                    meta = new Meta
                    {
                        Id = args.Preview.Id,
                        Type = args.Preview.Type,
                        Name = args.Preview.Name,
                        Poster = args.Preview.Poster,
                        Background = args.Preview.Background,
                        Description = args.Preview.Description,
                        ReleaseInfo = args.Preview.ReleaseInfo,
                        ImdbRating = args.Preview.ImdbRating,
                        Genres = args.Preview.Genres,
                        AddonBaseUrl = args.AddonBaseUrl
                    };
                }

                if (meta != null)
                {
                    _meta = meta;
                    await RenderMetaAsync(_meta);
                }
            }
            catch (Exception ex)
            {
                Services.P2PDiagnostics.LogException("[detail] LoadMetaAsync failed", ex);
            }
            finally
            {
                try
                {
                    DetailLoading.IsActive = false;
                    DetailLoading.Visibility = Visibility.Collapsed;
                }
                catch { }
            }
        }

        private void LogMetaShape(Meta meta)
        {
            try
            {
                if (meta == null) return;
                int nameLen = meta.Name?.Length ?? 0;
                int descLen = meta.Description?.Length ?? 0;
                int videoCount = meta.Videos?.Count ?? 0;
                int seasons = 0;
                int maxSeasonEps = 0;
                if (meta.Videos != null && meta.Videos.Count > 0)
                {
                    var grouped = meta.Videos.GroupBy(v => v.Season ?? 0).ToList();
                    seasons = grouped.Count;
                    maxSeasonEps = grouped.Max(g => g.Count());
                }
                Services.P2PDiagnostics.Log(
                    $"[detail] meta shape id={meta.Id} type={meta.Type} nameLen={nameLen} descLen={descLen} videos={videoCount} seasons={seasons} maxSeasonEps={maxSeasonEps} posterHost={UrlHost(meta.Poster)} backdropHost={UrlHost(meta.DisplayBackdrop)}");
            }
            catch
            {
            }
        }

        private static string UrlHost(string url)
        {
            try
            {
                string safe = ImageUrlHelper.SanitizeHttpUrl(url);
                if (safe == null) return "(none)";
                return Uri.TryCreate(safe, UriKind.Absolute, out var uri) ? uri.Host : "(invalid)";
            }
            catch
            {
                return "(error)";
            }
        }

        private async Task RenderMetaAsync(Meta meta)
        {
            if (!_isActive)
            {
                Services.P2PDiagnostics.Log("[detail] RenderMeta skipped (page inactive)");
                return;
            }
            Services.P2PDiagnostics.Log($"[detail] RenderMeta start videos={meta.Videos?.Count ?? 0}");
            Services.P2PDiagnostics.LogMemory("[detail] RenderMeta start");
            LogMetaShape(meta);
            TitleText.Text = meta.Name;
            DescriptionText.Text = meta.Description ?? string.Empty;
            Services.P2PDiagnostics.Log("[detail] RenderMeta text set");
            SetImage(PosterImage, meta.Poster, false);
            Services.P2PDiagnostics.Log("[detail] RenderMeta poster set");
            SetImage(BackdropImage, meta.DisplayBackdrop, true);
            Services.P2PDiagnostics.Log("[detail] RenderMeta backdrop set");

            var info = new List<string>();
            if (!string.IsNullOrWhiteSpace(meta.ReleaseInfo)) info.Add(meta.ReleaseInfo);
            if (!string.IsNullOrWhiteSpace(meta.ImdbRating)) info.Add($"★ {meta.ImdbRating}");
            if (!string.IsNullOrWhiteSpace(meta.Runtime)) info.Add(meta.Runtime);
            if (meta.Genres.Count > 0) info.Add(string.Join(", ", meta.Genres.Take(4)));
            MetaInfoLine.Text = string.Join("  •  ", info);

            var credits = new List<string>();
            if (meta.Directors.Count > 0) credits.Add("Director: " + string.Join(", ", meta.Directors.Take(3)));
            if (meta.Cast.Count > 0) credits.Add("Cast: " + string.Join(", ", meta.Cast.Take(5).Select(c => c.Name)));
            CreditsText.Text = string.Join("\n", credits);

            Services.P2PDiagnostics.Log("[detail] RenderMeta info/credits built");
            RebuildProgressLookup(meta.Id);
            UpdateLibraryButton();
            Services.P2PDiagnostics.Log("[detail] RenderMeta library button updated");
            UpdateWatchedButton();
            Services.P2PDiagnostics.Log("[detail] RenderMeta watched button updated");

            VideoEpisode focusEpisode = null;
            if (meta.IsSeries && meta.Videos.Count > 0)
            {
                EpisodesSection.Visibility = Visibility.Visible;
                var videos = meta.Videos.ToList();
                bool blurUnwatched = SettingsService.Instance.Settings.BlurUnwatchedEpisodes;
                var progressSnapshot = SettingsService.Instance.WatchProgress
                    .Where(p => p != null && string.Equals(p.ContentId, meta.Id, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                // Long-running series can have hundreds/thousands of episodes;
                // progress matching must not run on the UI thread or write a log
                // line per episode.
                var states = await Task.Run(() => ComputeEpisodeStates(videos, progressSnapshot, blurUnwatched));
                if (!_isActive) return;
                foreach (var state in states)
                {
                    state.Episode.ProgressRatio = state.ProgressRatio;
                    state.Episode.IsWatched = state.IsWatched;
                    state.Episode.HideThumbnailAsSpoiler = state.HideSpoiler;
                }
                Services.P2PDiagnostics.Log($"[detail] episode progress applied count={states.Count}");

                _seasonGroups = meta.Videos
                    .Where(v => (v.Season ?? 0) > 0)
                    .OrderBy(v => v.Season)
                    .ThenBy(v => v.Episode ?? int.MaxValue)
                    .GroupBy(v => v.Season ?? 1)
                    .ToList();

                if (_seasonGroups.Count == 0)
                {
                    _seasonGroups = meta.Videos.GroupBy(v => v.Season ?? 0).ToList();
                }

                SeasonsList.ItemsSource = _seasonGroups.Select(g => $"Season {g.Key}").ToList();

                // Returning from the player/streams for an episode: reopen on that
                // episode's season instead of always resetting to Season 1.
                int selectedSeasonIdx = 0;
                focusEpisode = !string.IsNullOrWhiteSpace(_args?.FocusEpisodeId)
                    ? meta.Videos.FirstOrDefault(v => v.Id == _args.FocusEpisodeId)
                    : null;
                if (focusEpisode != null)
                {
                    int idx = _seasonGroups.FindIndex(g => g.Key == (focusEpisode.Season ?? 0));
                    if (idx < 0) idx = _seasonGroups.FindIndex(g => g.Any(v => v.Id == focusEpisode.Id));
                    if (idx >= 0) selectedSeasonIdx = idx;
                }

                if (_seasonGroups.Count > 0)
                {
                    SeasonsList.SelectedIndex = selectedSeasonIdx;
                    EpisodesList.ItemsSource = _seasonGroups[selectedSeasonIdx].ToList();
                }
                Services.P2PDiagnostics.Log(
                    $"[detail] seasons/episodes set groups={_seasonGroups.Count} selected={selectedSeasonIdx}");
                PlayPrimaryButton.Content = GetPrimaryPlayLabel();
                UpdateNextUpText();
            }
            else
            {
                EpisodesSection.Visibility = Visibility.Collapsed;
                PlayPrimaryButton.Content = GetPrimaryPlayLabel();
                UpdateNextUpText();
            }

            if (focusEpisode != null)
            {
                _ = FocusEpisodeAfterRender(focusEpisode);
            }
            else
            {
                PlayPrimaryButton.Focus(FocusState.Programmatic);
            }
            Services.P2PDiagnostics.Log("[detail] RenderMeta done");
            Services.P2PDiagnostics.LogMemory("[detail] RenderMeta done");
        }

        private static List<(VideoEpisode Episode, double ProgressRatio, bool IsWatched, bool HideSpoiler)>
            ComputeEpisodeStates(List<VideoEpisode> videos, List<WatchProgressItem> progressSnapshot, bool blurUnwatched)
        {
            var byVideoId = new Dictionary<string, WatchProgressItem>(StringComparer.OrdinalIgnoreCase);
            var byNumber = new Dictionary<string, WatchProgressItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in progressSnapshot)
            {
                if (p == null) continue;
                if (!string.IsNullOrWhiteSpace(p.VideoId) && !byVideoId.ContainsKey(p.VideoId))
                    byVideoId[p.VideoId] = p;
                if (p.Season.HasValue && p.Episode.HasValue)
                {
                    string numKey = $"{p.Season.Value}|{p.Episode.Value}";
                    if (!byNumber.ContainsKey(numKey)) byNumber[numKey] = p;
                }
            }

            var states = new List<(VideoEpisode, double, bool, bool)>(videos.Count);
            foreach (var ep in videos)
            {
                if (ep == null) continue;
                WatchProgressItem prog = null;
                if (!string.IsNullOrWhiteSpace(ep.Id))
                    byVideoId.TryGetValue(ep.Id, out prog);
                if (prog == null && ep.Season.HasValue && ep.Episode.HasValue)
                    byNumber.TryGetValue($"{ep.Season.Value}|{ep.Episode.Value}", out prog);

                double ratio = prog?.ProgressRatio ?? 0;
                bool watched = prog?.IsCompleted == true;
                bool spoiler = blurUnwatched && !watched && ratio < 0.05;
                states.Add((ep, ratio, watched, spoiler));
            }
            return states;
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
                        string numKey = $"{p.Season.Value}|{p.Episode.Value}";
                        if (!byNumber.ContainsKey(numKey)) byNumber[numKey] = p;
                    }
                }
            }
            _progressByVideoId = byVideoId;
            _progressByNumber = byNumber;
        }

        private async System.Threading.Tasks.Task FocusEpisodeAfterRender(VideoEpisode episode)
        {
            Services.P2PDiagnostics.Log("[detail] FocusEpisodeAfterRender start");
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                {
                    if (!_isActive || EpisodesList.ItemsSource == null) return;
                    // Don't fight the user if they already moved focus to a hero button.
                    var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement();
                    if (focused == PlayPrimaryButton || focused == LibraryToggleButton || focused == WatchedToggleButton)
                        return;
                    EpisodesList.ScrollIntoView(episode);
                    (EpisodesList.ContainerFromItem(episode) as Control)?.Focus(FocusState.Programmatic);
                });
            }
            catch
            {
            }
        }

        private void UpdateLibraryButton()
        {
            if (_meta == null) return;
            bool saved = SettingsService.Instance.IsInLibrary(_meta.Id, _meta.Type);
            LibraryToggleButton.Content = saved ? "✓ In Library" : "+ Add to Library";
        }

        private bool IsFullyWatched()
        {
            if (_meta == null) return false;
            if (!_meta.IsSeries)
                return SettingsService.Instance.GetProgressForEpisode(_meta.Id, _meta.Id)?.IsCompleted == true;

            var episodes = _meta.Videos.Where(v => (v.Season ?? 0) > 0).ToList();
            if (episodes.Count == 0) episodes = _meta.Videos;
            if (episodes.Count == 0) return false;
            return episodes.All(e => SettingsService.Instance.GetProgressForEpisode(_meta.Id, e.Id)?.IsCompleted == true);
        }

        private void UpdateWatchedButton()
        {
            if (_meta == null) return;
            WatchedToggleButton.Content = IsFullyWatched() ? "✓ Watched" : "Mark as Watched";
        }

        private async void WatchedToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_meta == null) return;
            bool currentlyWatched = IsFullyWatched();
            await SettingsService.Instance.SetContentWatchedAsync(_meta, !currentlyWatched);
            if (!_isActive) return;
            RefreshEpisodeProgress();
        }

        private void RefreshEpisodeProgress()
        {
            if (_meta == null) return;
            RebuildProgressLookup(_meta.Id);
            bool blurUnwatched = SettingsService.Instance.Settings.BlurUnwatchedEpisodes;
            foreach (var ep in _meta.Videos)
            {
                var prog = GetEpisodeProgress(ep);
                ep.ProgressRatio = prog?.ProgressRatio ?? 0;
                ep.IsWatched = prog?.IsCompleted == true;
                ep.HideThumbnailAsSpoiler = blurUnwatched && !ep.IsWatched && ep.ProgressRatio < 0.05;
            }

            if (_seasonGroups.Count > 0)
            {
                int idx = SeasonsList.SelectedIndex;
                if (idx < 0 || idx >= _seasonGroups.Count) idx = 0;
                bool restoreWatchedFocus = ReferenceEquals(Windows.UI.Xaml.Input.FocusManager.GetFocusedElement(), WatchedToggleButton);
                EpisodesList.ItemsSource = _seasonGroups[idx].ToList();
                if (restoreWatchedFocus)
                {
                    _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                    {
                        try
                        {
                            if (_isActive) WatchedToggleButton.Focus(FocusState.Programmatic);
                        }
                        catch { }
                    });
                }
            }
            PlayPrimaryButton.Content = GetPrimaryPlayLabel();
            UpdateNextUpText();
            UpdateWatchedButton();
        }

        private void UpdateNextUpText()
        {
            if (NextUpText == null) return;
            if (_meta == null || !_meta.IsSeries)
            {
                NextUpText.Visibility = Visibility.Collapsed;
                return;
            }
            var primary = GetPrimaryEpisode();
            if (primary == null)
            {
                NextUpText.Visibility = Visibility.Collapsed;
                return;
            }
            var prog = GetEpisodeProgress(primary);
            string line;
            if (prog != null && !prog.IsCompleted && prog.PositionMs > 5000)
            {
                line = $"Resume {primary.CodeLabel} · {primary.Title}";
            }
            else
            {
                line = $"Next Up: {primary.CodeLabel} · {primary.Title}";
                if (primary.IsUpcoming && !string.IsNullOrWhiteSpace(primary.AirDateCompactLabel))
                    line += " · " + primary.AirDateCompactLabel;
            }
            NextUpText.Text = line;
            NextUpText.Visibility = Visibility.Visible;
        }

        private async void LibraryToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_meta == null) return;
            await SettingsService.Instance.ToggleLibraryAsync(new SavedLibraryItem
            {
                Id = _meta.Id,
                Type = _meta.Type,
                Name = _meta.Name,
                Poster = _meta.Poster,
                Background = _meta.Background,
                ReleaseInfo = _meta.ReleaseInfo,
                ImdbRating = _meta.ImdbRating,
                AddonBaseUrl = _meta.AddonBaseUrl,
                Status = GetInitialLibraryStatus()
            });
            if (!_isActive) return;
            UpdateLibraryButton();
        }

        private string GetInitialLibraryStatus()
        {
            if (_meta == null) return LibraryStatus.Watchlist;

            if (!_meta.IsSeries)
            {
                var prog = SettingsService.Instance.GetProgressForEpisode(_meta.Id, _meta.Id);
                if (prog == null) return LibraryStatus.Watchlist;
                if (prog.IsCompleted) return LibraryStatus.Completed;
                return prog.PositionMs > 0 ? LibraryStatus.Watching : LibraryStatus.Watchlist;
            }

            var episodes = _meta.Videos.Where(v => (v.Season ?? 0) > 0).ToList();
            if (episodes.Count == 0) episodes = _meta.Videos;
            if (episodes.Count == 0) return LibraryStatus.Watchlist;

            bool anyProgress = false;
            bool allCompleted = true;
            foreach (var ep in episodes)
            {
                var prog = GetEpisodeProgress(ep);
                if (prog == null) { allCompleted = false; continue; }
                if (prog.PositionMs > 0 || prog.IsCompleted) anyProgress = true;
                if (!prog.IsCompleted) allCompleted = false;
            }
            if (allCompleted) return LibraryStatus.Completed;
            return anyProgress ? LibraryStatus.Watching : LibraryStatus.Watchlist;
        }

        private void SeasonsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int idx = SeasonsList.SelectedIndex;
            if (idx < 0 || idx >= _seasonGroups.Count) return;

            // Switching EpisodesList.ItemsSource rebuilds the outer ListView, which
            // drops focus from the season selector (jumping to the Back button) and
            // scrolls the page to the top. Remember both and restore after layout.
            var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
            bool focusInSeasons = focused != null && IsDescendantOf(focused, SeasonsList);
            var sv = FindScrollViewer(EpisodesList);
            double? offset = sv != null ? sv.VerticalOffset : (double?)null;

            EpisodesList.ItemsSource = _seasonGroups[idx].ToList();
            Services.P2PDiagnostics.Log(
                $"[detail] season selected idx={idx} focusInSeasons={focusInSeasons} offset={(offset.HasValue ? offset.Value.ToString("F0") : "n/a")}");

            if (!focusInSeasons && !(offset.HasValue && offset.Value > 0)) return;

            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                try
                {
                    if (!_isActive) return;
                    if (focusInSeasons)
                    {
                        if (idx < SeasonsList.Items.Count)
                            SeasonsList.ScrollIntoView(SeasonsList.Items[idx]);
                        SeasonsList.UpdateLayout();
                        var container = SeasonsList.ContainerFromIndex(idx) as Control;
                        if (container == null)
                        {
                            SeasonsList.UpdateLayout();
                            container = SeasonsList.ContainerFromIndex(idx) as Control;
                        }
                        if (container != null)
                        {
                            container.Focus(FocusState.Programmatic);
                        }
                        else
                        {
                            SeasonsList.Focus(FocusState.Programmatic);
                        }
                        Services.P2PDiagnostics.Log($"[detail] season focus restored container={container != null} idx={idx}");
                    }
                    if (offset.HasValue && offset.Value > 0)
                    {
                        var scroll = FindScrollViewer(EpisodesList) ?? sv;
                        scroll?.ChangeView(null, offset.Value, null, true);
                    }
                }
                catch { }
            });
        }

        private static bool IsDescendantOf(DependencyObject child, DependencyObject ancestor)
        {
            while (child != null)
            {
                if (ReferenceEquals(child, ancestor)) return true;
                child = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(child);
            }
            return false;
        }

        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;
            if (root is ScrollViewer sv) return sv;
            int count = Windows.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindScrollViewer(Windows.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private WatchProgressItem GetEpisodeProgress(VideoEpisode ep)
        {
            if (ep == null || _meta == null) return null;
            if (!string.IsNullOrWhiteSpace(ep.Id) && _progressByVideoId.TryGetValue(ep.Id, out var byId))
                return byId;
            // Synced progress from another device/addon may key episodes by
            // season/episode numbers rather than this addon's episode ids.
            if (ep.Season.HasValue && ep.Episode.HasValue &&
                _progressByNumber.TryGetValue($"{ep.Season.Value}|{ep.Episode.Value}", out var byNumber))
                return byNumber;
            return null;
        }

        /// <summary>
        /// The episode the primary Play button should launch: the most recently
        /// partially watched episode if one exists, else the episode after the
        /// most recently completed one (continue where the viewer left off,
        /// even if earlier episodes are unwatched), else the first episode
        /// that hasn't been completed, else the first episode (rewatch).
        /// </summary>
        private VideoEpisode GetPrimaryEpisode()
        {
            if (_meta == null || _seasonGroups.Count == 0) return null;
            var ordered = _seasonGroups.SelectMany(g => g).ToList();
            if (ordered.Count == 0) return null;

            var entries = new List<(VideoEpisode Ep, WatchProgressItem Prog, int Index)>();
            for (int i = 0; i < ordered.Count; i++)
            {
                var prog = GetEpisodeProgress(ordered[i]);
                if (prog != null) entries.Add((ordered[i], prog, i));
            }

            // A partial episode is superseded by a newer completion at the same or a
            // further episode (e.g. E3 left in progress, then E5 finished -> Next Up E6).
            VideoEpisode bestPartial = null;
            DateTimeOffset bestPartialTime = DateTimeOffset.MinValue;
            int bestPartialIndex = -1;
            foreach (var entry in entries)
            {
                var prog = entry.Prog;
                if (prog.IsCompleted || prog.PositionMs <= 5000) continue;
                bool superseded = false;
                foreach (var seed in entries)
                {
                    if (!seed.Prog.IsCompleted) continue;
                    if (seed.Prog.LastWatchedUtc <= prog.LastWatchedUtc) continue;
                    if (seed.Index >= entry.Index)
                    {
                        superseded = true;
                        break;
                    }
                }
                if (superseded) continue;
                if (prog.LastWatchedUtc > bestPartialTime ||
                    (prog.LastWatchedUtc == bestPartialTime && entry.Index > bestPartialIndex))
                {
                    bestPartial = entry.Ep;
                    bestPartialTime = prog.LastWatchedUtc;
                    bestPartialIndex = entry.Index;
                }
            }
            if (bestPartial != null) return bestPartial;

            VideoEpisode mostRecentCompleted = null;
            DateTimeOffset mostRecentCompletedTime = DateTimeOffset.MinValue;
            int mostRecentCompletedIndex = -1;
            foreach (var entry in entries)
            {
                if (!entry.Prog.IsCompleted) continue;
                if (entry.Prog.LastWatchedUtc > mostRecentCompletedTime)
                {
                    mostRecentCompleted = entry.Ep;
                    mostRecentCompletedTime = entry.Prog.LastWatchedUtc;
                    mostRecentCompletedIndex = entry.Index;
                }
            }
            if (mostRecentCompleted != null && mostRecentCompletedIndex + 1 < ordered.Count)
                return ordered[mostRecentCompletedIndex + 1];

            foreach (var ep in ordered)
            {
                var prog = GetEpisodeProgress(ep);
                if (prog == null || !prog.IsCompleted) return ep;
            }
            return ordered[0];
        }

        private void EpisodesList_KeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.GamepadDPadUp &&
                e.Key != Windows.System.VirtualKey.GamepadLeftThumbstickUp &&
                e.Key != Windows.System.VirtualKey.Up)
                return;
            if (EpisodesList.Items.Count == 0 || SeasonsList.Items.Count == 0) return;

            var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
            DependencyObject node = focused;
            while (node != null && !(node is ListViewItem))
                node = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
            var first = EpisodesList.ContainerFromIndex(0);
            if (node == null || first == null || !ReferenceEquals(node, first)) return;

            int idx = SeasonsList.SelectedIndex;
            if (idx < 0 || idx >= SeasonsList.Items.Count) idx = 0;
            SeasonsList.UpdateLayout();
            var target = SeasonsList.ContainerFromIndex(idx) as Control;
            if (target == null)
            {
                SeasonsList.ScrollIntoView(SeasonsList.Items[idx]);
                SeasonsList.UpdateLayout();
                target = SeasonsList.ContainerFromIndex(idx) as Control;
            }
            if (target != null)
            {
                target.Focus(FocusState.Programmatic);
                e.Handled = true;
            }
        }

        private string GetPrimaryPlayLabel()
        {
            if (_meta == null) return "▶  Play";
            if (!_meta.IsSeries)
            {
                var movieProgress = SettingsService.Instance.GetProgressForEpisode(_meta.Id, _meta.Id);
                if (movieProgress != null && !movieProgress.IsCompleted && movieProgress.PositionMs > 5000)
                    return "▶  Resume";
                return "▶  Play";
            }

            var primary = GetPrimaryEpisode();
            if (primary == null) return "▶  Play First / Next Episode";
            var prog = SettingsService.Instance.GetProgressForEpisode(_meta.Id, primary.Id);
            string code = primary.Season.HasValue && primary.Episode.HasValue
                ? $"S{primary.Season.Value:D2}E{primary.Episode.Value:D2}"
                : null;
            if (prog != null && !prog.IsCompleted && prog.PositionMs > 5000)
                return code != null ? $"▶  Resume {code}" : "▶  Resume Episode";
            var first = _seasonGroups.SelectMany(g => g).FirstOrDefault();
            bool isFirst = first != null && first.Id == primary.Id;
            if (!isFirst) return code != null ? $"▶  Play Next ({code})" : "▶  Play Next Episode";
            return "▶  Play First Episode";
        }

        private void PlayPrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_meta == null) return;

            if (_meta.IsSeries && _seasonGroups.Count > 0)
            {
                var primaryEp = GetPrimaryEpisode();
                if (primaryEp != null)
                {
                    NavigateToStreamsForEpisode(primaryEp);
                    return;
                }
            }

            MainShellPage.Current.NavigateToStreams(new StreamNavigationArgs
            {
                Meta = _meta,
                VideoId = _meta.Id,
                ContentType = _meta.Type,
                Title = _meta.Name
            });
        }

        private void EpisodesList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is VideoEpisode ep)
            {
                NavigateToStreamsForEpisode(ep);
            }
        }

        private void NavigateToStreamsForEpisode(VideoEpisode ep)
        {
            if (_args != null && ep != null) _args.FocusEpisodeId = ep.Id;
            MainShellPage.Current.NavigateToStreams(new StreamNavigationArgs
            {
                Meta = _meta,
                Episode = ep,
                VideoId = ep.Id,
                ContentType = _meta.Type,
                Title = _meta.Name,
                EpisodeTitle = ep.Title,
                Season = ep.Season,
                EpisodeNumber = ep.Episode
            });
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current.GoBack();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            bool wasActive = _isActive;
            _isActive = false;
            Services.P2PDiagnostics.BeginImageLogBurst(10000);
            Services.P2PDiagnostics.Log(
                $"[detail] OnNavigatedFrom mode={e.NavigationMode} wasActive={wasActive} videos={_meta?.Videos?.Count ?? 0} keepVisuals={DiagFlags.KeepDetailVisualsOnLeave}");
            Services.P2PDiagnostics.LogMemory("[detail] leave begin");
            base.OnNavigatedFrom(e);

            if (DiagFlags.KeepDetailVisualsOnLeave)
            {
                Services.P2PDiagnostics.Log("[detail] keep visuals flag active — skipping list/image clear");
                Services.P2PDiagnostics.LogMemory("[detail] leave kept");
                return;
            }

            // Release decoded artwork and list containers before the incoming page
            // realizes its own images (Knightfall/Xbox memory-pressure investigation).
            try
            {
                if (EpisodesList != null) EpisodesList.ItemsSource = null;
                if (SeasonsList != null) SeasonsList.ItemsSource = null;
            }
            catch { }

            ClearImageSource(PosterImage);
            ClearImageSource(BackdropImage);
            _posterUrl = null;
            _backdropUrl = null;
            Helpers.SafeImageSourceConverter.ClearCache();

            _meta = null;
            _seasonGroups = new List<IGrouping<int, VideoEpisode>>();
            _progressByVideoId.Clear();
            _progressByNumber.Clear();

            Services.P2PDiagnostics.LogMemory("[detail] leave cleared");
            Services.P2PDiagnostics.TrimMemoryIfUnderPressure("[detail] leave", includeMedium: true);
            Services.P2PDiagnostics.LogMemory("[detail] leave done");
        }

        private static void ClearImageSource(Image img)
        {
            if (img == null) return;
            try
            {
                if (img.Source is BitmapImage bmp)
                {
                    bmp.UriSource = null;
                }
            }
            catch { }
            try { img.Source = null; } catch { }
        }

        private void SetImage(Image img, string url, bool backdrop)
        {
            if (img == null) return;
            if (DiagFlags.DisableDetailImages)
            {
                img.Source = null;
                if (backdrop) _backdropUrl = null; else _posterUrl = null;
                return;
            }
            string safe = ImageUrlHelper.SanitizeHttpUrl(url);
            string previous = backdrop ? _backdropUrl : _posterUrl;
            if (safe != null && img.Source != null && string.Equals(previous, safe, StringComparison.Ordinal))
            {
                // Preview and RenderMeta often carry the same URL; skip a duplicate download/decode.
                Services.P2PDiagnostics.Log($"[detail] skip duplicate {(backdrop ? "backdrop" : "poster")} {safe}");
                return;
            }
            if (backdrop) _backdropUrl = safe; else _posterUrl = safe;

            if (safe != null && Uri.TryCreate(safe, UriKind.Absolute, out var uri))
            {
                // Poster is displayed in a 220 DIP column; backdrop is full-bleed 1920 physical.
                var bmp = new BitmapImage
                {
                    DecodePixelType = backdrop ? DecodePixelType.Physical : DecodePixelType.Logical,
                    DecodePixelWidth = backdrop ? 1920 : 220
                };
                string tag = backdrop ? "detail-backdrop" : "detail-poster";
                bool logImage = Services.P2PDiagnostics.VerboseImageLog;
                if (logImage)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    // Deliberately log even after the page becomes inactive: late
                    // ImageOpened/ImageFailed callbacks after leaving Detail are
                    // exactly what the Knightfall investigation needs to see.
                    bmp.ImageOpened += (s, e) =>
                    {
                        var b = s as BitmapImage;
                        Services.P2PDiagnostics.LogImageEvent(tag, safe, true, b?.PixelWidth ?? 0, b?.PixelHeight ?? 0, sw.ElapsedMilliseconds, null);
                    };
                    bmp.ImageFailed += (s, e) =>
                    {
                        Services.P2PDiagnostics.LogImageEvent(tag, safe, false, 0, 0, sw.ElapsedMilliseconds, e?.ErrorMessage);
                    };
                }
                bmp.UriSource = uri;
                img.Source = bmp;
            }
            else
            {
                img.Source = null;
            }
        }
    }
}
