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
            if (_args == null) return;

            if (_args.Preview != null)
            {
                ApplyPreview(_args.Preview);
            }

            await LoadMetaAsync();
        }

        private void ApplyPreview(MetaPreview preview)
        {
            TitleText.Text = preview.Name;
            DescriptionText.Text = preview.Description ?? string.Empty;
            SetImage(PosterImage, preview.Poster);
            SetImage(BackdropImage, preview.DisplayBackdrop);
        }

        private async Task LoadMetaAsync()
        {
            DetailLoading.IsActive = true;
            DetailLoading.Visibility = Visibility.Visible;
            try
            {
                _meta = await AddonService.Instance.GetMetaAsync(_args.Type, _args.Id, _args.AddonBaseUrl);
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
            TitleText.Text = meta.Name;
            DescriptionText.Text = meta.Description ?? string.Empty;
            SetImage(PosterImage, meta.Poster);
            SetImage(BackdropImage, meta.DisplayBackdrop);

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

            UpdateLibraryButton();
            UpdateWatchedButton();

            if (meta.IsSeries && meta.Videos.Count > 0)
            {
                bool blurUnwatched = SettingsService.Instance.Settings.BlurUnwatchedEpisodes;
                foreach (var ep in meta.Videos)
                {
                    var prog = SettingsService.Instance.GetProgressForEpisode(meta.Id, ep.Id);
                    if (prog != null)
                    {
                        ep.ProgressRatio = prog.ProgressRatio;
                        ep.IsWatched = prog.IsCompleted;
                    }
                    ep.HideThumbnailAsSpoiler = blurUnwatched && !ep.IsWatched && ep.ProgressRatio < 0.05;
                }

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
                if (_seasonGroups.Count > 0)
                {
                    SeasonsList.SelectedIndex = 0;
                    EpisodesList.ItemsSource = _seasonGroups[0].ToList();
                }
                EpisodesSection.Visibility = Visibility.Visible;
                PlayPrimaryButton.Content = "▶  Play First / Next Episode";
            }
            else
            {
                EpisodesSection.Visibility = Visibility.Collapsed;
                PlayPrimaryButton.Content = "▶  Choose Stream";
            }

            PlayPrimaryButton.Focus(FocusState.Programmatic);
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
                var prog = SettingsService.Instance.GetProgressForEpisode(_meta.Id, ep.Id);
                ep.ProgressRatio = prog?.ProgressRatio ?? 0;
                ep.IsWatched = prog?.IsCompleted == true;
                ep.HideThumbnailAsSpoiler = blurUnwatched && !ep.IsWatched && ep.ProgressRatio < 0.05;
            }

            if (_seasonGroups.Count > 0)
            {
                int idx = SeasonsList.SelectedIndex;
                if (idx < 0 || idx >= _seasonGroups.Count) idx = 0;
                EpisodesList.ItemsSource = _seasonGroups[idx].ToList();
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
                var prog = SettingsService.Instance.GetProgressForEpisode(_meta.Id, ep.Id);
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

        private void PlayPrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_meta == null) return;

            if (_meta.IsSeries && _seasonGroups.Count > 0)
            {
                var firstEp = _seasonGroups.SelectMany(g => g).FirstOrDefault();
                if (firstEp != null)
                {
                    NavigateToStreamsForEpisode(firstEp);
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

        private static void SetImage(Image img, string url)
        {
            string safe = ImageUrlHelper.SanitizeHttpUrl(url);
            if (safe != null && Uri.TryCreate(safe, UriKind.Absolute, out var uri))
            {
                img.Source = new BitmapImage(uri);
            }
            else
            {
                img.Source = null;
            }
        }
    }
}
