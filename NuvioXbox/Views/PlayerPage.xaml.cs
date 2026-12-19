using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LibVLCSharp.Platforms.Windows;
using LibVLCSharp.Shared;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.Graphics.Display.Core;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.System.Display;
using Windows.System.UserProfile;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using VlcMediaPlayer = LibVLCSharp.Shared.MediaPlayer;
using WinMediaPlayer = Windows.Media.Playback.MediaPlayer;

namespace NuvioXbox.Views
{
    public sealed class PlayerTrackChoice
    {
        public string Label { get; set; }
        public int? TrackId { get; set; }
        public string ExternalSubUrl { get; set; }
        public bool IsAudio { get; set; }
        public bool DisableSubtitles { get; set; }
    }

    public sealed partial class PlayerPage : Page
    {
        private PlayerNavigationArgs _args;

        // Native Xbox hardware player
        private WinMediaPlayer _nativePlayer;
        private MediaSource _nativeSource;
        private MediaPlaybackItem _nativeItem;
        private DispatcherTimer _nativeVideoWatchdogTimer;
        private bool _useNativeEngine = true;
        private bool _nativeFallbackTriggered;
        private bool _nativeExternalSubRequested;
        private bool _nativeMediaOpened;
        private bool _nativeTrackHandlersAttached;

        // LibVLC fallback player
        private LibVLC _libVLC;
        private VlcMediaPlayer _mediaPlayer;
        private Media _currentMedia;
        private string[] _swapChainOptions;
        private bool _videoViewReady;

        private DispatcherTimer _progressTimer;
        private DispatcherTimer _osdHideTimer;
        private DispatcherTimer _seekToastTimer;
        private bool _playbackStarted;
        private volatile bool _disposed;
        private bool _updatingSlider;
        private bool _appliedInitialSeek;
        private bool _appliedDefaultTracks;
        private bool _subtitlePreferenceApplied;
        private bool _scrobbledStart;
        private long _lastProgressSaveTickMs;
        private long _lastPointerWakeTickMs;
        private long _lastSkipTickMs;
        private long _resumeOverrideMs;
        private static readonly HttpClient _subHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };

