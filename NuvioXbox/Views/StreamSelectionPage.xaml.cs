using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.UI.Core;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed partial class StreamSelectionPage : Page
    {
        private StreamNavigationArgs _args;
        private List<StreamItem> _allStreams = new List<StreamItem>();
        private List<AddonStreamsGroup> _groups = new List<AddonStreamsGroup>();
        private CancellationTokenSource _loadCts;
        private bool _suppressFilters;
        private bool _isLoading;
        private bool _focusedStreams;

        public StreamSelectionPage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _args = e.Parameter as StreamNavigationArgs;
            if (_args == null) return;

            TitleText.Text = _args.Title ?? "Select Stream";
            SubtitleText.Text = (_args.Season.HasValue && _args.EpisodeNumber.HasValue)
                ? $"S{_args.Season:D2}E{_args.EpisodeNumber:D2}  •  {_args.EpisodeTitle}"
                : _args.ContentType?.ToUpperInvariant() ?? "STREAM";

            await LoadStreamsAsync(forceRefreshManifests: false);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _loadCts?.Cancel();
            base.OnNavigatedFrom(e);
        }

        private async Task LoadStreamsAsync(bool forceRefreshManifests)
        {
            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
            var token = _loadCts.Token;

            _isLoading = true;
            _focusedStreams = false;
            _groups = new List<AddonStreamsGroup>();
            _allStreams = new List<StreamItem>();

            StatusText.Text = "Querying stream addons...";
            LoadingPanel.Visibility = Visibility.Visible;
            EmptyText.Visibility = Visibility.Collapsed;
            AddonSummaryText.Visibility = Visibility.Collapsed;
            StreamsList.ItemsSource = null;

            _suppressFilters = true;
            AddonFilterCombo.ItemsSource = new List<string> { "All Addons" };
            AddonFilterCombo.SelectedIndex = 0;
            QualityFilterCombo.ItemsSource = new List<string> { "All Qualities", "4K", "1080p", "720p", "480p" };
            QualityFilterCombo.SelectedIndex = 0;
            _suppressFilters = false;

            int totalAddons = SettingsService.Instance.Addons.Count(a => a.Enabled);

            try
            {
                await AddonService.Instance.GetStreamsProgressiveAsync(
                    _args.ContentType,
                    _args.VideoId,
                    group => OnAddonGroupArrived(group, totalAddons, token),
                    forceRefreshManifests,
                    token);

                if (token.IsCancellationRequested) return;
                _isLoading = false;
                ApplyFilters();
                UpdateAddonSummary();
                if (_allStreams.Count > 0 && !_focusedStreams)
                {
                    _focusedStreams = true;
                    StreamsList.Focus(FocusState.Programmatic);
                }
                else if (_allStreams.Count == 0)
                {
                    AddonFilterCombo.Focus(FocusState.Programmatic);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    _isLoading = false;
                    EmptyText.Text = $"Failed to load streams: {ex.Message}";
                    EmptyText.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    _isLoading = false;
                    LoadingPanel.Visibility = Visibility.Collapsed;
                }
            }
        }

        private async void OnAddonGroupArrived(AddonStreamsGroup group, int totalAddons, CancellationToken token)
        {
            if (token.IsCancellationRequested) return;
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (token.IsCancellationRequested) return;
                    _groups.Add(group);

                    if (group.Streams.Count > 0)
                    {
                        _allStreams.AddRange(group.Streams);
                        _allStreams = _allStreams
                            .OrderByDescending(s => !string.IsNullOrWhiteSpace(s.PlayableHttpUrl))
                            .ThenByDescending(s => s.QualityRank)
                            .ToList();

                        string prevAddon = AddonFilterCombo.SelectedItem as string;
                        _suppressFilters = true;
                        var addonNames = new List<string> { "All Addons" };
                        addonNames.AddRange(_allStreams.Select(s => s.AddonName).Distinct());
                        AddonFilterCombo.ItemsSource = addonNames;
                        int idx = !string.IsNullOrWhiteSpace(prevAddon) ? addonNames.IndexOf(prevAddon) : 0;
                        AddonFilterCombo.SelectedIndex = idx >= 0 ? idx : 0;
                        _suppressFilters = false;

                        ApplyFilters();

                        if (!_focusedStreams)
                        {
                            _focusedStreams = true;
                            StreamsList.Focus(FocusState.Programmatic);
                        }
                    }

                    int remaining = Math.Max(0, totalAddons - _groups.Count);
                    if (remaining > 0)
                    {
                        StatusText.Text = _allStreams.Count > 0
                            ? $"Found {_allStreams.Count} stream(s) • checking {remaining} more addon(s)..."
                            : $"Querying stream addons ({_groups.Count}/{totalAddons})...";
                    }
                    UpdateAddonSummary();
                });
            }
            catch
            {
            }
        }

        private void ApplyFilters()
        {
            string addonFilter = AddonFilterCombo.SelectedItem as string;
            string qualityFilter = QualityFilterCombo.SelectedItem as string;

            var filtered = _allStreams.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(addonFilter) && addonFilter != "All Addons")
            {
                filtered = filtered.Where(s => s.AddonName == addonFilter);
            }
            if (!string.IsNullOrWhiteSpace(qualityFilter) && qualityFilter != "All Qualities")
            {
                filtered = filtered.Where(s => s.QualityTag == qualityFilter);
            }

            var list = filtered.ToList();
            StreamsList.ItemsSource = list;
            bool showEmpty = list.Count == 0 && (!_isLoading || _allStreams.Count > 0);
            EmptyText.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
            if (showEmpty && _allStreams.Count == 0)
            {
                var lines = new List<string>
                {
                    $"No streams for {_args.ContentType} / {_args.VideoId}. Per-addon results:"
                };
                foreach (var group in _groups)
                {
                    lines.Add($"- {group.AddonName}: {group.ErrorMessage ?? "no streams"}");
                }
                if (_groups.Count == 0)
                {
                    lines.Add("- No enabled addons found. Add a stream addon under Addons.");
                }
                EmptyText.Text = string.Join("\n", lines);
            }
        }

        private void UpdateAddonSummary()
        {
            if (_groups == null || _groups.Count == 0 || _allStreams.Count == 0)
            {
                AddonSummaryText.Visibility = Visibility.Collapsed;
                return;
            }

            var parts = _groups.Select(g =>
                g.Streams.Count > 0
                    ? $"{g.AddonName}: {g.Streams.Count} stream(s)"
                    : $"{g.AddonName}: {g.ErrorMessage ?? "0 streams"}");
            AddonSummaryText.Text = string.Join("  •  ", parts);
            AddonSummaryText.Visibility = Visibility.Visible;
        }

        private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressFilters) return;
            ApplyFilters();
        }

        private async void Reload_Click(object sender, RoutedEventArgs e)
        {
            await LoadStreamsAsync(forceRefreshManifests: true);
        }

        private async void StreamsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (!(e.ClickedItem is StreamItem stream)) return;

            try
            {
                string resolvedUrl = stream.PlayableHttpUrl;
                if (string.IsNullOrWhiteSpace(resolvedUrl) && stream.NeedsDebridResolve)
                {
                    if (!DebridService.Instance.HasAnyProviderConfigured())
                    {
                        var dlg = new MessageDialog(
                            "This stream is a torrent/magnet source. Configure a Real-Debrid, TorBox, or Premiumize API key in Settings to play it on Xbox.",
                            "Debrid Required");
                        await dlg.ShowAsync();
                        return;
                    }

                    ResolvingText.Text = "Resolving stream with your Debrid provider...";
                    ResolvingOverlay.Visibility = Visibility.Visible;
                    try
                    {
                        resolvedUrl = await DebridService.Instance.ResolveStreamToUrlAsync(stream);
                    }
                    finally
                    {
                        ResolvingOverlay.Visibility = Visibility.Collapsed;
                    }

                    if (string.IsNullOrWhiteSpace(resolvedUrl))
                    {
                        var dlg = new MessageDialog("Could not resolve this torrent via your configured Debrid provider (it may not be cached).", "Resolve Failed");
                        await dlg.ShowAsync();
                        return;
                    }
                }

                if (string.IsNullOrWhiteSpace(resolvedUrl))
                {
                    var dlg = new MessageDialog("This stream does not contain a direct HTTP or resolvable URL.", "Unsupported Stream");
                    await dlg.ShowAsync();
                    return;
                }

                long startPos = 0;
                if (_args.Meta != null)
                {
                    var prev = SettingsService.Instance.GetProgressForEpisode(_args.Meta.Id, _args.VideoId);
                    if (prev != null && !prev.IsCompleted)
                    {
                        startPos = prev.PositionMs;
                    }
                }

                MainShellPage.Current.NavigateToPlayer(new PlayerNavigationArgs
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
                ResolvingOverlay.Visibility = Visibility.Collapsed;
                var root = ex;
                while (root.InnerException != null) root = root.InnerException;
                await new MessageDialog($"Could not open stream: {root.Message}", "Playback Error").ShowAsync();
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current.GoBack();
        }
    }
}
