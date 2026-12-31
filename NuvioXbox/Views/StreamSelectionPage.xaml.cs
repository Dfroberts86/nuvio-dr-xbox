using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.Graphics.Display;
using Windows.Graphics.Display.Core;
using Windows.UI.Core;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed partial class StreamSelectionPage : Page
    {
        private sealed class CachedStreamResult
        {
            public DateTimeOffset CachedAtUtc { get; set; }
            public List<AddonStreamsGroup> Groups { get; set; }
        }

        private static readonly Dictionary<string, CachedStreamResult> _streamCache =
            new Dictionary<string, CachedStreamResult>(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan StreamCacheTtl = TimeSpan.FromMinutes(5);
        private static bool _cacheEventsWired;
        private static StreamItem _pendingFailedStream;
        private static string _pendingFailedVideoId;
        private static string _pendingFailedContentType;
        private static bool _pendingAutoFallback;

        /// <summary>
        /// Called by PlayerPage when a P2P source produces no media data in time.
        /// The next StreamSelectionPage navigation for the same video consumes this
        /// and tries the next stream candidate instead of making the user pick again.
        /// </summary>
        public static void RequestAutoFallbackAfterFailure(StreamItem failed, string videoId, string contentType)
        {
            _pendingFailedStream = failed;
            _pendingFailedVideoId = videoId;
            _pendingFailedContentType = contentType;
            _pendingAutoFallback = true;
        }

        private static string StreamCacheKey(string contentType, string videoId)
            => $"{contentType}|{videoId}";

        public static bool HasCachedStreams(string contentType, string videoId)
        {
            string key = StreamCacheKey(contentType, videoId);
            return _streamCache.TryGetValue(key, out var cached)
                   && (DateTimeOffset.UtcNow - cached.CachedAtUtc) < StreamCacheTtl;
        }

        public static void CacheStreams(string contentType, string videoId, List<AddonStreamsGroup> groups)
        {
            if (groups == null || groups.Count == 0) return;
            string key = StreamCacheKey(contentType, videoId);
            _streamCache[key] = new CachedStreamResult
            {
                CachedAtUtc = DateTimeOffset.UtcNow,
                Groups = groups.ToList()
            };
        }

        private StreamNavigationArgs _args;
        private List<StreamItem> _allStreams = new List<StreamItem>();
        private List<AddonStreamsGroup> _groups = new List<AddonStreamsGroup>();
        private CancellationTokenSource _loadCts;
        private CancellationTokenSource _resolveCts;
        private bool _suppressFilters;
        private bool _isLoading;
        private bool _isResolving;
        private readonly HashSet<string> _fallbackTried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _focusedStreams;
        private bool _allowAutoPlayBest;
        private bool _autoPlayTriggered;
        private bool _filterScheduled;

        private async void ScheduleApplyFilters()
        {
            if (_filterScheduled) return;
            _filterScheduled = true;
            await Task.Delay(200);
            _filterScheduled = false;
            ApplyFilters();
        }
        private int _targetResolutionHeight = 1080;
        private bool _supportsHdr10;
        private bool _supportsDolbyVision;
        private string _targetDisplayLabel = "Direct first, 1080p SDR";
        private string _preferredAddonName;
        private string _preferredBingeGroup;

        public StreamSelectionPage()
        {
            InitializeComponent();
            if (!_cacheEventsWired)
            {
                _cacheEventsWired = true;
                SettingsService.Instance.AddonsChanged += (s, ev) => _streamCache.Clear();
            }
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _args = e.Parameter as StreamNavigationArgs;
            if (_args == null) return;
            _preferredAddonName = _args.PreferredAddonName;
            _preferredBingeGroup = _args.PreferredBingeGroup;

            bool hasPendingFallback = _pendingAutoFallback
                && string.Equals(_pendingFailedVideoId, _args.VideoId, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrEmpty(_pendingFailedContentType)
                    || string.Equals(_pendingFailedContentType, _args.ContentType, StringComparison.OrdinalIgnoreCase));
            StreamItem failedForFallback = null;
            if (hasPendingFallback)
            {
                failedForFallback = _pendingFailedStream;
                _pendingAutoFallback = false;
                _pendingFailedStream = null;
                _pendingFailedVideoId = null;
                _pendingFailedContentType = null;
            }

            _allowAutoPlayBest = !hasPendingFallback
                                 && e.NavigationMode != NavigationMode.Back
                                 && SettingsService.Instance.Settings.AutoPlayBestStream;
            _autoPlayTriggered = false;

            DetectDisplayOutputTarget();
            if (SettingsService.Instance.Settings.EnableP2PTorrentStreaming)
            {
                TorrentStreamingService.Instance.WarmUpEngine();
            }

            TitleText.Text = _args.Title ?? "Select Stream";
            string streamSubtitle = (_args.Season.HasValue && _args.EpisodeNumber.HasValue)
                ? $"S{_args.Season:D2}E{_args.EpisodeNumber:D2}  •  {_args.EpisodeTitle}"
                : _args.ContentType?.ToUpperInvariant() ?? "STREAM";
            if (_args.Episode != null && !string.IsNullOrWhiteSpace(_args.Episode.AirDateCompactLabel))
                streamSubtitle += $"  •  {_args.Episode.AirDateCompactLabel}";
            SubtitleText.Text = streamSubtitle;

            await LoadStreamsAsync(forceRefreshManifests: false);

            if (hasPendingFallback)
            {
                Services.P2PDiagnostics.Log("[streams] player reported no data; trying next stream candidate");
                bool fellBack = failedForFallback != null && await TryFallbackAsync(failedForFallback);
                if (!fellBack)
                {
                    try
                    {
                        var dlg = new MessageDialog(
                            "This stream produced no data in time. Try another source with more seeders, or enable Auto-Fallback Next Stream.",
                            "Stream Unavailable");
                        await dlg.ShowAsync();
                    }
                    catch
                    {
                    }
                }
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _loadCts?.Cancel();
            _resolveCts?.Cancel();
            base.OnNavigatedFrom(e);
            try
            {
                Services.P2PDiagnostics.LogMemory("[streams] leave");
                Services.P2PDiagnostics.TrimMemoryIfUnderPressure("[streams] leave", includeMedium: true);
            }
            catch
            {
            }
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
            QualityFilterCombo.ItemsSource = new List<string> { "All Qualities", "4K", "1440p", "1080p", "720p", "480p" };
            QualityFilterCombo.SelectedIndex = 0;
            _suppressFilters = false;

            string cacheKey = StreamCacheKey(_args.ContentType, _args.VideoId);
            if (!forceRefreshManifests
                && _streamCache.TryGetValue(cacheKey, out var cached)
                && (DateTimeOffset.UtcNow - cached.CachedAtUtc) < StreamCacheTtl)
            {
                _groups = cached.Groups.ToList();
                _allStreams = SortStreamsForDisplay(_groups.SelectMany(g => g.Streams));
                _isLoading = false;
                LoadingPanel.Visibility = Visibility.Collapsed;

                _suppressFilters = true;
                var addonNames = new List<string> { "All Addons" };
                addonNames.AddRange(_allStreams.Select(s => s.AddonName).Distinct());
                AddonFilterCombo.ItemsSource = addonNames;
                AddonFilterCombo.SelectedIndex = 0;
                _suppressFilters = false;

                ApplyFilters();
                UpdateAddonSummary();
                StatusText.Text = _allStreams.Count > 0
                    ? $"{_allStreams.Count} stream(s) (cached) • sorted: {_targetDisplayLabel}"
                    : "No streams found.";

                if (_allowAutoPlayBest && !_autoPlayTriggered)
                {
                    var best = _allStreams.FirstOrDefault(IsAutoPlayable);
                    if (best != null)
                    {
                        _autoPlayTriggered = true;
                        await LaunchStreamAsync(best);
                        return;
                    }
                }

                if (_allStreams.Count > 0)
                {
                    _focusedStreams = true;
                    StreamsList.Focus(FocusState.Programmatic);
                }
                else
                {
                    AddonFilterCombo.Focus(FocusState.Programmatic);
                }
                return;
            }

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
                if (_allStreams.Count > 0)
                {
                    _streamCache[cacheKey] = new CachedStreamResult
                    {
                        CachedAtUtc = DateTimeOffset.UtcNow,
                        Groups = _groups.ToList()
                    };
                    if (SettingsService.Instance.Settings.EnableP2PTorrentStreaming)
                    {
                        TorrentStreamingService.Instance.PrefetchMetadata(_allStreams);
                    }
                }
                ApplyFilters();
                UpdateAddonSummary();
                StatusText.Text = _allStreams.Count > 0
                    ? $"{_allStreams.Count} stream(s) • sorted: {_targetDisplayLabel}"
                    : "No streams found.";

                if (_allowAutoPlayBest && !_autoPlayTriggered)
                {
                    var best = _allStreams.FirstOrDefault(IsAutoPlayable);
                    if (best != null)
                    {
                        _autoPlayTriggered = true;
                        await LaunchStreamAsync(best);
                        return;
                    }
                }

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
                        _allStreams = SortStreamsForDisplay(_allStreams);

                        string prevAddon = AddonFilterCombo.SelectedItem as string;
                        _suppressFilters = true;
                        var addonNames = new List<string> { "All Addons" };
                        addonNames.AddRange(_allStreams.Select(s => s.AddonName).Distinct());
                        AddonFilterCombo.ItemsSource = addonNames;
                        int idx = !string.IsNullOrWhiteSpace(prevAddon) ? addonNames.IndexOf(prevAddon) : 0;
                        AddonFilterCombo.SelectedIndex = idx >= 0 ? idx : 0;
                        _suppressFilters = false;

                        ScheduleApplyFilters();

                        // Start fetching .torrent metadata as soon as a group arrives, so a
                        // stream selected from the first results can skip the slow BEP-9
                        // peer metadata handshake.
                        if (SettingsService.Instance.Settings.EnableP2PTorrentStreaming && group.Streams.Count > 0)
                        {
                            TorrentStreamingService.Instance.PrefetchMetadata(group.Streams);
                        }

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
            int perAddonLimit = Math.Max(0, SettingsService.Instance.Settings.StreamsPerAddonLimit);
            if (perAddonLimit > 0)
            {
                var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var limited = new List<StreamItem>();
                foreach (var stream in list)
                {
                    string key = string.IsNullOrWhiteSpace(stream.AddonName) ? "Unknown" : stream.AddonName;
                    int count;
                    counts.TryGetValue(key, out count);
                    if (count >= perAddonLimit) continue;
                    counts[key] = count + 1;
                    limited.Add(stream);
                }
                list = limited;
            }
            StreamsList.ItemsSource = list;
            bool showEmpty = list.Count == 0 && (!_isLoading || _allStreams.Count > 0);
            EmptyText.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
            if (showEmpty && _allStreams.Count > 0)
            {
                EmptyText.Text = "No streams match the selected filter. Try switching back to All Addons / All Qualities.";
            }
            else if (showEmpty && _allStreams.Count == 0)
            {
                var lines = new List<string>
                {
                    $"No streams for {_args.ContentType} / {_args.VideoId}. Per-addon results:"
                };
                var relevantGroups = _groups.Where(g => !g.IsSkippedNonStream).ToList();
                foreach (var group in relevantGroups.Take(5))
                {
                    lines.Add($"- {group.AddonName}: {group.ErrorMessage ?? "no streams"}");
                }
                if (relevantGroups.Count > 5)
                    lines.Add($"- ... and {relevantGroups.Count - 5} more addon(s)");
                if (relevantGroups.Count == 0)
                {
                    lines.Add("- No stream addons found. Add a stream addon under Addons.");
                }
                EmptyText.Text = string.Join("\n", lines);
            }
        }

        private void UpdateAddonSummary()
        {
            // Metadata/subtitle-only addons are intentionally skipped; do not show
            // their "no stream resource" notes as errors in the stream summary.
            var relevantGroups = _groups == null
                ? new List<AddonStreamsGroup>()
                : _groups.Where(g => !g.IsSkippedNonStream).ToList();
            if (relevantGroups.Count == 0 || _allStreams.Count == 0)
            {
                AddonSummaryText.Visibility = Visibility.Collapsed;
                return;
            }

            // Keep the summary compact: profiles with 100+ stream addons used to
            // produce a huge wrapped wall of text that pushed the stream list off
            // screen. Show the top contributors + failure counts only.
            var streamingGroups = relevantGroups
                .Where(g => g.Streams != null && g.Streams.Count > 0)
                .OrderByDescending(g => g.Streams.Count)
                .ToList();
            var failedGroups = relevantGroups
                .Where(g => g.Streams == null || g.Streams.Count == 0)
                .ToList();

            var parts = streamingGroups.Take(3)
                .Select(g => $"{g.AddonName}: {g.Streams.Count} stream(s)")
                .ToList();
            if (streamingGroups.Count > 3)
                parts.Add($"+{streamingGroups.Count - 3} more addon(s)");
            int errorCount = failedGroups.Count(g => !string.IsNullOrWhiteSpace(g.ErrorMessage));
            if (failedGroups.Count > 0)
            {
                parts.Add(errorCount > 0
                    ? $"{failedGroups.Count} addon(s) had no streams ({errorCount} errored/timed out)"
                    : $"{failedGroups.Count} addon(s) had no streams");
            }

            AddonSummaryText.Text = $"Sorted: {_targetDisplayLabel}  •  " + string.Join("  •  ", parts);
            AddonSummaryText.Visibility = Visibility.Visible;
        }

        private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressFilters) return;
            ApplyFilters();
        }

        private async void Reload_Click(object sender, RoutedEventArgs e)
        {
            _allowAutoPlayBest = false;
            await LoadStreamsAsync(forceRefreshManifests: true);
        }

        private async void StreamsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (!(e.ClickedItem is StreamItem stream)) return;
            await LaunchStreamAsync(stream);
        }

        private static string StreamCandidateKey(StreamItem s)
        {
            if (s == null) return string.Empty;
            if (!string.IsNullOrWhiteSpace(s.PlayableHttpUrl)) return "url|" + s.PlayableHttpUrl;
            if (!string.IsNullOrWhiteSpace(s.EffectiveInfoHash)) return $"hash|{s.EffectiveInfoHash}|{s.EffectiveFileIdx}";
            return "url|" + (s.Url ?? s.ExternalUrl ?? string.Empty);
        }

        private bool IsAutoPlayable(StreamItem s)
        {
            if (s == null) return false;
            if (!string.IsNullOrWhiteSpace(s.PlayableHttpUrl)) return true;
            // Torrent/magnet streams have no direct URL but are playable via
            // a configured debrid provider or built-in P2P.
            return s.NeedsDebridResolve
                && (DebridService.Instance.HasAnyProviderConfigured()
                    || SettingsService.Instance.Settings.EnableP2PTorrentStreaming);
        }

        private async Task<bool> TryFallbackAsync(StreamItem failed)
        {
            if (!SettingsService.Instance.Settings.AutoFallbackNextStream || failed == null) return false;
            _fallbackTried.Add(StreamCandidateKey(failed));
            int idx = _allStreams.FindIndex(s => ReferenceEquals(s, failed));
            for (int i = idx + 1; i < _allStreams.Count; i++)
            {
                var candidate = _allStreams[i];
                string key = StreamCandidateKey(candidate);
                if (string.IsNullOrWhiteSpace(key) || !_fallbackTried.Add(key)) continue;
                _isResolving = false;
                await LaunchStreamAsync(candidate, isFallback: true);
                _isResolving = true;
                return true;
            }
            return false;
        }

        private async Task LaunchStreamAsync(StreamItem stream, bool isFallback = false)
        {
            if (!isFallback) _fallbackTried.Clear();
            if (_isResolving) return;
            try
            {
                Services.P2PDiagnostics.Log(
                    $"[streams] launch addon={stream?.AddonName} seeders={stream?.SeedCount ?? 0} res={stream?.ResolutionHeight ?? 0} direct={!string.IsNullOrWhiteSpace(stream?.PlayableHttpUrl)} fallback={isFallback}");
            }
            catch { }
            _isResolving = true;
            try
            {
                string resolvedUrl = stream.PlayableHttpUrl;
                if (string.IsNullOrWhiteSpace(resolvedUrl) && stream.NeedsDebridResolve)
                {
                    if (DebridService.Instance.HasAnyProviderConfigured())
                    {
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
                    }

                    if (string.IsNullOrWhiteSpace(resolvedUrl) && SettingsService.Instance.Settings.EnableP2PTorrentStreaming)
                    {
                        _resolveCts?.Cancel();
                        _resolveCts = new CancellationTokenSource();
                        var p2pToken = _resolveCts.Token;

                        ResolvingText.Text = "Starting P2P torrent stream...";
                        ResolvingOverlay.Visibility = Visibility.Visible;
                        try
                        {
                            resolvedUrl = await TorrentStreamingService.Instance.StartStreamAsync(
                                stream,
                                status =>
                                {
                                    _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                                    {
                                        ResolvingText.Text = status;
                                    });
                                },
                                p2pToken);
                        }
                        catch (OperationCanceledException) when (p2pToken.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (OperationCanceledException)
                        {
                            if (await TryFallbackAsync(stream)) return;
                            await new MessageDialog(
                                "Timed out waiting for torrent metadata/peers on this source. Try another stream with more seeders.",
                                "P2P Timeout").ShowAsync();
                            return;
                        }
                        finally
                        {
                            ResolvingOverlay.Visibility = Visibility.Collapsed;
                        }
                    }
                    else if (string.IsNullOrWhiteSpace(resolvedUrl) && !DebridService.Instance.HasAnyProviderConfigured())
                    {
                        var dlg = new MessageDialog(
                            "This stream is a torrent/magnet source. Enable Built-In P2P Torrent Streaming or configure a Debrid provider in Settings to play it on Xbox.",
                            "Torrent Source");
                        await dlg.ShowAsync();
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(resolvedUrl))
                    {
                        if (await TryFallbackAsync(stream)) return;
                        string message = "Could not start this torrent stream (no peers/seeds available or not cached on Debrid).";
                        if (!string.IsNullOrWhiteSpace(DebridService.Instance.LastResolveError))
                            message += "\n\nDebrid: " + DebridService.Instance.LastResolveError;
                        var dlg = new MessageDialog(message, "Stream Unavailable");
                        await dlg.ShowAsync();
                        return;
                    }
                }

                if (string.IsNullOrWhiteSpace(resolvedUrl))
                {
                    if (await TryFallbackAsync(stream)) return;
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
                if (await TryFallbackAsync(stream)) return;
                var root = ex;
                while (root.InnerException != null) root = root.InnerException;
                await new MessageDialog($"Could not open stream: {root.Message}", "Playback Error").ShowAsync();
            }
            finally
            {
                _isResolving = false;
            }
        }

        private void DetectDisplayOutputTarget()
        {
            uint rawHeightPx = 0;
            uint rawWidthPx = 0;
            double refreshRate = 0;
            bool supportsHdr10 = false;
            bool supportsDolbyVision = false;
            int supportedModeCount = 0;
            int hdrModeCount = 0;
            int dvModeCount = 0;
            string modeSample = string.Empty;

            try
            {
                var hdmi = HdmiDisplayInformation.GetForCurrentView();
                if (hdmi != null)
                {
                    var currentMode = hdmi.GetCurrentDisplayMode();
                    if (currentMode != null && currentMode.ResolutionHeightInRawPixels > 0)
                    {
                        rawHeightPx = currentMode.ResolutionHeightInRawPixels;
                        rawWidthPx = currentMode.ResolutionWidthInRawPixels;
                        refreshRate = currentMode.RefreshRate;
                    }

                    var supportedModes = hdmi.GetSupportedDisplayModes();
                    if (supportedModes != null && supportedModes.Count > 0)
                    {
                        supportedModeCount = supportedModes.Count;
                        uint targetRawHeight = rawHeightPx;
                        if (targetRawHeight == 0)
                        {
                            targetRawHeight = supportedModes.Max(m => m.ResolutionHeightInRawPixels);
                            rawHeightPx = targetRawHeight;
                        }

                        // Scan every supported mode for HDR capability, not
                        // just modes at the current height: the app UI may
                        // be running at 1080p on a 4K DV/HDR TV, and
                        // restricting to the current height made the display
                        // look SDR/HDR10-only, so 4K SDR streams were
                        // prioritised over DV ones.
                        var sample = new List<string>();
                        foreach (var mode in supportedModes)
                        {
                            if (mode == null)
                                continue;

                            bool modeHdr = mode.Is2086MetadataSupported
                                           || mode.IsSmpte2084Supported
                                           || mode.ColorSpace == HdmiDisplayColorSpace.BT2020;
                            if (mode.IsDolbyVisionLowLatencySupported)
                            {
                                supportsDolbyVision = true;
                                dvModeCount++;
                            }
                            if (modeHdr)
                            {
                                supportsHdr10 = true;
                                hdrModeCount++;
                            }
                            if (sample.Count < 6)
                            {
                                sample.Add($"{mode.ResolutionWidthInRawPixels}x{mode.ResolutionHeightInRawPixels}@{mode.RefreshRate:F0}" +
                                           $"{(modeHdr ? "/HDR" : "/SDR")}{(mode.IsDolbyVisionLowLatencySupported ? "/DV" : "")}/{mode.ColorSpace}");
                            }
                        }
                        modeSample = string.Join(", ", sample);
                    }
                }
            }
            catch (Exception ex)
            {
                try { Services.P2PDiagnostics.LogException("[hdr] display detection failed", ex); } catch { }
            }

            if (rawHeightPx == 0)
            {
                try
                {
                    var di = DisplayInformation.GetForCurrentView();
                    if (di != null && di.ScreenHeightInRawPixels > 0)
                    {
                        rawHeightPx = di.ScreenHeightInRawPixels;
                        rawWidthPx = di.ScreenWidthInRawPixels;
                    }
                }
                catch
                {
                }
            }

            // HDR/DV prioritization only applies when the user allows the
            // player to switch the Xbox display into HDR/DV mode. With the
            // setting off, the display stays SDR, so prefer SDR/HDR10-safe
            // streams instead of pushing a DV-only stream.
            bool hdrSwitchingEnabled = SettingsService.Instance.Settings.AutoSwitchHdmiHdr;
            _targetResolutionHeight = NormalizeResolutionTier(rawHeightPx);
            _supportsDolbyVision = hdrSwitchingEnabled && supportsDolbyVision;
            _supportsHdr10 = hdrSwitchingEnabled && supportsHdr10;

            try
            {
                Services.P2PDiagnostics.Log(
                    $"[hdr] display {rawWidthPx}x{rawHeightPx}@{refreshRate:F0} modes={supportedModeCount} " +
                    $"hdr10Modes={hdrModeCount} dvModes={dvModeCount} supportsHdr10={supportsHdr10} " +
                    $"supportsDv={supportsDolbyVision} switching={hdrSwitchingEnabled} target={_targetResolutionHeight} " +
                    $"sample=[{modeSample}]");
            }
            catch { }

            string resLabel = _targetResolutionHeight == 2160 ? "4K" : $"{_targetResolutionHeight}p";
            string drLabel = _supportsDolbyVision
                ? "Dolby Vision > HDR10 > SDR"
                : "HDR10 > SDR (DV-only last)";
            _targetDisplayLabel = $"Direct first, {resLabel} first, then {drLabel}";
        }

        private static int NormalizeResolutionTier(uint rawHeightPx)
        {
            if (rawHeightPx >= 2000) return 2160;
            if (rawHeightPx >= 1350) return 1440;
            if (rawHeightPx >= 1000) return 1080;
            if (rawHeightPx >= 700) return 720;
            if (rawHeightPx > 0) return 480;
            return 1080;
        }

        private int GetResolutionBucket(int streamHeight)
        {
            if (streamHeight == _targetResolutionHeight) return 0; // Exact match first
            if (streamHeight > 0 && streamHeight < _targetResolutionHeight) return 1; // Lower resolutions next
            if (streamHeight > _targetResolutionHeight) return 2; // Higher-than-output resolutions
            return 3; // Unknown resolution last
        }

        private int GetResolutionTieBreaker(int streamHeight)
        {
            if (streamHeight > 0 && streamHeight < _targetResolutionHeight)
            {
                // Within lower resolutions: highest first (e.g. 720 before 480)
                return -streamHeight;
            }
            if (streamHeight > _targetResolutionHeight)
            {
                // Within higher-than-output resolutions: closest above output first (e.g. 1440 before 2160)
                return streamHeight;
            }
            return 0;
        }

        private int GetDynamicRangePriority(StreamItem s)
        {
            bool hasDv = s.HasDolbyVision;
            bool hasHdr = s.HasHdr10;
            bool isSdr = !hasDv && !hasHdr;

            if (_supportsDolbyVision)
            {
                if (hasDv) return 0;   // Dolby Vision (including DV+HDR hybrids)
                if (hasHdr) return 1;  // HDR10
                return 2;              // SDR
            }

            if (_supportsHdr10)
            {
                if (hasHdr) return 0;  // HDR10 (including DV+HDR hybrids with HDR10 fallback)
                if (isSdr) return 1;   // SDR
                return 2;              // Dolby Vision-only (demoted to avoid purple/green tint)
            }

            // Xbox reports the display as SDR (or HDR flag detection is not
            // available). HDR10 streams still tone-map correctly in SDR mode
            // (MediaPlayer does this automatically), so keep them first;
            // only DV-only is risky because it can render with wrong colors.
            if (hasHdr) return 0;      // HDR10 (including DV+HDR hybrids)
            if (isSdr) return 1;       // SDR
            return 2;                  // Dolby Vision-only
        }

        private List<StreamItem> SortStreamsForDisplay(IEnumerable<StreamItem> streams)
        {
            return streams
                // Direct HTTP streams start immediately and do not depend on
                // P2P peers, so prefer them over torrent/magnet sources.
                .OrderBy(s => string.IsNullOrWhiteSpace(s.PlayableHttpUrl) ? 1 : 0)
                // Match the display resolution next; then prefer the stream
                // with the most seeders (P2P health), then HDR/DV and other
                // tie-breakers within that resolution tier.
                .ThenBy(s => GetResolutionBucket(s.ResolutionHeight))
                .ThenBy(s => GetResolutionTieBreaker(s.ResolutionHeight))
                .ThenByDescending(s => s.SeedCount)
                .ThenBy(s => GetDynamicRangePriority(s))
                .ThenBy(s => string.IsNullOrWhiteSpace(_preferredBingeGroup) ? 1
                    : (string.Equals(s.BehaviorHints?.BingeGroup, _preferredBingeGroup, StringComparison.Ordinal) ? 0 : 1))
                .ThenBy(s => string.IsNullOrWhiteSpace(_preferredAddonName) ? 1
                    : (string.Equals(s.AddonName, _preferredAddonName, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
                .ToList();
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current.GoBack();
        }
    }
}