        private int _aspectModeIndex;
        private int _brightnessPercent = 100;
        private long _subtitleDelayMs;
        private bool _upNextShown;
        private bool _upNextDismissed;
        private bool _nextEpisodePreloaded;
        private int _upNextCountdownSeconds;
        private HdmiDisplayMode _originalHdmiMode;
        private bool _hdmiModeSwitched;
        private DisplayRequest _displayRequest;
        private bool _displayRequestActive;
        private string _systemLangVlcArg = "en,eng,english";
        private HashSet<string> _systemLangTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "en", "eng", "english" };
        private readonly HashSet<TimedMetadataTrack> _attachedNativeSubTracks = new HashSet<TimedMetadataTrack>();
        private readonly List<IMediaCue> _activeNativeCues = new List<IMediaCue>();
        private List<NuvioXbox.Models.SubtitleTrack> _externalSubtitles = new List<NuvioXbox.Models.SubtitleTrack>();

        public PlayerPage()
        {
            try
            {
                Core.Initialize();
            }
            catch
            {
                // Will surface cleanly if VLC engine is used and native LibVLC failed to load.
            }
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _disposed = false;
            _playbackStarted = false;
            _appliedInitialSeek = false;
            _appliedDefaultTracks = false;
            _subtitlePreferenceApplied = false;
            _nativeFallbackTriggered = false;
            _nativeExternalSubRequested = false;
            _lastProgressSaveTickMs = 0;
            _resumeOverrideMs = 0;
            _subtitleDelayMs = 0;
            _upNextShown = false;
            _upNextDismissed = false;
            _nextEpisodePreloaded = false;
            _upNextCountdownSeconds = 0;
            _originalHdmiMode = null;
            _hdmiModeSwitched = false;
            ClearNativeSubtitleOverlay();
            DetectSystemLanguagePreference();
            UpNextOverlay.Visibility = Visibility.Collapsed;
            UpdateSubtitleSyncLabel();

            _args = e.Parameter as PlayerNavigationArgs;
            if (_args == null) return;

            _brightnessPercent = SettingsService.Instance.Settings.VideoBrightnessPercent;
            if (_brightnessPercent < 70 || _brightnessPercent > 160) _brightnessPercent = 100;
            UpdateBrightnessButtonLabel();

            var proxyHeaders = _args.Stream?.BehaviorHints?.ProxyHeaders?.Request;
            bool hasProxyHeaders = proxyHeaders != null && proxyHeaders.Any(kv => !string.IsNullOrWhiteSpace(kv.Value));
            bool isLocalP2P = TorrentStreamingService.IsLocalTorrentUrl(_args.StreamUrl);
            string enginePref = SettingsService.Instance.Settings.PlayerEnginePreference ?? "Auto";
            if (string.Equals(enginePref, "VLC", StringComparison.OrdinalIgnoreCase))
            {
                _useNativeEngine = false;
            }
            else if (string.Equals(enginePref, "Native", StringComparison.OrdinalIgnoreCase))
            {
                _useNativeEngine = !hasProxyHeaders;
            }
            else
            {
                // Prefer VLC for local P2P streams because VLC honors a 12-second read-ahead cache,
                // whereas Windows Media Foundation treats 127.0.0.1 as zero-latency and barely buffers.
                _useNativeEngine = !hasProxyHeaders && !isLocalP2P && _brightnessPercent == 100;
            }
            UpdateEngineButtonLabel();
            UpdateFullscreenButtonLabel();

            if (SettingsService.Instance.Settings.AutoSwitchHdmiHdr && _args.Stream != null)
            {
                _ = TryEnableHdmiHdrModeAsync(_args.Stream);
            }

            PlayerTitleText.Text = _args.Title ?? "Playing";
            PlayerSubtitleText.Text = (_args.Season.HasValue && _args.EpisodeNumber.HasValue)
                ? $"S{_args.Season:D2}E{_args.EpisodeNumber:D2} • {_args.EpisodeTitle}"
                : (_args.Stream?.AddonName ?? string.Empty);

            UpdateNextEpisodeButton();
            _ = LoadExternalSubtitlesAsync();

            _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _progressTimer.Tick += ProgressTimer_Tick;
            _progressTimer.Start();

            _osdHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _osdHideTimer.Tick += (s, ev) =>
            {
                _osdHideTimer.Stop();
                if (IsCurrentlyPlaying() && TrackPanel.Visibility == Visibility.Collapsed)
                {
                    HideOsdKeepFocus();
                }
            };

            _seekToastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
            _seekToastTimer.Tick += (s, ev) =>
            {
                _seekToastTimer.Stop();
                SeekToast.Visibility = Visibility.Collapsed;
            };

            _nativeVideoWatchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
            _nativeVideoWatchdogTimer.Tick += (s, ev) =>
            {
                _nativeVideoWatchdogTimer.Stop();
                if (_disposed || !_useNativeEngine || _nativeFallbackTriggered || _nativePlayer == null)
                    return;
                var session = _nativePlayer.PlaybackSession;
                if (session.NaturalVideoWidth == 0 || session.NaturalVideoHeight == 0)
                {
                    TriggerNativeFallback("Video stream unsupported by native player, switching to VLC...");
                }
            };

            Window.Current.CoreWindow.KeyDown += CoreWindow_KeyDown;
            PlayPauseButton.Focus(FocusState.Programmatic);
            TryStartPlayback();
        }

        protected override async void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            Window.Current.CoreWindow.KeyDown -= CoreWindow_KeyDown;
            _disposed = true;
            try
            {
                await SaveProgressAsync(isStopping: true);
            }
            catch
            {
            }
            CleanupPlayer();
            if (TorrentStreamingService.IsLocalTorrentUrl(_args?.StreamUrl))
            {
                await TorrentStreamingService.Instance.StopAsync();
            }
            await RestoreHdmiDisplayModeAsync();
        }

        private void VideoView_Initialized(object sender, InitializedEventArgs e)
        {
            _swapChainOptions = e?.SwapChainOptions ?? Array.Empty<string>();
            _videoViewReady = true;
            if (!_useNativeEngine)
            {
                TryStartPlayback();
            }
        }

        private void TryStartPlayback()
        {
            if (_disposed || _playbackStarted || _args == null)
                return;

            if (string.IsNullOrWhiteSpace(_args.StreamUrl) ||
                !Uri.TryCreate(_args.StreamUrl.Trim(), UriKind.Absolute, out var streamUri) ||
                (streamUri.Scheme != Uri.UriSchemeHttp && streamUri.Scheme != Uri.UriSchemeHttps))
            {
                BufferingPanel.Visibility = Visibility.Visible;
                BufferingText.Text = "Unsupported or invalid stream URL.";
                return;
            }

            if (_useNativeEngine)
            {
                _playbackStarted = true;
                StartNativePlayback(streamUri);
            }
            else
            {
                if (!_videoViewReady)
                {
                    VideoView.Visibility = Visibility.Visible;
                    NativeVideoView.Visibility = Visibility.Collapsed;
                    return;
                }
                _playbackStarted = true;
                StartVlcPlayback(streamUri);
            }
        }

        private void StartNativePlayback(Uri streamUri)
        {
            try
            {
                CleanupVlcOnly();
                CleanupNativeOnly();

                VideoView.Visibility = Visibility.Collapsed;
                NativeVideoView.Visibility = Visibility.Visible;
                BufferingPanel.Visibility = Visibility.Visible;
                BufferingText.Text = "Loading stream (Xbox Hardware Player)...";
                UpdateEngineButtonLabel();
            UpdateFullscreenButtonLabel();

                _nativeSource = MediaSource.CreateFromUri(streamUri);
                _nativeItem = new MediaPlaybackItem(_nativeSource);
                _nativeItem.VideoTracksChanged += (s, ev) => RunOnUiSafe(ValidateNativeTracks);
                _nativeItem.AudioTracksChanged += (s, ev) => RunOnUiSafe(() =>
                {
                    ApplyNativeDefaultTracks();
                    ValidateNativeTracks();
                });
                _nativeItem.TimedMetadataTracksChanged += (s, ev) => RunOnUiSafe(ApplyNativeDefaultTracks);

                _nativePlayer = new WinMediaPlayer
                {
                    AutoPlay = true,
                    RealTimePlayback = false
                };

                _nativePlayer.MediaOpened += (s, ev) => RunOnUiSafe(OnNativeMediaOpened);
                _nativePlayer.MediaEnded += (s, ev) => RunOnUiSafe(OnEndReached);
                _nativePlayer.MediaFailed += (s, ev) => RunOnUiSafe(() => OnNativeMediaFailed(ev));
                _nativePlayer.PlaybackSession.PlaybackStateChanged += (s, ev) => RunOnUiSafe(OnNativePlaybackStateChanged);
                _nativePlayer.PlaybackSession.BufferingProgressChanged += (s, ev) => RunOnUiSafe(() =>
                {
                    if (_nativePlayer == null) return;
                    double pct = _nativePlayer.PlaybackSession.BufferingProgress * 100.0;
                    if (_nativePlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Buffering)
                    {
                        BufferingPanel.Visibility = Visibility.Visible;
                        string p2pStats = TorrentStreamingService.IsLocalTorrentUrl(_args?.StreamUrl)
                            ? TorrentStreamingService.Instance.GetLiveStatsSummary()
                            : string.Empty;
                        BufferingText.Text = string.IsNullOrEmpty(p2pStats)
                            ? $"Buffering {(int)pct}%..."
                            : $"Buffering {(int)pct}% ({p2pStats})...";
                    }
                });

                NativeVideoView.SetMediaPlayer(_nativePlayer);
                _nativePlayer.Source = _nativeItem;
                _nativePlayer.Play();
                ResetOsdTimer();
            }
            catch
            {
                SwitchToVlcFallback("Hardware player unavailable, switching to VLC...");
            }
        }

        private async void OnNativeMediaOpened()
        {
            if (_disposed || _nativePlayer == null) return;
            try
            {
                _nativeMediaOpened = true;
                ApplyNativeDefaultTracks();
                ValidateNativeTracks();
                if (_nativeFallbackTriggered || !_useNativeEngine || _nativePlayer == null)
                    return;

                var session = _nativePlayer.PlaybackSession;
                if (session.NaturalVideoWidth == 0 || session.NaturalVideoHeight == 0)
                {
                    _nativeVideoWatchdogTimer?.Stop();
                    _nativeVideoWatchdogTimer?.Start();
                }

                BufferingPanel.Visibility = Visibility.Collapsed;
                PlayPauseButton.Content = "⏸ Pause";
                ResetOsdTimer();

                long seekTarget = _resumeOverrideMs > 0 ? _resumeOverrideMs : _args.StartPositionMs;
                if (!_appliedInitialSeek && seekTarget > 5000 && _nativePlayer.PlaybackSession.CanSeek)
                {
                    _appliedInitialSeek = true;
                    _nativePlayer.PlaybackSession.Position = TimeSpan.FromMilliseconds(seekTarget);
                }

                if (!_scrobbledStart && _args != null)
                {
                    _scrobbledStart = true;
                    await TraktService.Instance.ScrobbleAsync(
                        "start",
                        _args.ContentType,
                        _args.Meta?.ImdbId ?? _args.Meta?.Id,
                        _args.Season,
                        _args.EpisodeNumber,
                        0);
                }
            }
            catch
            {
            }
        }

        private void ValidateNativeTracks()
        {
            if (_disposed || !_useNativeEngine || _nativeFallbackTriggered || _nativeItem == null)
                return;

            try
            {
                var vTracks = _nativeItem.VideoTracks;
                if (vTracks != null && vTracks.Count > 0)
                {
                    if (!_nativeTrackHandlersAttached)
                    {
                        _nativeTrackHandlersAttached = true;
                        for (int i = 0; i < vTracks.Count; i++)
                        {
                            vTracks[i].OpenFailed += (s, ev) => RunOnUiSafe(() =>
                                TriggerNativeFallback("Video decoder failed in native player, switching to VLC..."));
                        }
                    }

                    int selIdx = vTracks.SelectedIndex >= 0 && vTracks.SelectedIndex < vTracks.Count
                        ? vTracks.SelectedIndex
                        : 0;
                    var activeVideo = vTracks[selIdx];
                    if (activeVideo?.SupportInfo != null)
                    {
                        var status = activeVideo.SupportInfo.DecoderStatus;
                        if (status != MediaDecoderStatus.FullySupported && status != MediaDecoderStatus.Degraded)
                        {
                            TriggerNativeFallback("Video codec unsupported by native player, switching to VLC...");
                            return;
                        }
                    }
                }
                else if (_nativeMediaOpened)
                {
                    TriggerNativeFallback("No supported video track in native player, switching to VLC...");
                    return;
                }

                var aTracks = _nativeItem.AudioTracks;
                if (_nativeMediaOpened && aTracks != null && aTracks.Count > 0)
                {
                    bool anySupportedAudio = false;
                    for (int i = 0; i < aTracks.Count; i++)
                    {
                        var info = aTracks[i]?.SupportInfo;
                        if (info == null ||
                            info.DecoderStatus == MediaDecoderStatus.FullySupported ||
                            info.DecoderStatus == MediaDecoderStatus.Degraded)
                        {
                            anySupportedAudio = true;
                            break;
                        }
                    }
                    if (!anySupportedAudio)
                    {
                        TriggerNativeFallback("Audio codec unsupported by native player, switching to VLC...");
                        return;
                    }
                }
            }
            catch
            {
            }
        }

        private void TriggerNativeFallback(string message)
        {
            if (_disposed || !_useNativeEngine || _nativeFallbackTriggered)
                return;
            _nativeFallbackTriggered = true;
            _nativeVideoWatchdogTimer?.Stop();
            SwitchToVlcFallback(message);
        }

        private void OnNativePlaybackStateChanged()
        {
            if (_disposed || _nativePlayer == null) return;
            var state = _nativePlayer.PlaybackSession.PlaybackState;
            if (state == MediaPlaybackState.Playing)
            {
                SetKeepScreenAwake(true);
                BufferingPanel.Visibility = Visibility.Collapsed;
                PlayPauseButton.Content = "⏸ Pause";
                if (OsdOverlay.Visibility == Visibility.Visible && TrackPanel.Visibility == Visibility.Collapsed)
                {
                    ResetOsdTimer();
                }
            }
            else if (state == MediaPlaybackState.Paused)
            {
                SetKeepScreenAwake(false);
                PlayPauseButton.Content = "▶ Play";
            }
            else if (state == MediaPlaybackState.Buffering || state == MediaPlaybackState.Opening)
            {
                BufferingPanel.Visibility = Visibility.Visible;
            }
        }

        private void OnNativeMediaFailed(MediaPlayerFailedEventArgs ev)
        {
            if (_disposed || !_useNativeEngine) return;
            if (!_nativeFallbackTriggered)
            {
                TriggerNativeFallback("Switching to VLC player for this format...");
            }
            else
            {
                BufferingPanel.Visibility = Visibility.Visible;
                BufferingText.Text = $"Playback error: {ev?.ErrorMessage ?? "Try another stream."}";
            }
        }

        private void SwitchToVlcFallback(string message)
        {
            if (_disposed) return;
            long currentMs = GetCurrentPositionMs();
            if (currentMs > 5000) _resumeOverrideMs = currentMs;

            CleanupNativeOnly();
            _useNativeEngine = false;
            _playbackStarted = false;
            _appliedInitialSeek = false;
            _appliedDefaultTracks = false;
            _subtitlePreferenceApplied = false;

            UpdateEngineButtonLabel();
            UpdateFullscreenButtonLabel();
            BufferingPanel.Visibility = Visibility.Visible;
            BufferingText.Text = message;
            NativeVideoView.Visibility = Visibility.Collapsed;
            VideoView.Visibility = Visibility.Visible;
            TryStartPlayback();
        }

        private void StartVlcPlayback(Uri streamUri)
        {
            try
            {
                CleanupNativeOnly();
                CleanupVlcOnly();

                NativeVideoView.Visibility = Visibility.Collapsed;
                VideoView.Visibility = Visibility.Visible;
                BufferingPanel.Visibility = Visibility.Visible;
                BufferingText.Text = "Loading stream (VLC)...";
                UpdateEngineButtonLabel();
            UpdateFullscreenButtonLabel();

                Core.Initialize();

                bool useHwDecode = SettingsService.Instance.Settings.HardwareDecoding;
                bool isLocalP2PStream = TorrentStreamingService.IsLocalTorrentUrl(streamUri.AbsoluteUri);
                int netCacheMs = isLocalP2PStream ? 6000 : 4500;
                var options = new List<string>(_swapChainOptions ?? Array.Empty<string>())
                {
                    $"--audio-language={_systemLangVlcArg}",
                    $"--sub-language={_systemLangVlcArg}",
                    "--sub-text-scale=75",
                    $"--network-caching={netCacheMs}",
                    "--file-caching=3000",
                    "--live-caching=3000",
                    "--no-spdif",
                    "--no-audio-time-stretch",
                    "--clock-jitter=0"
                };
                if (useHwDecode)
                {
                    options.Add("--avcodec-hw=d3d11va");
                }
                else
                {
                    options.Add("--avcodec-hw=none");
                    options.Add("--avcodec-fast");
                    options.Add("--avcodec-skiploopfilter=1");
                }

                try
                {
                    _libVLC = new LibVLC(options.ToArray());
                }
                catch
                {
                    var swOptions = new List<string>(_swapChainOptions ?? Array.Empty<string>())
                    {
                        $"--audio-language={_systemLangVlcArg}",
                        $"--sub-language={_systemLangVlcArg}",
                        "--sub-text-scale=75",
                        $"--network-caching={netCacheMs}",
                        "--file-caching=3000",
                        "--live-caching=3000",
                        "--no-spdif",
                        "--no-audio-time-stretch",
                        "--clock-jitter=0",
                        "--avcodec-hw=none",
                        "--avcodec-fast",
                        "--avcodec-skiploopfilter=1"
                    };
                    _libVLC = new LibVLC(swOptions.ToArray());
                }

                _mediaPlayer = new VlcMediaPlayer(_libVLC);
                VideoView.MediaPlayer = _mediaPlayer;

                int lastBufferingPct = -1;
                _mediaPlayer.Playing += (s, ev) => RunOnUiSafe(OnVlcPlaying);
                _mediaPlayer.Paused += (s, ev) => RunOnUiSafe(() =>
                {
                    SetKeepScreenAwake(false);
                    PlayPauseButton.Content = "▶ Play";
                });
                _mediaPlayer.Buffering += (s, ev) =>
                {
                    int pct = (int)ev.Cache;
                    if (pct == lastBufferingPct && pct < 100) return;
                    lastBufferingPct = pct;
                    RunOnUiSafe(() =>
                    {
                        BufferingPanel.Visibility = pct < 100 ? Visibility.Visible : Visibility.Collapsed;
                        if (pct < 100)
                        {
                            string p2pStats = TorrentStreamingService.IsLocalTorrentUrl(_args?.StreamUrl)
                                ? TorrentStreamingService.Instance.GetLiveStatsSummary()
                                : string.Empty;
                            BufferingText.Text = string.IsNullOrEmpty(p2pStats)
                                ? $"Buffering {pct}%..."
                                : $"Buffering {pct}% ({p2pStats})...";
                        }
                    });
                };
                _mediaPlayer.EncounteredError += (s, ev) => RunOnUiSafe(() =>
                {
                    BufferingPanel.Visibility = Visibility.Visible;
                    BufferingText.Text = "Playback error. Try another stream source.";
                });
                _mediaPlayer.EndReached += (s, ev) => RunOnUiSafe(OnEndReached);

                _currentMedia = new Media(_libVLC, streamUri);
                bool isLocalP2P = TorrentStreamingService.IsLocalTorrentUrl(streamUri.AbsoluteUri);
                _currentMedia.AddOption(isLocalP2P ? ":network-caching=6000" : ":network-caching=4500");
                _currentMedia.AddOption(":http-reconnect");
                _currentMedia.AddOption(":sub-text-scale=75");
                var headers = _args.Stream?.BehaviorHints?.ProxyHeaders?.Request;
                if (headers != null)
                {
                    foreach (var kv in headers)
                    {
                        string safeVal = SanitizeAsciiHeaderValue(kv.Value);
                        if (string.IsNullOrWhiteSpace(safeVal)) continue;
                        if (string.Equals(kv.Key, "User-Agent", StringComparison.OrdinalIgnoreCase))
                            _currentMedia.AddOption($":http-user-agent={safeVal}");
                        else if (string.Equals(kv.Key, "Referer", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(kv.Key, "Referrer", StringComparison.OrdinalIgnoreCase))
                            _currentMedia.AddOption($":http-referrer={safeVal}");
                    }
                }

                _mediaPlayer.Play(_currentMedia);
                ResetOsdTimer();
            }
            catch (Exception ex)
            {
                BufferingPanel.Visibility = Visibility.Visible;
                BufferingText.Text = $"Player failed to start: {ex.Message}";
            }
        }

        private async void RunOnUiSafe(Action action)
        {
            if (_disposed) return;
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_disposed) return;
                    try
                    {
                        action();
                    }
                    catch
                    {
                    }
                });
            }
            catch
            {
            }
        }

        private async void OnVlcPlaying()
        {
            try
            {
                if (_disposed || _mediaPlayer == null) return;
                SetKeepScreenAwake(true);
                ApplyVlcBrightness();
                ApplyVlcSubtitleDelay();
                BufferingPanel.Visibility = Visibility.Collapsed;
                PlayPauseButton.Content = "⏸ Pause";
                ResetOsdTimer();

                long seekTarget = _resumeOverrideMs > 0 ? _resumeOverrideMs : (_args?.StartPositionMs ?? 0);
                if (!_appliedInitialSeek && seekTarget > 5000 && _mediaPlayer.IsSeekable)
                {
                    _appliedInitialSeek = true;
                    _mediaPlayer.Time = seekTarget;
                }

                if (!_appliedDefaultTracks)
                {
                    _appliedDefaultTracks = true;
                    ApplyVlcDefaultEnglishTracks();
                    await Task.Delay(750);
                    if (!_disposed && _mediaPlayer != null)
                    {
                        ApplyVlcDefaultEnglishTracks();
                    }
                }

                if (!_scrobbledStart && _args != null)
                {
                    _scrobbledStart = true;
                    await TraktService.Instance.ScrobbleAsync(
                        "start",
                        _args.ContentType,
                        _args.Meta?.ImdbId ?? _args.Meta?.Id,
                        _args.Season,
                        _args.EpisodeNumber,
                        0);
                }
            }
            catch
            {
            }
        }

        private async void OnEndReached()
        {
            try
            {
                SetKeepScreenAwake(false);
                if (_disposed) return;
                await SaveProgressAsync(isStopping: true);
                if (SettingsService.Instance.Settings.AutoPlayNextEpisode && TryGetNextEpisode(out var nextEp))
                {
                    MainShellPage.Current.NavigateToStreams(new StreamNavigationArgs
                    {
                        Meta = _args.Meta,
                        Episode = nextEp,
                        VideoId = nextEp.Id,
                        ContentType = _args.ContentType,
                        Title = _args.Title,
                        EpisodeTitle = nextEp.Title,
                        Season = nextEp.Season,
                        EpisodeNumber = nextEp.Episode
                    });
                }
            }
            catch
            {
            }
        }

        private async Task LoadExternalSubtitlesAsync()
        {
            try
            {
                var subs = new List<NuvioXbox.Models.SubtitleTrack>();
                if (_args.Stream?.InlineSubtitles != null)
                {
                    subs.AddRange(_args.Stream.InlineSubtitles);
                }
                if (!string.IsNullOrWhiteSpace(_args.VideoId))
                {
                    var addonSubs = await AddonService.Instance.GetSubtitlesAsync(_args.ContentType, _args.VideoId);
                    subs.AddRange(addonSubs);
                }
                _externalSubtitles = subs;
                if (!_disposed)
                {
                    if (_useNativeEngine && _nativeItem != null)
                    {
                        RunOnUiSafe(ApplyNativeDefaultTracks);
                    }
                    else if (!_useNativeEngine && _mediaPlayer != null && _mediaPlayer.IsPlaying)
                    {
                        RunOnUiSafe(TryApplyVlcExternalEnglishSubtitle);
                    }
                }
            }
            catch
            {
            }
        }

        private void ApplyNativeDefaultTracks()
        {
            if (_disposed || _nativeItem == null) return;
            try
            {
                if (_nativeItem.AudioTracks != null && _nativeItem.AudioTracks.Count > 1)
                {
                    bool IsAudioSupported(Windows.Media.Core.AudioTrack t)
                    {
                        var info = t?.SupportInfo;
                        return info == null ||
                               info.DecoderStatus == MediaDecoderStatus.FullySupported ||
                               info.DecoderStatus == MediaDecoderStatus.Degraded;
                    }

                    int cur = _nativeItem.AudioTracks.SelectedIndex;
                    bool curOk = cur >= 0 && cur < _nativeItem.AudioTracks.Count &&
                        IsAudioSupported(_nativeItem.AudioTracks[cur]) &&
                        (IsPreferredLanguageTrack(_nativeItem.AudioTracks[cur].Language) || IsPreferredLanguageTrack(_nativeItem.AudioTracks[cur].Label));
                    if (!curOk)
                    {
                        int firstSupported = -1;
                        int prefSupported = -1;
                        for (int i = 0; i < _nativeItem.AudioTracks.Count; i++)
                        {
                            var t = _nativeItem.AudioTracks[i];
                            if (!IsAudioSupported(t)) continue;
                            if (firstSupported < 0) firstSupported = i;
                            if (IsPreferredLanguageTrack(t.Language) || IsPreferredLanguageTrack(t.Label))
                            {
                                prefSupported = i;
                                break;
                            }
                        }
                        int targetAudio = prefSupported >= 0 ? prefSupported : firstSupported;
                        if (targetAudio >= 0 && targetAudio != cur)
                        {
                            _nativeItem.AudioTracks.SelectedIndex = targetAudio;
                        }
                    }
                }

                if (!_subtitlePreferenceApplied && _nativeItem.TimedMetadataTracks != null)
                {
                    int prefIdx = -1;
                    for (int i = 0; i < _nativeItem.TimedMetadataTracks.Count; i++)
                    {
                        var t = _nativeItem.TimedMetadataTracks[i];
                        if (t.TimedMetadataKind != TimedMetadataKind.Subtitle && t.TimedMetadataKind != TimedMetadataKind.Caption)
                            continue;
                        if (IsPreferredLanguageTrack(t.Language) || IsPreferredLanguageTrack(t.Label))
                        {
                            prefIdx = i;
                            break;
                        }
                    }

                    if (prefIdx >= 0)
                    {
                        SelectNativeSubtitleTrack(prefIdx);
                        _subtitlePreferenceApplied = true;
                    }
                    else if (!_nativeExternalSubRequested && _nativeSource != null)
                    {
                        var prefExt = _externalSubtitles.FirstOrDefault(s =>
                            !string.IsNullOrWhiteSpace(s.Url) && IsPreferredLanguageTrack(s.Lang));
                        if (prefExt != null && Uri.TryCreate(prefExt.Url, UriKind.Absolute, out var subUri))
                        {
                            _nativeExternalSubRequested = true;
                            var tts = TimedTextSource.CreateFromUri(subUri);
                            tts.Resolved += (s, ev) =>
                            {
                                if (ev.Error == null && ev.Tracks.Count > 0)
                                {
                                    ev.Tracks[0].Label = $"{prefExt.Lang?.ToUpperInvariant() ?? "Sub"} ({prefExt.AddonName})";
                                    RunOnUiSafe(ApplyNativeDefaultTracks);
                                }
                            };
                            _nativeSource.ExternalTimedTextSources.Add(tts);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private void ApplyVlcDefaultEnglishTracks()
        {
            if (_disposed || _mediaPlayer == null) return;
            try
            {
                var audioTracks = _mediaPlayer.AudioTrackDescription;
                if (audioTracks != null && audioTracks.Length > 0)
                {
                    var currentAudio = audioTracks.FirstOrDefault(t => t.Id == _mediaPlayer.AudioTrack);
                    if (currentAudio.Id <= 0 || !IsPreferredLanguageTrack(currentAudio.Name))
                    {
                        var prefAudio = audioTracks.FirstOrDefault(t => t.Id != -1 && IsPreferredLanguageTrack(t.Name));
                        if (prefAudio.Id > 0)
                        {
                            _mediaPlayer.SetAudioTrack(prefAudio.Id);
                        }
                    }
                }

                if (!_subtitlePreferenceApplied)
                {
                    var spuTracks = _mediaPlayer.SpuDescription;
                    if (spuTracks != null && spuTracks.Length > 0)
                    {
                        var prefSub = spuTracks.FirstOrDefault(t => t.Id != -1 && IsPreferredLanguageTrack(t.Name));
                        if (prefSub.Id > 0)
                        {
                            _mediaPlayer.SetSpu(prefSub.Id);
                            _subtitlePreferenceApplied = true;
                            return;
                        }
                    }

                    TryApplyVlcExternalEnglishSubtitle();
                }
            }
            catch
            {
            }
        }

        private async void TryApplyVlcExternalEnglishSubtitle()
        {
            if (_disposed || _mediaPlayer == null || _subtitlePreferenceApplied) return;
            try
            {
                var prefExt = _externalSubtitles.FirstOrDefault(s =>
                    !string.IsNullOrWhiteSpace(s.Url) && IsPreferredLanguageTrack(s.Lang));
                if (prefExt != null)
                {
                    _subtitlePreferenceApplied = true;
                    string subUri = await DownloadAndSanitizeExternalSubtitleAsync(prefExt.Url);
                    if (!_disposed && _mediaPlayer != null && !string.IsNullOrWhiteSpace(subUri))
                    {
                        _mediaPlayer.AddSlave(MediaSlaveType.Subtitle, subUri, true);
                    }
                }
            }
            catch
            {
            }
        }

        private void DetectSystemLanguagePreference()
        {
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ordered = new List<string>();

            void AddToken(string val)
            {
                if (string.IsNullOrWhiteSpace(val)) return;
                string cleaned = val.Trim().ToLowerInvariant();
                if (tokens.Add(cleaned))
                {
                    ordered.Add(cleaned);
                }
            }

            try
            {
                string tag = GlobalizationPreferences.Languages?.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    var ci = new CultureInfo(tag);
                    AddToken(ci.TwoLetterISOLanguageName);
                    AddToken(ci.ThreeLetterISOLanguageName);
                    if (ci.Parent != null && !string.IsNullOrWhiteSpace(ci.Parent.EnglishName))
                    {
                        AddToken(ci.Parent.EnglishName);
                        AddToken(ci.Parent.NativeName);
                    }
                    else
                    {
                        AddToken(ci.EnglishName.Split('(')[0]);
                        AddToken(ci.NativeName.Split('(')[0]);
                    }

                    // Include ISO-639-2/B bibliographic aliases that differ from ISO-639-2/T
                    var bibAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["fr"] = "fre", ["de"] = "ger", ["nl"] = "dut", ["zh"] = "chi",
                        ["cs"] = "cze", ["el"] = "gre", ["ro"] = "rum", ["sk"] = "slo",
                        ["is"] = "ice", ["ms"] = "may", ["fa"] = "per", ["mk"] = "mac",
                        ["sq"] = "alb", ["hy"] = "arm", ["eu"] = "baq", ["ka"] = "geo",
                        ["cy"] = "wel"
                    };
                    if (bibAliases.TryGetValue(ci.TwoLetterISOLanguageName, out var bib))
                    {
                        AddToken(bib);
                    }
                }
            }
            catch
            {
            }

            if (tokens.Count == 0)
            {
                AddToken("en");
                AddToken("eng");
                AddToken("english");
            }

            _systemLangTokens = tokens;
            _systemLangVlcArg = string.Join(",", ordered);
        }

        private bool IsPreferredLanguageTrack(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            var parts = Regex.Split(value.ToLowerInvariant(), @"[\s\[\]\(\)\-_:,/\.]+" );
            foreach (var part in parts)
            {
                if (!string.IsNullOrEmpty(part) && _systemLangTokens.Contains(part))
                {
                    return true;
                }
            }
            return false;
        }

        private static string SanitizeAsciiHeaderValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (c >= 32 && c <= 126)
                {
                    sb.Append(c);
                }
            }
            return sb.ToString().Trim();
        }

        private static string SanitizeSubtitleText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

            string text = raw.Replace("\r\n", "\n").Replace('\r', '\n');
            // ASS newline / hard space escapes
            text = Regex.Replace(text, @"\\[Nn]", "\n");
            text = text.Replace(@"\h", " ");
            // Strip ASS override blocks like {\an8}, {\i1}, {\pos(x,y)}
            text = Regex.Replace(text, @"\{\\[^}]*\}", string.Empty);
            // Strip HTML / WebVTT tags like <i>, </i>, <font color="...">, </font>, </c>, </v>
            text = Regex.Replace(text, @"</?[a-zA-Z][^>]*>", string.Empty);
            // Strip malformed bare slash tags like "/i", "/b", "/font" sometimes left in broken SRTs
            text = Regex.Replace(text, @"(?:(?<=\s)|^)/(?:i|b|u|font|c|v)\b", string.Empty, RegexOptions.IgnoreCase);
            text = WebUtility.HtmlDecode(text);

            var lines = text.Split('\n')
                .Select(l => Regex.Replace(l, @"\s+", " ").Trim())
                .Where(l => !string.IsNullOrEmpty(l));

            return string.Join("\n", lines);
        }

        private static string SanitizeSubtitleFileContent(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return raw;
            var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var sb = new StringBuilder(raw.Length);
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line) ||
                    line.Contains("-->") ||
                    Regex.IsMatch(line.Trim(), @"^\d+$") ||
                    line.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("NOTE", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine(line);
                }
                else
                {
                    sb.AppendLine(SanitizeSubtitleText(line));
                }
            }
            return sb.ToString();
        }

        private static async Task<string> DownloadAndSanitizeExternalSubtitleAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return url;
            try
            {
                string content = await _subHttp.GetStringAsync(url);
                if (string.IsNullOrWhiteSpace(content)) return url;
                string cleaned = SanitizeSubtitleFileContent(content);
                string ext = content.TrimStart().StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase) ? ".vtt" : ".srt";
                string fileName = $"nuvio_sub_{Guid.NewGuid():N}{ext}";
                var file = await ApplicationData.Current.TemporaryFolder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, cleaned, Windows.Storage.Streams.UnicodeEncoding.Utf8);
                return new Uri(file.Path).AbsoluteUri;
            }
            catch
            {
                return url;
            }
        }

        private void SelectNativeSubtitleTrack(int targetIdx)
        {
            if (_nativeItem?.TimedMetadataTracks == null) return;
            ClearNativeSubtitleOverlay();
            for (int i = 0; i < _nativeItem.TimedMetadataTracks.Count; i++)
            {
                var track = _nativeItem.TimedMetadataTracks[i];
                if (i == targetIdx)
                {
                    if (_attachedNativeSubTracks.Add(track))
                    {
                        track.CueEntered += NativeSubtitleTrack_CueEntered;
                        track.CueExited += NativeSubtitleTrack_CueExited;
                    }
                    _nativeItem.TimedMetadataTracks.SetPresentationMode((uint)i, TimedMetadataTrackPresentationMode.ApplicationPresented);
                }
                else
                {
                    _nativeItem.TimedMetadataTracks.SetPresentationMode((uint)i, TimedMetadataTrackPresentationMode.Disabled);
                }
            }
        }

        private void NativeSubtitleTrack_CueEntered(TimedMetadataTrack sender, MediaCueEventArgs args)
        {
            if (args?.Cue == null) return;
            RunOnUiSafe(() =>
            {
                if (!_useNativeEngine) return;
                if (!_activeNativeCues.Contains(args.Cue))
                {
                    _activeNativeCues.Add(args.Cue);
                }
                RenderActiveNativeCues();
            });
        }

        private void NativeSubtitleTrack_CueExited(TimedMetadataTrack sender, MediaCueEventArgs args)
        {
            if (args?.Cue == null) return;
            RunOnUiSafe(() =>
            {
                _activeNativeCues.Remove(args.Cue);
                RenderActiveNativeCues();
            });
        }

        private void RenderActiveNativeCues()
        {
            if (!_useNativeEngine || _activeNativeCues.Count == 0)
            {
                NativeSubtitleOverlay.Visibility = Visibility.Collapsed;
                NativeSubtitleText.Text = string.Empty;
                return;
            }

            var parts = new List<string>();
            foreach (var cue in _activeNativeCues)
            {
                if (cue is TimedTextCue ttc && ttc.Lines != null)
                {
                    foreach (var line in ttc.Lines)
                    {
                        string cleaned = SanitizeSubtitleText(line?.Text);
                        if (!string.IsNullOrEmpty(cleaned))
                        {
                            parts.Add(cleaned);
                        }
                    }
                }
                else if (cue is DataCue dc && dc.Data != null && dc.Data.Length > 0)
                {
                    try
                    {
                        using (var reader = DataReader.FromBuffer(dc.Data))
                        {
                            string raw = reader.ReadString(dc.Data.Length);
                            string cleaned = SanitizeSubtitleText(raw);
                            if (!string.IsNullOrEmpty(cleaned))
                            {
                                parts.Add(cleaned);
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }

            if (parts.Count > 0)
            {
                NativeSubtitleText.Text = string.Join("\n", parts);
                NativeSubtitleOverlay.Visibility = Visibility.Visible;
            }
            else
            {
                NativeSubtitleOverlay.Visibility = Visibility.Collapsed;
                NativeSubtitleText.Text = string.Empty;
            }
        }

        private void ClearNativeSubtitleOverlay()
        {
            _activeNativeCues.Clear();
            if (NativeSubtitleOverlay != null)
            {
                NativeSubtitleOverlay.Visibility = Visibility.Collapsed;
                NativeSubtitleText.Text = string.Empty;
            }
        }

        private bool IsCurrentlyPlaying()
        {
            if (_useNativeEngine)
                return _nativePlayer != null && _nativePlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            return _mediaPlayer != null && _mediaPlayer.IsPlaying;
        }

        private long GetCurrentPositionMs()
        {
            if (_useNativeEngine)
                return _nativePlayer != null ? (long)_nativePlayer.PlaybackSession.Position.TotalMilliseconds : 0;
            return _mediaPlayer != null ? Math.Max(0, _mediaPlayer.Time) : 0;
        }

        private long GetCurrentDurationMs()
        {
            if (_useNativeEngine)
                return _nativePlayer != null ? (long)_nativePlayer.PlaybackSession.NaturalDuration.TotalMilliseconds : 0;
            return _mediaPlayer != null ? Math.Max(0, _mediaPlayer.Length) : 0;
        }

        private async void ProgressTimer_Tick(object sender, object e)
        {
            if (_disposed) return;
            try
            {
                long timeMs = GetCurrentPositionMs();
                long lenMs = GetCurrentDurationMs();
                if (lenMs > 0 && timeMs >= 0)
                {
                    _updatingSlider = true;
                    SeekSlider.Maximum = lenMs;
                    SeekSlider.Value = Math.Min(lenMs, timeMs);
                    _updatingSlider = false;

                    PositionText.Text = FormatTime(timeMs);
                    DurationText.Text = FormatTime(lenMs);

                    long nowMs = Environment.TickCount;
                    if (Math.Abs(nowMs - _lastProgressSaveTickMs) >= 30000)
                    {
                        _lastProgressSaveTickMs = nowMs;
                        await SaveProgressAsync(isStopping: false);
                    }

                    UpdateUpNextCountdown(timeMs, lenMs);
                }
            }
            catch
            {
            }
        }

        private async Task SaveProgressAsync(bool isStopping)
        {
            if (_args == null) return;
            long pos = GetCurrentPositionMs();
            long dur = GetCurrentDurationMs();
            if (pos <= 0 || dur <= 0) return;

            await SettingsService.Instance.UpsertWatchProgressAsync(new WatchProgressItem
            {
                ContentId = _args.Meta?.Id ?? _args.VideoId,
                VideoId = _args.VideoId,
                ContentType = _args.ContentType,
                Title = _args.Title,
                EpisodeTitle = _args.EpisodeTitle,
                Season = _args.Season,
                Episode = _args.EpisodeNumber,
                Poster = _args.Meta?.Poster,
                Backdrop = _args.Meta?.DisplayBackdrop,
                PositionMs = pos,
                DurationMs = dur
            });

            if (isStopping)
            {
                double pct = (double)pos / dur * 100.0;
                int threshold = SettingsService.Instance.Settings.TraktCompletionThresholdPercent;
                if (threshold < 50 || threshold > 99) threshold = 85;
                await TraktService.Instance.ScrobbleAsync(
                    pct >= threshold ? "stop" : "pause",
                    _args.ContentType,
                    _args.Meta?.ImdbId ?? _args.Meta?.Id,
                    _args.Season,
                    _args.EpisodeNumber,
                    pct);
            }
        }

        public bool HandleBackPressed()
        {
            if (TrackPanel.Visibility == Visibility.Visible)
            {
                CloseTrackPanel();
                return true;
            }
            if (UpNextOverlay.Visibility == Visibility.Visible)
            {
                DismissUpNext();
                return true;
            }
            if (OsdOverlay.Visibility == Visibility.Visible)
            {
                HideOsdKeepFocus();
                return true;
            }
            return false;
        }

        private void PlayerPage_PreviewKeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (_disposed || TrackPanel.Visibility == Visibility.Visible) return;
            if (OsdOverlay.Visibility != Visibility.Collapsed) return;

            var orig = e.OriginalKey;
            var key = e.Key;

            // Only D-Pad Left/Right (and keyboard Arrow Left/Right) trigger 30s skip — not the left thumbstick.
            bool isDpadLeft = orig == VirtualKey.GamepadDPadLeft || (key == VirtualKey.Left && orig != VirtualKey.GamepadLeftThumbstickLeft);
            bool isDpadRight = orig == VirtualKey.GamepadDPadRight || (key == VirtualKey.Right && orig != VirtualKey.GamepadLeftThumbstickRight);

            if (isDpadLeft)
            {
                if (TryMarkSkipHandled())
                {
                    SeekBy(-30000);
                    ShowSeekToast("⏪ -30s");
                }
                e.Handled = true;
            }
            else if (isDpadRight)
            {
                if (TryMarkSkipHandled())
                {
                    SeekBy(30000);
                    ShowSeekToast("+30s ⏩");
                }
                e.Handled = true;
            }
            else if (orig == VirtualKey.GamepadDPadUp || orig == VirtualKey.GamepadDPadDown ||
                     orig == VirtualKey.GamepadA || key == VirtualKey.Up ||
                     key == VirtualKey.Down || key == VirtualKey.Enter)
            {
                ShowOsdWithFocus();
                e.Handled = true;
            }
        }

        private bool TryMarkSkipHandled()
        {
            long now = Environment.TickCount;
            if (Math.Abs(now - _lastSkipTickMs) < 120)
                return false;
            _lastSkipTickMs = now;
            return true;
        }

        private void CoreWindow_KeyDown(CoreWindow sender, KeyEventArgs e)
        {
            if (_disposed) return;

            if (OsdOverlay.Visibility == Visibility.Visible)
            {
                ResetOsdTimer();
            }

            int stepMs = Math.Max(5, SettingsService.Instance.Settings.SeekStepSeconds) * 1000;
            var key = e.VirtualKey;

            if (key == VirtualKey.GamepadMenu || key == VirtualKey.GamepadY || key == VirtualKey.M)
            {
                if (TrackPanel.Visibility == Visibility.Visible)
                {
                    CloseTrackPanel();
                }
                else
                {
                    bool show = OsdOverlay.Visibility != Visibility.Visible;
                    if (show)
                    {
                        ShowOsdWithFocus();
                    }
                    else
                    {
                        HideOsdKeepFocus();
                    }
                }
                e.Handled = true;
            }
            else if (key == VirtualKey.F11)
            {
                ToggleFullscreen();
                e.Handled = true;
            }
            else if (key == VirtualKey.Escape)
            {
                if (!HandleBackPressed())
                {
                    MainShellPage.Current.GoBack();
                }
                e.Handled = true;
            }
            else if (TrackPanel.Visibility == Visibility.Visible)
            {
                return;
            }
            else if (key == VirtualKey.GamepadLeftShoulder)
            {
                SeekBy(-stepMs * 3);
                ShowSeekToast($"⏪ -{stepMs * 3 / 1000}s");
                e.Handled = true;
            }
            else if (key == VirtualKey.GamepadRightShoulder)
            {
                SeekBy(stepMs * 3);
                ShowSeekToast($"+{stepMs * 3 / 1000}s ⏩");
                e.Handled = true;
            }
            else if (key == VirtualKey.Space || key == VirtualKey.GamepadX)
            {
                TogglePlayPause();
                e.Handled = true;
            }
            else if (OsdOverlay.Visibility == Visibility.Collapsed)
            {
                if (key == VirtualKey.GamepadDPadLeft || key == VirtualKey.Left)
                {
                    if (TryMarkSkipHandled())
                    {
                        SeekBy(-30000);
                        ShowSeekToast("⏪ -30s");
                    }
                    e.Handled = true;
                }
                else if (key == VirtualKey.GamepadDPadRight || key == VirtualKey.Right)
                {
                    if (TryMarkSkipHandled())
                    {
                        SeekBy(30000);
                        ShowSeekToast("+30s ⏩");
                    }
                    e.Handled = true;
                }
                else if (key == VirtualKey.GamepadDPadUp || key == VirtualKey.GamepadDPadDown ||
                         key == VirtualKey.NavigationUp || key == VirtualKey.NavigationDown ||
                         key == VirtualKey.GamepadA || key == VirtualKey.NavigationAccept ||
                         key == VirtualKey.Up || key == VirtualKey.Down || key == VirtualKey.Enter)
                {
                    ShowOsdWithFocus();
                    e.Handled = true;
                }
            }
        }

        private void HideOsdKeepFocus()
        {
            OsdOverlay.Visibility = Visibility.Collapsed;
            PlayerFocusSink?.Focus(FocusState.Programmatic);
        }

        private void ShowOsdWithFocus()
        {
            if (TrackPanel.Visibility == Visibility.Visible) return;
            OsdOverlay.Visibility = Visibility.Visible;
            PlayPauseButton.Focus(FocusState.Programmatic);
            ResetOsdTimer();
        }

        private void InputCatcher_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            if (_disposed) return;
            if (TrackPanel.Visibility == Visibility.Visible)
            {
                CloseTrackPanel();
                return;
            }
            if (OsdOverlay.Visibility == Visibility.Visible)
            {
                OsdOverlay.Visibility = Visibility.Collapsed;
            }
            else
            {
                ShowOsdWithFocus();
            }
        }

        private void InputCatcher_PointerMoved(object sender, Windows.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (_disposed || TrackPanel.Visibility == Visibility.Visible) return;
            if (e.Pointer?.PointerDeviceType != Windows.Devices.Input.PointerDeviceType.Mouse) return;

            long now = Environment.TickCount;
            if (Math.Abs(now - _lastPointerWakeTickMs) < 400) return;
            _lastPointerWakeTickMs = now;

            if (OsdOverlay.Visibility != Visibility.Visible)
            {
                OsdOverlay.Visibility = Visibility.Visible;
            }
            ResetOsdTimer();
        }

        private void ShowSeekToast(string label)
        {
            long dur = GetCurrentDurationMs();
            if (dur > 0)
            {
                long pos = Math.Max(0, GetCurrentPositionMs());
                SeekToastText.Text = $"{label}  •  {FormatTime(pos)}";
            }
            else
            {
                SeekToastText.Text = label;
            }
            SeekToast.Visibility = Visibility.Visible;
            _seekToastTimer?.Stop();
            _seekToastTimer?.Start();
        }

        private void ResetOsdTimer()
        {
            _osdHideTimer?.Stop();
            _osdHideTimer?.Start();
        }

        private void TogglePlayPause()
        {
            if (_useNativeEngine)
            {
                if (_nativePlayer == null) return;
                if (_nativePlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
                    _nativePlayer.Pause();
                else
                    _nativePlayer.Play();
            }
            else
            {
                if (_mediaPlayer == null) return;
                if (_mediaPlayer.IsPlaying)
                    _mediaPlayer.Pause();
                else
                    _mediaPlayer.Play();
            }
            ResetOsdTimer();
        }

        private void SeekBy(long deltaMs)
        {
            if (_useNativeEngine)
            {
                if (_nativePlayer == null || !_nativePlayer.PlaybackSession.CanSeek) return;
                long dur = GetCurrentDurationMs();
                long target = Math.Max(0, Math.Min(dur > 0 ? dur : long.MaxValue, GetCurrentPositionMs() + deltaMs));
                _nativePlayer.PlaybackSession.Position = TimeSpan.FromMilliseconds(target);
            }
            else
            {
                if (_mediaPlayer == null || !_mediaPlayer.IsSeekable) return;
                long cur = Math.Max(0, _mediaPlayer.Time);
                long len = _mediaPlayer.Length;
                long target = cur + deltaMs;
                if (target < 0) target = 0;
                if (len > 0 && target > len) target = len;
                _mediaPlayer.Time = target;
            }
            ResetOsdTimer();
        }

        private void PlayPauseButton_Click(object sender, RoutedEventArgs e) => TogglePlayPause();
        private void SeekBack30_Click(object sender, RoutedEventArgs e) => SeekBy(-30000);
        private void SeekBack10_Click(object sender, RoutedEventArgs e) => SeekBy(-10000);
        private void SeekFwd10_Click(object sender, RoutedEventArgs e) => SeekBy(10000);
        private void SeekFwd30_Click(object sender, RoutedEventArgs e) => SeekBy(30000);

        private void SeekSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_updatingSlider) return;
            if (_useNativeEngine)
            {
                if (_nativePlayer == null || !_nativePlayer.PlaybackSession.CanSeek) return;
                _nativePlayer.PlaybackSession.Position = TimeSpan.FromMilliseconds((long)e.NewValue);
            }
            else
            {
                if (_mediaPlayer == null || !_mediaPlayer.IsSeekable) return;
                _mediaPlayer.Time = (long)e.NewValue;
            }
            ResetOsdTimer();
        }

        private void UpdateEngineButtonLabel()
        {
            EngineButton.Content = _useNativeEngine ? "Player: Native" : "Player: VLC";
        }

        private void UpdateBrightnessButtonLabel()
        {
            BrightnessButton.Content = $"Bright: {_brightnessPercent}%";
        }

        private void ApplyVlcBrightness()
        {
            if (_mediaPlayer == null) return;
            try
            {
                if (_brightnessPercent == 100)
                {
                    _mediaPlayer.SetAdjustInt(VideoAdjustOption.Enable, 0);
                }
                else
                {
                    float scale = _brightnessPercent / 100f;
                    float gamma = _brightnessPercent > 100
                        ? 1.0f + ((_brightnessPercent - 100) / 100f) * 0.65f
                        : 1.0f;
                    _mediaPlayer.SetAdjustInt(VideoAdjustOption.Enable, 1);
                    _mediaPlayer.SetAdjustFloat(VideoAdjustOption.Brightness, scale);
                    _mediaPlayer.SetAdjustFloat(VideoAdjustOption.Gamma, gamma);
                }
            }
            catch
            {
            }
        }

        private async void BrightnessButton_Click(object sender, RoutedEventArgs e)
        {
            int[] presets = { 100, 115, 130, 145, 85 };
            int idx = Array.IndexOf(presets, _brightnessPercent);
            _brightnessPercent = presets[(idx + 1) % presets.Length];
            UpdateBrightnessButtonLabel();

            SettingsService.Instance.Settings.VideoBrightnessPercent = _brightnessPercent;
            try
            {
                await SettingsService.Instance.SaveSettingsAsync();
            }
            catch
            {
            }

            if (_useNativeEngine && _brightnessPercent != 100)
            {
                SwitchToVlcFallback($"Applying {_brightnessPercent}% brightness in VLC...");
            }
            else if (!_useNativeEngine)
            {
                ApplyVlcBrightness();
                ShowSeekToast($"Brightness: {_brightnessPercent}%");
            }
            ResetOsdTimer();
        }

        private void SetKeepScreenAwake(bool active)
        {
            try
            {
                if (active && !_displayRequestActive)
                {
                    if (_displayRequest == null) _displayRequest = new DisplayRequest();
                    _displayRequest.RequestActive();
                    _displayRequestActive = true;
                }
                else if (!active && _displayRequestActive)
                {
                    _displayRequest?.RequestRelease();
                    _displayRequestActive = false;
                }
            }
            catch
            {
            }
        }

        private void EngineButton_Click(object sender, RoutedEventArgs e)
        {
            long currentMs = GetCurrentPositionMs();
            if (currentMs > 5000) _resumeOverrideMs = currentMs;

            _useNativeEngine = !_useNativeEngine;
            _playbackStarted = false;
            _appliedInitialSeek = false;
            _appliedDefaultTracks = false;
            _subtitlePreferenceApplied = false;
            _nativeFallbackTriggered = false;
            _nativeExternalSubRequested = false;

            CleanupNativeOnly();
            CleanupVlcOnly();
            UpdateEngineButtonLabel();
            UpdateFullscreenButtonLabel();
            TryStartPlayback();
        }

        private void AudioTracksButton_Click(object sender, RoutedEventArgs e)
        {
            var choices = new List<PlayerTrackChoice>();
            if (_useNativeEngine)
            {
                if (_nativeItem?.AudioTracks != null)
                {
                    for (int i = 0; i < _nativeItem.AudioTracks.Count; i++)
                    {
                        var t = _nativeItem.AudioTracks[i];
                        string label = !string.IsNullOrWhiteSpace(t.Label) ? t.Label
                            : (!string.IsNullOrWhiteSpace(t.Language) ? t.Language : $"Track {i + 1}");
                        choices.Add(new PlayerTrackChoice { Label = label, TrackId = i, IsAudio = true });
                    }
                }
            }
            else if (_mediaPlayer != null)
            {
                var tracks = _mediaPlayer.AudioTrackDescription;
                if (tracks != null)
                {
                    foreach (var t in tracks)
                    {
                        choices.Add(new PlayerTrackChoice { Label = t.Name, TrackId = t.Id, IsAudio = true });
                    }
                }
            }
            OpenTrackPanel("Audio Tracks", choices, showSubtitleSync: false);
        }

        private void SubtitlesButton_Click(object sender, RoutedEventArgs e)
        {
            var choices = new List<PlayerTrackChoice>
            {
                new PlayerTrackChoice { Label = "Off (Disable Subtitles)", DisableSubtitles = true }
            };

            if (_useNativeEngine)
            {
                if (_nativeItem?.TimedMetadataTracks != null)
                {
                    for (int i = 0; i < _nativeItem.TimedMetadataTracks.Count; i++)
                    {
                        var t = _nativeItem.TimedMetadataTracks[i];
                        if (t.TimedMetadataKind != TimedMetadataKind.Subtitle && t.TimedMetadataKind != TimedMetadataKind.Caption)
                            continue;
                        string label = !string.IsNullOrWhiteSpace(t.Label) ? t.Label
                            : (!string.IsNullOrWhiteSpace(t.Language) ? t.Language : $"Subtitle {i + 1}");
                        choices.Add(new PlayerTrackChoice { Label = $"Track: {label}", TrackId = i });
                    }
                }
            }
            else if (_mediaPlayer != null)
            {
                var embedded = _mediaPlayer.SpuDescription;
                if (embedded != null)
                {
                    foreach (var t in embedded.Where(x => x.Id != -1))
                    {
                        choices.Add(new PlayerTrackChoice { Label = $"Embedded: {t.Name}", TrackId = t.Id });
                    }
                }
            }

            foreach (var ext in _externalSubtitles.Take(40))
            {
                choices.Add(new PlayerTrackChoice { Label = $"Addon: {ext.DisplayLabel}", ExternalSubUrl = ext.Url });
            }

            OpenTrackPanel("Subtitles", choices, showSubtitleSync: true);
        }

        private async void OpenTrackPanel(string title, List<PlayerTrackChoice> choices, bool showSubtitleSync)
        {
            TrackPanelTitle.Text = title;
            SubtitleSyncBar.Visibility = showSubtitleSync ? Visibility.Visible : Visibility.Collapsed;
            UpdateSubtitleSyncLabel();
            TrackPanelList.ItemsSource = choices;
            OsdOverlay.IsHitTestVisible = false;
            TrackPanel.Visibility = Visibility.Visible;
            _osdHideTimer?.Stop();

            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    if (choices != null && choices.Count > 0)
                    {
                        TrackPanelList.Focus(FocusState.Programmatic);
                    }
                    else
                    {
                        CloseTrackPanelButton.Focus(FocusState.Programmatic);
                    }
                });
            }
            catch
            {
            }
        }

        private void CloseTrackPanel()
        {
            TrackPanel.Visibility = Visibility.Collapsed;
            OsdOverlay.IsHitTestVisible = true;
            PlayPauseButton.Focus(FocusState.Programmatic);
            ResetOsdTimer();
        }

        private async void TrackPanelList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (!(e.ClickedItem is PlayerTrackChoice choice)) return;

            if (_useNativeEngine)
            {
                if (_nativeItem == null) return;
                if (choice.DisableSubtitles)
                {
                    _subtitlePreferenceApplied = true;
                    ClearNativeSubtitleOverlay();
                    for (int i = 0; i < _nativeItem.TimedMetadataTracks.Count; i++)
                    {
                        _nativeItem.TimedMetadataTracks.SetPresentationMode((uint)i, TimedMetadataTrackPresentationMode.Disabled);
                    }
                }
                else if (choice.IsAudio && choice.TrackId.HasValue && choice.TrackId.Value >= 0 && choice.TrackId.Value < _nativeItem.AudioTracks.Count)
                {
                    _nativeItem.AudioTracks.SelectedIndex = choice.TrackId.Value;
                }
                else if (choice.TrackId.HasValue && choice.TrackId.Value >= 0 && choice.TrackId.Value < _nativeItem.TimedMetadataTracks.Count)
                {
                    _subtitlePreferenceApplied = true;
                    SelectNativeSubtitleTrack(choice.TrackId.Value);
                }
                else if (!string.IsNullOrWhiteSpace(choice.ExternalSubUrl) && _nativeSource != null &&
                         Uri.TryCreate(choice.ExternalSubUrl, UriKind.Absolute, out var subUri))
                {
                    _subtitlePreferenceApplied = true;
                    var tts = TimedTextSource.CreateFromUri(subUri);
                    tts.Resolved += (s, ev) =>
                    {
                        if (ev.Error == null && ev.Tracks.Count > 0)
                        {
                            ev.Tracks[0].Label = choice.Label;
                            RunOnUiSafe(() =>
                            {
                                if (_nativeItem == null) return;
                                int targetIdx = _nativeItem.TimedMetadataTracks.Count - 1;
                                SelectNativeSubtitleTrack(targetIdx);
                            });
                        }
                    };
                    _nativeSource.ExternalTimedTextSources.Add(tts);
                }
            }
            else if (_mediaPlayer != null)
            {
                if (choice.DisableSubtitles)
                {
                    _subtitlePreferenceApplied = true;
                    _mediaPlayer.SetSpu(-1);
                }
                else if (choice.IsAudio && choice.TrackId.HasValue)
                {
                    _mediaPlayer.SetAudioTrack(choice.TrackId.Value);
                }
                else if (choice.TrackId.HasValue)
                {
                    _subtitlePreferenceApplied = true;
                    _mediaPlayer.SetSpu(choice.TrackId.Value);
                }
                else if (!string.IsNullOrWhiteSpace(choice.ExternalSubUrl))
                {
                    _subtitlePreferenceApplied = true;
                    string subUri = await DownloadAndSanitizeExternalSubtitleAsync(choice.ExternalSubUrl);
                    if (!_disposed && _mediaPlayer != null && !string.IsNullOrWhiteSpace(subUri))
                    {
                        _mediaPlayer.AddSlave(MediaSlaveType.Subtitle, subUri, true);
                    }
                }
            }

            CloseTrackPanel();
        }

        private void CloseTrackPanel_Click(object sender, RoutedEventArgs e)
        {
            CloseTrackPanel();
        }

        private void AspectButton_Click(object sender, RoutedEventArgs e)
        {
            string[] ratios = { null, "16:9", "21:9", "4:3" };
            string[] labels = { "Aspect: Fit", "Aspect: 16:9", "Aspect: 21:9", "Aspect: 4:3" };
            Stretch[] stretches = { Stretch.Uniform, Stretch.UniformToFill, Stretch.Fill, Stretch.Uniform };
            _aspectModeIndex = (_aspectModeIndex + 1) % ratios.Length;
            if (_useNativeEngine)
            {
                NativeVideoView.Stretch = stretches[_aspectModeIndex];
            }
            else if (_mediaPlayer != null)
            {
                _mediaPlayer.AspectRatio = ratios[_aspectModeIndex];
            }
            AspectButton.Content = labels[_aspectModeIndex];
        }

        private void FullscreenButton_Click(object sender, RoutedEventArgs e)
        {
            ToggleFullscreen();
            ResetOsdTimer();
        }

        private void ToggleFullscreen()
        {
            try
            {
                var view = Windows.UI.ViewManagement.ApplicationView.GetForCurrentView();
                if (view.IsFullScreenMode)
                    view.ExitFullScreenMode();
                else
                    view.TryEnterFullScreenMode();
                UpdateFullscreenButtonLabel();
            }
            catch
            {
            }
        }

        private void UpdateFullscreenButtonLabel()
        {
            try
            {
                bool isFull = Windows.UI.ViewManagement.ApplicationView.GetForCurrentView().IsFullScreenMode;
                FullscreenButton.Content = isFull ? "🗗 Windowed" : "⛶ Fullscreen";
            }
            catch
            {
            }
        }

        private void UpdateNextEpisodeButton()
        {
            NextEpisodeButton.Visibility = TryGetNextEpisode(out _) ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool TryGetNextEpisode(out VideoEpisode next)
        {
            next = null;
            if (_args?.Meta?.Videos == null || !_args.Season.HasValue || !_args.EpisodeNumber.HasValue)
                return false;

            var ordered = _args.Meta.Videos
                .Where(v => v.Season.HasValue && v.Episode.HasValue && v.Season.Value > 0)
                .OrderBy(v => v.Season.Value)
                .ThenBy(v => v.Episode.Value)
                .ToList();

            int idx = ordered.FindIndex(v => v.Id == _args.VideoId);
            if (idx >= 0 && idx + 1 < ordered.Count)
            {
                next = ordered[idx + 1];
                return true;
            }
            return false;
        }

        private void NextEpisodeButton_Click(object sender, RoutedEventArgs e)
        {
            NavigateToNextEpisode();
        }

        private void UpNextPlayNow_Click(object sender, RoutedEventArgs e)
        {
            NavigateToNextEpisode();
        }

        private void UpNextDismiss_Click(object sender, RoutedEventArgs e)
        {
            DismissUpNext();
        }

        private void DismissUpNext()
        {
            _upNextDismissed = true;
            UpNextOverlay.Visibility = Visibility.Collapsed;
        }

        private void NavigateToNextEpisode()
        {
            UpNextOverlay.Visibility = Visibility.Collapsed;
            if (TryGetNextEpisode(out var nextEp))
            {
                MainShellPage.Current.NavigateToStreams(new StreamNavigationArgs
                {
                    Meta = _args.Meta,
                    Episode = nextEp,
                    VideoId = nextEp.Id,
                    ContentType = _args.ContentType,
                    Title = _args.Title,
                    EpisodeTitle = nextEp.Title,
                    Season = nextEp.Season,
                    EpisodeNumber = nextEp.Episode
                });
            }
        }

        private void UpdateUpNextCountdown(long timeMs, long lenMs)
        {
            if (_disposed || _upNextDismissed || !SettingsService.Instance.Settings.AutoPlayNextEpisode)
                return;
            if (lenMs < 60000) return;

            long remainingMs = lenMs - timeMs;
            if (!_nextEpisodePreloaded && remainingMs <= 60000 && remainingMs > 5000 && TryGetNextEpisode(out var preloadEp))
            {
                _nextEpisodePreloaded = true;
                _ = PreloadNextEpisodeStreamsAsync(preloadEp);
            }

            if (!_upNextShown)
            {
                if (remainingMs <= 30000 && remainingMs > 2000 && IsCurrentlyPlaying() && TryGetNextEpisode(out var nextEp))
                {
                    _upNextShown = true;
                    _upNextCountdownSeconds = 10;
                    UpNextTitleText.Text = $"S{nextEp.Season:D2}E{nextEp.Episode:D2} • {nextEp.Title}";
                    UpNextCountdownText.Text = $"UP NEXT IN {_upNextCountdownSeconds}s";
                    UpNextOverlay.Visibility = Visibility.Visible;
                    if (OsdOverlay.Visibility == Visibility.Collapsed && TrackPanel.Visibility == Visibility.Collapsed)
                    {
                        UpNextPlayNowButton.Focus(FocusState.Programmatic);
                    }
                }
            }
            else if (UpNextOverlay.Visibility == Visibility.Visible && IsCurrentlyPlaying())
            {
                _upNextCountdownSeconds--;
                if (_upNextCountdownSeconds <= 0)
                {
                    NavigateToNextEpisode();
                }
                else
                {
                    UpNextCountdownText.Text = $"UP NEXT IN {_upNextCountdownSeconds}s";
                }
            }
        }

        private async Task PreloadNextEpisodeStreamsAsync(VideoEpisode nextEp)
        {
            if (nextEp == null || string.IsNullOrWhiteSpace(nextEp.Id) || _args == null) return;
            try
            {
                if (StreamSelectionPage.HasCachedStreams(_args.ContentType, nextEp.Id))
                    return;

                var groups = await AddonService.Instance.GetStreamsAsync(_args.ContentType, nextEp.Id);
                if (groups != null && groups.Any(g => g.Streams != null && g.Streams.Count > 0))
                {
                    StreamSelectionPage.CacheStreams(_args.ContentType, nextEp.Id, groups);
                }
            }
            catch
            {
            }
        }

        private void UpdateSubtitleSyncLabel()
        {
            double sec = _subtitleDelayMs / 1000.0;
            string sign = sec > 0 ? "+" : string.Empty;
            SubtitleSyncLabel.Text = $"Subtitle Sync: {sign}{sec:0.0}s";
        }

        private void ApplyVlcSubtitleDelay()
        {
            if (_mediaPlayer == null) return;
            try
            {
                _mediaPlayer.SetSpuDelay(_subtitleDelayMs * 1000L);
            }
            catch
            {
            }
        }

        private void AdjustSubtitleDelay(long deltaMs)
        {
            _subtitleDelayMs = deltaMs == 0 ? 0 : Math.Max(-30000, Math.Min(30000, _subtitleDelayMs + deltaMs));
            UpdateSubtitleSyncLabel();

            if (_useNativeEngine && _subtitleDelayMs != 0)
            {
                CloseTrackPanel();
                SwitchToVlcFallback($"Applying subtitle sync ({_subtitleDelayMs / 1000.0:+0.0;-0.0;0.0}s) in VLC...");
                return;
            }

            ApplyVlcSubtitleDelay();
            ShowSeekToast($"Subtitle Sync: {_subtitleDelayMs / 1000.0:+0.0;-0.0;0.0}s");
        }

        private void SubSyncMinus_Click(object sender, RoutedEventArgs e) => AdjustSubtitleDelay(-500);
        private void SubSyncReset_Click(object sender, RoutedEventArgs e) => AdjustSubtitleDelay(0);
        private void SubSyncPlus_Click(object sender, RoutedEventArgs e) => AdjustSubtitleDelay(500);

        private async Task TryEnableHdmiHdrModeAsync(StreamItem stream)
        {
            if (stream == null || (!stream.HasDolbyVision && !stream.HasHdr10))
                return;

            try
            {
                var hdmi = HdmiDisplayInformation.GetForCurrentView();
                if (hdmi == null) return;

                var current = hdmi.GetCurrentDisplayMode();
                var supported = hdmi.GetSupportedDisplayModes();
                if (current == null || supported == null || supported.Count == 0)
                    return;

                HdmiDisplayMode bestMode = null;
                HdmiDisplayHdrOption hdrOption = HdmiDisplayHdrOption.None;

                if (stream.HasDolbyVision)
                {
                    bestMode = supported.FirstOrDefault(m =>
                        m.ResolutionWidthInRawPixels == current.ResolutionWidthInRawPixels &&
                        m.ResolutionHeightInRawPixels == current.ResolutionHeightInRawPixels &&
                        m.IsDolbyVisionLowLatencySupported);
                    if (bestMode != null)
                    {
                        hdrOption = HdmiDisplayHdrOption.DolbyVisionLowLatency;
                    }
                }

                if (bestMode == null && stream.HasHdr10)
                {
                    bestMode = supported.FirstOrDefault(m =>
                        m.ResolutionWidthInRawPixels == current.ResolutionWidthInRawPixels &&
                        m.ResolutionHeightInRawPixels == current.ResolutionHeightInRawPixels &&
                        (m.Is2086MetadataSupported || m.ColorSpace == HdmiDisplayColorSpace.BT2020));
                    if (bestMode != null)
                    {
                        hdrOption = HdmiDisplayHdrOption.Eotf2084;
                    }
                }

                if (bestMode != null && hdrOption != HdmiDisplayHdrOption.None)
                {
                    _originalHdmiMode = current;
                    bool switched = await hdmi.RequestSetCurrentDisplayModeAsync(bestMode, hdrOption);
                    _hdmiModeSwitched = switched;
                }
            }
            catch
            {
            }
        }

        private async Task RestoreHdmiDisplayModeAsync()
        {
            if (!_hdmiModeSwitched || _originalHdmiMode == null)
                return;

            _hdmiModeSwitched = false;
            try
            {
                var hdmi = HdmiDisplayInformation.GetForCurrentView();
                if (hdmi != null)
                {
                    await hdmi.RequestSetCurrentDisplayModeAsync(_originalHdmiMode, HdmiDisplayHdrOption.EotfSdr);
                }
            }
            catch
            {
            }
            finally
            {
                _originalHdmiMode = null;
            }
        }

        private void ExitPlayerButton_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current.GoBack();
        }

        private void CleanupNativeOnly()
        {
            try
            {
                _nativeVideoWatchdogTimer?.Stop();
                _nativeMediaOpened = false;
                _nativeTrackHandlersAttached = false;
                ClearNativeSubtitleOverlay();
                foreach (var track in _attachedNativeSubTracks)
                {
                    try
                    {
                        track.CueEntered -= NativeSubtitleTrack_CueEntered;
                        track.CueExited -= NativeSubtitleTrack_CueExited;
                    }
                    catch
                    {
                    }
                }
                _attachedNativeSubTracks.Clear();
                if (_nativePlayer != null)
                {
                    _nativePlayer.Pause();
                    NativeVideoView.SetMediaPlayer(null);
                    _nativePlayer.Dispose();
                    _nativePlayer = null;
                }
                _nativeItem = null;
                _nativeSource?.Dispose();
                _nativeSource = null;
            }
            catch
            {
            }
        }

        private void CleanupVlcOnly()
        {
            try
            {
                if (_mediaPlayer != null)
                {
                    _mediaPlayer.Stop();
                    VideoView.MediaPlayer = null;
                    _mediaPlayer.Dispose();
                    _mediaPlayer = null;
                }
                _currentMedia?.Dispose();
                _currentMedia = null;
                _libVLC?.Dispose();
                _libVLC = null;
            }
            catch
            {
            }
        }

        private void CleanupPlayer()
        {
            SetKeepScreenAwake(false);
            _progressTimer?.Stop();
            _osdHideTimer?.Stop();
            _seekToastTimer?.Stop();
            CleanupNativeOnly();
            CleanupVlcOnly();
        }

        private static string FormatTime(long ms)
        {
            var ts = TimeSpan.FromMilliseconds(ms);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
        }
    }
}
