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

        public DetailPage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _args = e.Parameter as DetailNavigationArgs;
            Services.P2PDiagnostics.Log(
                $"[detail] navigatedTo id={_args?.Id} type={_args?.Type} focusEp={_args?.FocusEpisodeId} preview={_args?.Preview != null}");
            if (_args == null) return;

            if (_args.Preview != null)
            {
                ApplyPreview(_args.Preview);
            }

            await LoadMetaAsync();
            Services.P2PDiagnostics.Log("[detail] LoadMetaAsync returned");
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
            // Delay the loading ring ~300 ms: cached/fast metas open without a flash.
            var fetchTask = AddonService.Instance.GetMetaAsync(_args.Type, _args.Id, _args.AddonBaseUrl);
            try
            {
                var completed = await Task.WhenAny(fetchTask, Task.Delay(300));
                if (completed != fetchTask)
                {
                    DetailLoading.IsActive = true;
                    DetailLoading.Visibility = Visibility.Visible;
                }
                _meta = await fetchTask;
                Services.P2PDiagnostics.Log(
                    $"[detail] meta fetch done null={_meta == null} videos={_meta?.Videos?.Count}");
                if (_meta == null && _args.Preview != null)
                {
                    _meta = new Meta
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

                if (_meta != null)
                {
                    RenderMeta(_meta);
                }
            }
            finally
            {
                DetailLoading.IsActive = false;
                DetailLoading.Visibility = Visibility.Collapsed;
            }
        }

        private void RenderMeta(Meta meta)
        {
            Services.P2PDiagnostics.Log("[detail] RenderMeta start");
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
            UpdateLibraryButton();
            Services.P2PDiagnostics.Log("[detail] RenderMeta library button updated");
            UpdateWatchedButton();
            Services.P2PDiagnostics.Log("[detail] RenderMeta watched button updated");

            VideoEpisode focusEpisode = null;
            if (meta.IsSeries && meta.Videos.Count > 0)
            {
                bool blurUnwatched = SettingsService.Instance.Settings.BlurUnwatchedEpisodes;
                foreach (var ep in meta.Videos)
                {
                    Services.P2PDiagnostics.Log($"[detail] RenderMeta ep start id={ep.Id}");
                    var prog = GetEpisodeProgress(ep);
                    Services.P2PDiagnostics.Log(
                        $"[detail] RenderMeta ep prog id={ep.Id} found={prog != null} pos={prog?.PositionMs} dur={prog?.DurationMs} s={prog?.Season} e={prog?.Episode}");
                    if (prog != null)
                    {
                        ep.ProgressRatio = prog.ProgressRatio;
                        Services.P2PDiagnostics.Log("[detail] RenderMeta ep ratio set");
                        ep.IsWatched = prog.IsCompleted;
                        Services.P2PDiagnostics.Log("[detail] RenderMeta ep watched set");
                    }
                    ep.HideThumbnailAsSpoiler = blurUnwatched && !ep.IsWatched && ep.ProgressRatio < 0.05;
                    Services.P2PDiagnostics.Log("[detail] RenderMeta ep spoiler set");
                }
                Services.P2PDiagnostics.Log("[detail] episode progress applied");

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
                EpisodesSection.Visibility = Visibility.Visible;
                PlayPrimaryButton.Content = GetPrimaryPlayLabel();
            }
            else
            {
                EpisodesSection.Visibility = Visibility.Collapsed;
                PlayPrimaryButton.Content = "▶  Play";
            }

            if (focusEpisode != null)
            {
                _ = FocusEpisodeAfterRender(focusEpisode);
            }
            else
            {
                PlayPrimaryButton.Focus(FocusState.Programmatic);
            }
        }

        private async System.Threading.Tasks.Task FocusEpisodeAfterRender(VideoEpisode episode)
        {
            Services.P2PDiagnostics.Log("[detail] FocusEpisodeAfterRender start");
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                {
                    if (EpisodesList.ItemsSource == null) return;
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
            RefreshEpisodeProgress();
        }

        private void RefreshEpisodeProgress()
        {
            if (_meta == null) return;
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
                EpisodesList.ItemsSource = _seasonGroups[idx].ToList();
                PlayPrimaryButton.Content = GetPrimaryPlayLabel();
            }
            UpdateWatchedButton();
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
            if (idx >= 0 && idx < _seasonGroups.Count)
            {
                EpisodesList.ItemsSource = _seasonGroups[idx].ToList();
            }
        }

        private WatchProgressItem GetEpisodeProgress(VideoEpisode ep)
        {
            if (ep == null || _meta == null) return null;
            var byId = SettingsService.Instance.GetProgressForEpisode(_meta.Id, ep.Id);
            if (byId != null) return byId;
            // Synced progress from another device/addon may key episodes by
            // season/episode numbers rather than this addon's episode ids.
            if (ep.Season.HasValue && ep.Episode.HasValue)
                return SettingsService.Instance.GetProgressForEpisodeByNumber(
                    _meta.Id, ep.Season.Value, ep.Episode.Value);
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

            VideoEpisode bestPartial = null;
            DateTimeOffset bestPartialTime = DateTimeOffset.MinValue;
            VideoEpisode mostRecentCompleted = null;
            DateTimeOffset mostRecentCompletedTime = DateTimeOffset.MinValue;
            foreach (var ep in ordered)
            {
                var prog = GetEpisodeProgress(ep);
                if (prog == null) continue;
                if (!prog.IsCompleted && prog.PositionMs > 5000 &&
                    prog.LastWatchedUtc > bestPartialTime)
                {
                    bestPartial = ep;
                    bestPartialTime = prog.LastWatchedUtc;
                }
                else if (prog.IsCompleted && prog.LastWatchedUtc > mostRecentCompletedTime)
                {
                    mostRecentCompleted = ep;
                    mostRecentCompletedTime = prog.LastWatchedUtc;
                }
            }
            if (bestPartial != null) return bestPartial;

            if (mostRecentCompleted != null)
            {
                int idx = ordered.IndexOf(mostRecentCompleted);
                if (idx >= 0 && idx + 1 < ordered.Count) return ordered[idx + 1];
            }

            foreach (var ep in ordered)
            {
                var prog = GetEpisodeProgress(ep);
                if (prog == null || !prog.IsCompleted) return ep;
            }
            return ordered[0];
        }

        private string GetPrimaryPlayLabel()
        {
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
            base.OnNavigatedFrom(e);

            // Release decoded artwork before the incoming page decodes its
            // own images, avoiding peak-memory overlap during the page swap
            // on Xbox (the OS kills apps that exceed their memory budget).
            if (PosterImage != null) PosterImage.Source = null;
            if (BackdropImage != null) BackdropImage.Source = null;
        }

        private static void SetImage(Image img, string url, bool backdrop)
        {
            string safe = ImageUrlHelper.SanitizeHttpUrl(url);
            if (safe != null && Uri.TryCreate(safe, UriKind.Absolute, out var uri))
            {
                img.Source = new BitmapImage
                {
                    DecodePixelType = backdrop ? DecodePixelType.Physical : DecodePixelType.Logical,
                    DecodePixelWidth = backdrop ? 1920 : 360,
                    UriSource = uri
                };
            }
            else
            {
                img.Source = null;
            }
        }
    }
}
