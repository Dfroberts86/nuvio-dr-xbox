using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Platforms.Windows;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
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
        public string LanguageKey { get; set; }
        public bool IsPreferredLanguage { get; set; }
        public string TrackName { get; set; }
        public string TrackLanguage { get; set; }
        public bool IsChapter { get; set; }
        public long ChapterStartMs { get; set; }
        public VideoEpisode Episode { get; set; }
    }

    public sealed class DownloadedSubtitleFile
    {
        public string UriString { get; set; }
        public string LocalPath { get; set; }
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
        private bool _engineFallbackUsed;
        private bool _playbackErrorActive;
        private bool _vlcHasPlayed;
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
        private int _userSelectedNativeAudioIndex = -1;
        private string _userAudioName;
        private string _userAudioLanguage;
        private int _userAudioIndex = -1;
        private string _userSubtitleName;
        private string _userSubtitleLanguage;
        private string _userSubtitleExternalUrl;
        private bool _userSubtitlesOff;
        private int _userSubtitleIndex = -1;
        private bool _subtitlePreferenceApplied;
        private bool _scrobbledStart;
        private long _lastProgressSaveTickMs;
        private long _lastDisplayedSecond = -1;
        private long _lastPointerWakeTickMs;
        private long _pausedAtMs;
        private const long LongPauseResyncThresholdMs = 20000;

        private long _resumeOverrideMs;
        private static readonly HttpClient _subHttp = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(12));

        private int _aspectModeIndex;
        private long _subtitleDelayMs;
        private long _audioDelayMs;
        private string _currentSubtitleLanguageKey = string.Empty;
        private List<ChapterDescription> _vlcChapters = new List<ChapterDescription>();
        private long _introStartMs = -1;
        private long _creditsStartMs = -1;
        private long _creditsEndMs = -1;
        private long _postCreditsEndMs = -1;
        private static readonly Regex OpeningChapterRegex = new Regex(@"^\s*(op(ening)?)(\s*(credits|theme))?\s*\d*(\s*[-:|(""\u2013\u2014]\s*.*)?\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex EndingChapterRegex = new Regex(@"^\s*(ed|ending)(\s*(credits|theme))?\s*\d*(\s*[-:|(""\u2013\u2014]\s*.*)?\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex CreditsChapterRegex = new Regex(@"^\s*(end|closing)?\s*credits\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex IntroChapterRegex = new Regex(@"^\s*intro\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex PostCreditsChapterRegex = new Regex(@"(post|mid|after)[\s-]credits", RegexOptions.IgnoreCase);
        private bool _autoSkippedIntro;
        private bool _autoSkippedOutro;
        private long _introEndMs = -1;
        private int _chapterProbeAttempts;
        private string _pendingVlcExternalSubtitleUrl;
        private string _vlcAppliedExternalSubUrl;
        private bool _assVlcSwitchRequested;
        private bool _episodePickerActive;
        private List<PlayerTrackChoice> _episodePickerChoices = new List<PlayerTrackChoice>();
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
        private int _nativeCueDiagCount;
        private readonly HashSet<string> _nativeAppliedExternalSubUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<IMediaCue> _activeNativeCues = new List<IMediaCue>();
        private List<NuvioXbox.Models.SubtitleTrack> _externalSubtitles = new List<NuvioXbox.Models.SubtitleTrack>();
        private CancellationTokenSource _autoSyncCts;
        private int _subtitleEditGeneration;
        private string _activeExternalSubtitleUrl = string.Empty;
        private string _activeExternalSubtitlePath = string.Empty;
        private List<SubtitleAutoSync.Cue> _activeExternalSubtitleCues = new List<SubtitleAutoSync.Cue>();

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
            _engineFallbackUsed = false;
            _playbackErrorActive = false;
            _vlcHasPlayed = false;
            _userSelectedNativeAudioIndex = -1;
            _userAudioName = null;
            _userAudioLanguage = null;
            _userAudioIndex = -1;
            _userSubtitleName = null;
            _userSubtitleLanguage = null;
            _userSubtitleExternalUrl = null;
            _userSubtitlesOff = false;
            _userSubtitleIndex = -1;
            _subtitlePreferenceApplied = false;
            _nativeFallbackTriggered = false;
            _nativeExternalSubRequested = false;
            _nativeAppliedExternalSubUrls.Clear();
            CancelSubtitleAutoSync();
            _subtitleEditGeneration++;
            _activeExternalSubtitleUrl = string.Empty;
            _activeExternalSubtitlePath = string.Empty;
            _activeExternalSubtitleCues = new List<SubtitleAutoSync.Cue>();
            _lastProgressSaveTickMs = 0;
            _pausedAtMs = 0;
            _resumeOverrideMs = 0;
            _subtitleDelayMs = 0;
            _audioDelayMs = Math.Max(-30000, Math.Min(30000, SettingsService.Instance.Settings.AudioDelayMs));
            _currentSubtitleLanguageKey = string.Empty;
            _vlcChapters.Clear();
            _introStartMs = -1;
            _introEndMs = -1;
            _creditsStartMs = -1;
            _creditsEndMs = -1;
            _postCreditsEndMs = -1;
            _autoSkippedIntro = false;
            _autoSkippedOutro = false;
            _chapterProbeAttempts = 0;
            _pendingVlcExternalSubtitleUrl = null;
            _vlcAppliedExternalSubUrl = null;
            _assVlcSwitchRequested = false;
            _episodePickerActive = false;
            _episodePickerChoices.Clear();
            EpisodeSearchBox.Visibility = Visibility.Collapsed;
            SkipIntroButton.Visibility = Visibility.Collapsed;
            ChaptersButton.Visibility = Visibility.Collapsed;
            PlayerTrackBadgeText.Text = string.Empty;
            PlayerTrackBadgeText.Visibility = Visibility.Collapsed;
            _upNextShown = false;
            _upNextDismissed = false;
            _nextEpisodePreloaded = false;
            _upNextCountdownSeconds = 0;
            _originalHdmiMode = null;
            _hdmiModeSwitched = false;
            ClearNativeSubtitleOverlay();
            ApplyNativeSubtitleStyle();
            DetectSystemLanguagePreference();
            UpNextOverlay.Visibility = Visibility.Collapsed;
            UpdateSubtitleSyncLabel();

            _args = e.Parameter as PlayerNavigationArgs;
            if (_args == null) return;

            var proxyHeaders = _args.Stream?.BehaviorHints?.ProxyHeaders?.Request;
            bool hasProxyHeaders = proxyHeaders != null && proxyHeaders.Any(kv => !string.IsNullOrWhiteSpace(kv.Value));
            bool isLocalP2P = TorrentStreamingService.IsLocalTorrentUrl(_args.StreamUrl);
            if (isLocalP2P)
            {
                TorrentStreamingService.Instance.FirstByteTimeout += OnP2PFirstByteTimeout;
            }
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
                // Auto: VLC is the default player (better track switching,
                // subtitle sync, and format handling on Xbox); Native is the
                // automatic backup if VLC fails to start.
                _useNativeEngine = false;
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
            UpdateTrackBadges();

            UpdateNextEpisodeButton();
            _ = LoadExternalSubtitlesAsync();

            _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _progressTimer.Tick += ProgressTimer_Tick;
            _progressTimer.Start();

            _osdHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _osdHideTimer.Tick += (s, ev) =>
            {
                _osdHideTimer.Stop();
                if (_disposed) return;

                // Never hide while a track panel is open; re-check in 5s.
                if (TrackPanel.Visibility == Visibility.Visible)
                {
                    _osdHideTimer.Start();
                    return;
                }

                if (IsCurrentlyPlaying())
                {
                    HideOsdKeepFocus();
                }
                else if (!_playbackStarted || BufferingPanel.Visibility == Visibility.Visible)
                {
                    // Still starting/buffering: re-arm so auto-hide is measured
                    // from actual playback start (Playing handlers also reset
                    // the timer), instead of expiring once before Playing.
                    _osdHideTimer.Start();
                }
                // Paused: keep controls visible (standard player behaviour);
                // TogglePlayPause / Playing handlers re-arm on resume.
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
            CancelSubtitleAutoSync();
            try { TorrentStreamingService.Instance.FirstByteTimeout -= OnP2PFirstByteTimeout; } catch { }
            try
            {
                await SaveProgressAsync(isStopping: true);
            }
            catch
            {
            }
            try { Services.P2PDiagnostics.LogMemory("[player] before cleanup"); } catch { }
            CleanupPlayer();
            try { Services.P2PDiagnostics.LogMemory("[player] after cleanup"); } catch { }
            if (TorrentStreamingService.IsLocalTorrentUrl(_args?.StreamUrl))
            {
                await TorrentStreamingService.Instance.StopAsync();
            }
            await RestoreHdmiDisplayModeAsync();
            try
            {
                Services.P2PDiagnostics.LogMemory("[player] leave after stop");
                Services.P2PDiagnostics.TrimMemoryIfUnderPressure("[player] leave", includeMedium: true);
                Services.P2PDiagnostics.LogMemory("[player] leave done");
            }
            catch
            {
            }
        }

        private void OnP2PFirstByteTimeout(object sender, EventArgs e)
        {
            RunOnUiSafe(() =>
            {
                try
                {
                    if (_disposed || _args == null) return;
                    if (!TorrentStreamingService.IsLocalTorrentUrl(_args.StreamUrl)) return;
                    if (_vlcHasPlayed || _nativeMediaOpened) return;
                    Services.P2PDiagnostics.Log("[player] P2P no-first-byte timeout -> auto-fallback");
                    StreamSelectionPage.RequestAutoFallbackAfterFailure(_args.Stream, _args.VideoId, _args.ContentType);
                    MainShellPage.Current?.GoBack();
                }
                catch (Exception ex)
                {
                    Services.P2PDiagnostics.LogException("[player] P2P timeout handler failed", ex);
                }
            });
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
                ShowPlaybackError("Unsupported or invalid stream URL. Press Back to choose another stream.");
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
                _nativeAppliedExternalSubUrls.Clear();

                VideoView.Visibility = Visibility.Collapsed;
                NativeVideoView.Visibility = Visibility.Visible;
                ChaptersButton.Visibility = Visibility.Collapsed;
                SkipIntroButton.Visibility = Visibility.Collapsed;
                BufferingPanel.Visibility = Visibility.Visible;
                BufferingText.Text = "Loading stream (Xbox Hardware Player)...";
                if (TorrentStreamingService.IsLocalTorrentUrl(streamUri.AbsoluteUri))
                {
                    TorrentStreamingService.Instance.LogPlaybackEvent("player: native start requested");
                }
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
                    // Start paused: the preferred audio track is selected in
                    // MediaOpened (while Paused) before the first Play.
                    // SelectedIndex changes made before/during Opening are
                    // ignored by MediaPlayer (track 0 renders regardless).
                    AutoPlay = false,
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
                _playbackErrorActive = false;
                TorrentStreamingService.Instance.LogPlaybackEvent("player: native player MediaOpened");
                ApplyNativeDefaultTracks();
                ValidateNativeTracks();
                UpdateTrackBadges();
                if (_nativeFallbackTriggered || !_useNativeEngine || _nativePlayer == null)
                    return;

                // ApplyNativeDefaultTracks above made the single audio
                // assignment while Paused (pre-play). Give the pipeline a
                // beat to commit it before the first Play.
                if (_nativeItem?.AudioTracks != null && _nativeItem.AudioTracks.Count > 1)
                {
                    bool hasPref = false;
                    int pref = FindNativeAudioIndexForChoice();
                    if (pref >= 0)
                    {
                        hasPref = true;
                    }
                    else
                    {
                        pref = FindPreferredNativeAudioIndex(out hasPref);
                    }
                    if (hasPref && pref > 0)
                    {
                        TorrentStreamingService.Instance.LogPlaybackEvent(
                            $"player: native audio pre-play settled index={pref} readback={_nativeItem.AudioTracks.SelectedIndex} state={_nativePlayer.PlaybackSession.PlaybackState}");
                        await Task.Delay(500);
                        if (_disposed || _nativePlayer == null) return;
                    }
                }

                // First Play only now, after the pre-play selection above.
                _nativePlayer.Play();

                var session = _nativePlayer.PlaybackSession;
                if (session.NaturalVideoWidth == 0 || session.NaturalVideoHeight == 0)
                {
                    _nativeVideoWatchdogTimer?.Stop();
                    _nativeVideoWatchdogTimer?.Start();
                }

                BufferingPanel.Visibility = Visibility.Collapsed;
                SetPlayPauseGlyph(true);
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
                SetPlayPauseGlyph(true);
                if (OsdOverlay.Visibility == Visibility.Visible && TrackPanel.Visibility == Visibility.Collapsed)
                {
                    ResetOsdTimer();
                }
            }
            else if (state == MediaPlaybackState.Paused)
            {
                SetKeepScreenAwake(false);
                SetPlayPauseGlyph(false);
            }
            else if (state == MediaPlaybackState.Buffering || state == MediaPlaybackState.Opening)
            {
                BufferingPanel.Visibility = Visibility.Visible;
            }
        }

        private void ShowPlaybackError(string message)
        {
            _playbackErrorActive = true;
            BufferingPanel.Visibility = Visibility.Visible;
            BufferingText.Text = message;
        }

        private void ReturnToCurrentEpisodeStreamsFromError()
        {
            var args = _args;
            if (args == null) return;
            var streamArgs = new StreamNavigationArgs
            {
                Meta = args.Meta,
                Episode = args.Episode,
                VideoId = args.VideoId,
                ContentType = args.ContentType,
                Title = args.Title,
                EpisodeTitle = args.EpisodeTitle,
                Season = args.Season,
                EpisodeNumber = args.EpisodeNumber,
                PreferredAddonName = args.Stream?.AddonName,
                PreferredBingeGroup = args.Stream?.BehaviorHints?.BingeGroup
            };
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try { MainShellPage.Current?.NavigateToStreams(streamArgs); } catch { }
            });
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
                ShowPlaybackError($"Playback error: {ev?.ErrorMessage ?? "Try another stream."} Press Back to choose another stream.");
            }
        }

        private void SwitchToVlcFallback(string message)
        {
            if (_disposed) return;
            if (_engineFallbackUsed)
            {
                ShowPlaybackError("Playback error. Press Back to choose another stream.");
                return;
            }
            _engineFallbackUsed = true;
            _playbackErrorActive = false;
            _vlcHasPlayed = false;
            long currentMs = GetCurrentPositionMs();
            if (currentMs > 5000) _resumeOverrideMs = currentMs;

            CleanupNativeOnly();
            _useNativeEngine = false;
            _playbackStarted = false;
            _appliedInitialSeek = false;
            _appliedDefaultTracks = false;
            _subtitlePreferenceApplied = false;
            _vlcAppliedExternalSubUrl = null;

            UpdateEngineButtonLabel();
            UpdateFullscreenButtonLabel();
            BufferingPanel.Visibility = Visibility.Visible;
            BufferingText.Text = message;
            NativeVideoView.Visibility = Visibility.Collapsed;
            VideoView.Visibility = Visibility.Visible;
            TryStartPlayback();
        }

        private bool SwitchToNativeFallback(string message)
        {
            if (_disposed || _engineFallbackUsed) return false;
            _engineFallbackUsed = true;
            _playbackErrorActive = false;

            long currentMs = GetCurrentPositionMs();
            if (currentMs > 5000) _resumeOverrideMs = currentMs;

            CleanupVlcOnly();
            _useNativeEngine = true;
            _playbackStarted = false;
            _appliedInitialSeek = false;
            _appliedDefaultTracks = false;
            _subtitlePreferenceApplied = false;
            _vlcAppliedExternalSubUrl = null;
            _vlcHasPlayed = false;

            UpdateEngineButtonLabel();
            UpdateFullscreenButtonLabel();
            BufferingPanel.Visibility = Visibility.Visible;
            BufferingText.Text = message;
            VideoView.Visibility = Visibility.Collapsed;
            NativeVideoView.Visibility = Visibility.Visible;
            TryStartPlayback();
            return true;
        }

        private void StartVlcPlayback(Uri streamUri)
        {
            _vlcAppliedExternalSubUrl = null;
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
                int bufferSettingMs = Math.Max(1000, Math.Min(30000,
                    SettingsService.Instance.Settings.NetworkBufferSeconds * 1000));
                int netCacheMs = isLocalP2PStream ? 2500 : bufferSettingMs;
                if (isLocalP2PStream)
                {
                    TorrentStreamingService.Instance.LogPlaybackEvent($"player: VLC start requested (network-caching={netCacheMs} ms)");
                }
                var options = new List<string>(_swapChainOptions ?? Array.Empty<string>())
                {
                    $"--audio-language={_systemLangVlcArg}",
                    $"--sub-language={_systemLangVlcArg}",
                    $"--network-caching={netCacheMs}",
                    "--file-caching=3000",
                    "--live-caching=3000",
                    "--no-spdif",
                    "--no-audio-time-stretch",
                    "--clock-jitter=0"
                };
                AppendVlcSubtitleStyleOptions(options);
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
                    AppendVlcSubtitleStyleOptions(swOptions);
                    _libVLC = new LibVLC(swOptions.ToArray());
                }

                _mediaPlayer = new VlcMediaPlayer(_libVLC);
                VideoView.MediaPlayer = _mediaPlayer;

                int lastBufferingPct = -1;
                _mediaPlayer.Playing += (s, ev) => RunOnUiSafe(OnVlcPlaying);
                _mediaPlayer.Paused += (s, ev) => RunOnUiSafe(() =>
                {
                    SetKeepScreenAwake(false);
                    SetPlayPauseGlyph(false);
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
                    if (!_vlcHasPlayed &&
                        SwitchToNativeFallback("VLC playback failed to start, switching to Native..."))
                        return;
                    ShowPlaybackError("Playback error. Press Back to choose another stream.");
                });
                _mediaPlayer.EndReached += (s, ev) => RunOnUiSafe(OnEndReached);

                _currentMedia = new Media(_libVLC, streamUri);
                bool isLocalP2P = TorrentStreamingService.IsLocalTorrentUrl(streamUri.AbsoluteUri);
                _currentMedia.AddOption($":network-caching={netCacheMs}");
                _currentMedia.AddOption(":http-reconnect");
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
                if (!SwitchToNativeFallback("VLC player failed to start, switching to Native..."))
                {
                    ShowPlaybackError($"Player failed to start: {ex.Message} Press Back to choose another stream.");
                }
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
                _playbackErrorActive = false;
                bool firstPlaying = !_vlcHasPlayed;
                _vlcHasPlayed = true;
                if (TorrentStreamingService.IsLocalTorrentUrl(_args?.StreamUrl))
                {
                    TorrentStreamingService.Instance.LogPlaybackEvent("player: VLC reported Playing");
                }
                SetKeepScreenAwake(true);
                // Re-applying sync values on every resume (VLC re-raises Playing
                // after pause/seek) can briefly disturb the audio output. Only
                // apply them on the first Playing event; manual controls still
                // call ApplyVlc*Delay directly.
                if (firstPlaying)
                {
                    ApplyVlcSubtitleDelay();
                    ApplyVlcAudioDelay();
                }
                BufferingPanel.Visibility = Visibility.Collapsed;
                SetPlayPauseGlyph(true);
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
                    // The full track list may not be populated yet at first
                    // Playing (especially over the network); retry the audio
                    // preference only until the preferred track is active.
                    for (int attempt = 0; attempt < 10 && !_disposed && _mediaPlayer != null; attempt++)
                    {
                        await Task.Delay(1000);
                        if (_disposed || _mediaPlayer == null) break;
                        if (ApplyVlcPreferredAudioTrack()) break;
                    }
                    if (!_disposed && _mediaPlayer != null)
                    {
                        ApplyVlcAudioDelay();
                    }
                }

                // Only probe chapters/runtime tracks once, on the initial Playing event.
                // VLC re-raises Playing after every seek; calling FullChapterDescriptions
                // (a native LibVLC call) again during a seek could crash the player.
                if (_chapterProbeAttempts == 0)
                {
                    _chapterProbeAttempts = 1;
                    RefreshVlcChapters();
                    UpdateTrackBadges();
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
                long endedDurationMs = GetCurrentDurationMs();
                await SaveProgressAsync(isStopping: true, ended: true);
                if (endedDurationMs >= 60000 && SettingsService.Instance.Settings.AutoPlayNextEpisode && TryGetNextEpisode(out var nextEp))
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
                        EpisodeNumber = nextEp.Episode,
                        PreferredAddonName = _args.Stream?.AddonName,
                        PreferredBingeGroup = _args.Stream?.BehaviorHints?.BingeGroup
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

        // Preference order: preferred+supported, then preferred (any
        // support), then first supported, then first track. Returns -1 when
        // there are no audio tracks.
        private int FindPreferredNativeAudioIndex(out bool hasPreferred)
        {
            hasPreferred = false;
            if (_nativeItem?.AudioTracks == null || _nativeItem.AudioTracks.Count == 0) return -1;

            int firstSupported = -1;
            int prefSupported = -1;
            int prefAny = -1;
            int firstAny = -1;
            for (int i = 0; i < _nativeItem.AudioTracks.Count; i++)
            {
                var t = _nativeItem.AudioTracks[i];
                var info = t?.SupportInfo;
                bool supported = info == null ||
                                 info.DecoderStatus == MediaDecoderStatus.FullySupported ||
                                 info.DecoderStatus == MediaDecoderStatus.Degraded;
                bool preferred = IsPreferredLanguageTrack(t.Language) || IsPreferredLanguageTrack(t.Label);
                if (firstAny < 0) firstAny = i;
                if (supported && firstSupported < 0) firstSupported = i;
                if (preferred && prefAny < 0) prefAny = i;
                if (supported && preferred && prefSupported < 0) prefSupported = i;
            }

            hasPreferred = prefAny >= 0;
            return prefSupported >= 0 ? prefSupported
                : (prefAny >= 0 ? prefAny
                : (firstSupported >= 0 ? firstSupported : firstAny));
        }

        // MediaPlayer ignores AudioTracks.SelectedIndex changes made while
        // Opening/Playing (renders track 0 regardless of the property value).
        // Setting it while the session is Paused is the documented workaround
        // (microsoft/WindowsAppSDK#4450): pause, set, resume.
        private async Task SetNativeAudioTrackAsync(int index)
        {
            if (_disposed || !_useNativeEngine || _nativeItem?.AudioTracks == null) return;
            if (index < 0 || index >= _nativeItem.AudioTracks.Count) return;
            var player = _nativePlayer;
            if (player == null) return;

            bool wasPlaying = player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            try
            {
                if (wasPlaying) player.Pause();
                for (int i = 0; i < 10 && wasPlaying; i++)
                {
                    if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused) break;
                    await Task.Delay(100);
                    if (_disposed || _nativePlayer != player) return;
                }

                _nativeItem.AudioTracks.SelectedIndex = index;
                TorrentStreamingService.Instance.LogPlaybackEvent(
                    $"player: native audio set index={index} readback={_nativeItem.AudioTracks.SelectedIndex} state={player.PlaybackSession.PlaybackState}");

                if (wasPlaying)
                {
                    // Stay paused briefly so the selection can commit before
                    // the pipeline resumes.
                    await Task.Delay(500);
                    if (_disposed || _nativePlayer != player) return;
                    player.Play();
                }
            }
            catch
            {
                try { if (wasPlaying) player.Play(); } catch { }
            }
        }

        private void ApplyNativeDefaultTracks()
        {
            if (_disposed || !_useNativeEngine || _nativeItem == null) return;
            try
            {
                // Audio selection is intentionally not applied during Opening:
                // MediaPlayer ignores SelectedIndex set before the session
                // leaves Opening. It is applied once in MediaOpened while
                // Paused, before the first Play.
                if (_nativeMediaOpened && _nativeItem.AudioTracks != null && _nativeItem.AudioTracks.Count > 1)
                {
                    int cur = _nativeItem.AudioTracks.SelectedIndex;
                    int savedAudio = FindNativeAudioIndexForChoice();
                    if (savedAudio >= 0)
                    {
                        _userSelectedNativeAudioIndex = savedAudio;
                        if (savedAudio != cur)
                        {
                            _nativeItem.AudioTracks.SelectedIndex = savedAudio;
                            TorrentStreamingService.Instance.LogPlaybackEvent(
                                $"player: native audio restored user choice index={savedAudio}");
                        }
                    }
                    else
                    {
                        // A manual Audio-panel choice must stick; never override it.
                        bool userPickedCurrent = _userSelectedNativeAudioIndex >= 0 &&
                            cur == _userSelectedNativeAudioIndex;
                        bool curIsPreferred = cur >= 0 && cur < _nativeItem.AudioTracks.Count &&
                            (IsPreferredLanguageTrack(_nativeItem.AudioTracks[cur].Language) || IsPreferredLanguageTrack(_nativeItem.AudioTracks[cur].Label));
                        if (!userPickedCurrent && !curIsPreferred)
                        {
                            int targetAudio = FindPreferredNativeAudioIndex(out bool hasPref);
                            if (!hasPref)
                            {
                                var trackInfo = new StringBuilder();
                                for (int i = 0; i < _nativeItem.AudioTracks.Count; i++)
                                {
                                    var t = _nativeItem.AudioTracks[i];
                                    trackInfo.Append($"[{i}] lang={t.Language} label={t.Label} status={t.SupportInfo?.DecoderStatus}; ");
                                }
                                TorrentStreamingService.Instance.LogPlaybackEvent(
                                    $"player: native audio NO preferred match cur={cur} tracks={trackInfo}");
                            }
                            if (targetAudio >= 0 && targetAudio != cur)
                            {
                                var trackInfo = new StringBuilder();
                                for (int i = 0; i < _nativeItem.AudioTracks.Count; i++)
                                {
                                    var t = _nativeItem.AudioTracks[i];
                                    trackInfo.Append($"[{i}] lang={t.Language} label={t.Label} status={t.SupportInfo?.DecoderStatus}; ");
                                }
                                TorrentStreamingService.Instance.LogPlaybackEvent(
                                    $"player: native audio cur={cur} -> target={targetAudio} tracks={trackInfo}");
                                _nativeItem.AudioTracks.SelectedIndex = targetAudio;
                            }
                        }
                    }
                }

                if (_nativeItem.TimedMetadataTracks != null)
                {
                    if (_userSubtitlesOff)
                    {
                        if (!_subtitlePreferenceApplied)
                        {
                            _subtitlePreferenceApplied = true;
                            ClearNativeSubtitleOverlay();
                            for (int i = 0; i < _nativeItem.TimedMetadataTracks.Count; i++)
                                _nativeItem.TimedMetadataTracks.SetPresentationMode((uint)i, TimedMetadataTrackPresentationMode.Disabled);
                        }
                        return;
                    }
                    if (!string.IsNullOrWhiteSpace(_userSubtitleExternalUrl))
                    {
                        if (!_subtitlePreferenceApplied)
                            ApplyNativeExternalSubtitleChoice(_userSubtitleExternalUrl, _userSubtitleLanguage, _userSubtitleName);
                        return;
                    }
                    if (!_subtitlePreferenceApplied)
                    {
                        int savedSubtitle = FindNativeSubtitleIndexForChoice();
                        if (savedSubtitle >= 0)
                        {
                            _subtitlePreferenceApplied = true;
                            SelectNativeSubtitleTrack(savedSubtitle);
                            var chosen = _nativeItem.TimedMetadataTracks[savedSubtitle];
                            LoadSubtitleOffsetFor(chosen.Language ?? chosen.Label);
                            return;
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
                        var chosen = _nativeItem.TimedMetadataTracks[prefIdx];
                        LoadSubtitleOffsetFor(chosen.Language ?? chosen.Label);
                        _subtitlePreferenceApplied = true;
                    }
                    else if (!_nativeExternalSubRequested && _nativeSource != null)
                    {
                        var prefExt = _externalSubtitles.FirstOrDefault(s =>
                            !string.IsNullOrWhiteSpace(s.Url) && IsPreferredLanguageTrack(s.Lang));
                        if (prefExt != null && IsAssOrSsaUrl(prefExt.Url))
                        {
                            if (_assVlcSwitchRequested) return;
                            _assVlcSwitchRequested = true;
                            _pendingVlcExternalSubtitleUrl = prefExt.Url;
                            _subtitlePreferenceApplied = false;
                            SwitchToVlcFallback("ASS/SSA subtitles render in VLC — switching player...");
                            return;
                        }
                        if (prefExt != null && Uri.TryCreate(prefExt.Url, UriKind.Absolute, out var subUri))
                        {
                            _nativeExternalSubRequested = true;
                            LoadSubtitleOffsetFor(prefExt.Lang);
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

        // Returns true when settled: preferred track already active, or no
        // preferred-language track exists. False means "retry later" (track
        // list not populated yet, or the switch has not taken effect yet).
        private bool ApplyVlcPreferredAudioTrack()
        {
            if (_disposed || _mediaPlayer == null) return true;
            try
            {
                var audioTracks = _mediaPlayer.AudioTrackDescription;
                if (audioTracks == null || audioTracks.Length == 0) return false;

                int savedAudioId = FindVlcAudioIdForChoice(audioTracks);
                if (savedAudioId != int.MinValue)
                {
                    if (_mediaPlayer.AudioTrack == savedAudioId) return true;
                    TorrentStreamingService.Instance.LogPlaybackEvent(
                        $"player: VLC restored user audio id={savedAudioId}");
                    _mediaPlayer.SetAudioTrack(savedAudioId);
                    return false;
                }

                var prefAudio = audioTracks.FirstOrDefault(t => t.Id != -1 && IsPreferredLanguageTrack(t.Name));
                if (prefAudio.Name == null) return true;

                var currentAudio = audioTracks.FirstOrDefault(t => t.Id == _mediaPlayer.AudioTrack);
                if (currentAudio.Name != null && currentAudio.Id == prefAudio.Id) return true;

                TorrentStreamingService.Instance.LogPlaybackEvent(
                    $"player: VLC preferred audio id={prefAudio.Id} name={prefAudio.Name}");
                _mediaPlayer.SetAudioTrack(prefAudio.Id);
                return false;
            }
            catch
            {
                return true;
            }
        }

        private void ApplyVlcDefaultEnglishTracks()
        {
            if (_disposed || _mediaPlayer == null) return;
            try
            {
                ApplyVlcPreferredAudioTrack();

                if (!_subtitlePreferenceApplied)
                {
                    if (_userSubtitlesOff)
                    {
                        _mediaPlayer.SetSpu(-1);
                        _subtitlePreferenceApplied = true;
                        return;
                    }
                    if (!string.IsNullOrWhiteSpace(_userSubtitleExternalUrl))
                    {
                        _ = ApplyVlcSavedExternalSubtitleAsync(_userSubtitleExternalUrl, _userSubtitleLanguage);
                        return;
                    }
                    int savedSpu = FindVlcSubtitleIdForChoice(_mediaPlayer.SpuDescription);
                    if (savedSpu != int.MinValue)
                    {
                        _mediaPlayer.SetSpu(savedSpu);
                        LoadSubtitleOffsetFor(_userSubtitleLanguage ?? _userSubtitleName);
                        _subtitlePreferenceApplied = true;
                        return;
                    }
                    if (!string.IsNullOrWhiteSpace(_pendingVlcExternalSubtitleUrl))
                    {
                        TryApplyVlcExternalEnglishSubtitle();
                        return;
                    }
                    var spuTracks = _mediaPlayer.SpuDescription;
                    if (spuTracks != null && spuTracks.Length > 0)
                    {
                        var prefSub = spuTracks.FirstOrDefault(t => t.Id != -1 && IsPreferredLanguageTrack(t.Name));
                        if (prefSub.Name != null)
                        {
                            _mediaPlayer.SetSpu(prefSub.Id);
                            LoadSubtitleOffsetFor(prefSub.Name);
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

        private async Task<bool> ApplyVlcExternalSubtitleAsync(string url, string languageKey)
        {
            if (_disposed || _mediaPlayer == null || string.IsNullOrWhiteSpace(url)) return false;
            if (string.Equals(_vlcAppliedExternalSubUrl, url, StringComparison.OrdinalIgnoreCase))
            {
                ApplyVlcSubtitleDelay();
                return true;
            }
            DownloadedSubtitleFile downloaded = await DownloadAndSanitizeExternalSubtitleFileAsync(url);
            if (downloaded == null || string.IsNullOrWhiteSpace(downloaded.UriString)) return false;
            if (_disposed || _mediaPlayer == null) return false;
            _mediaPlayer.AddSlave(MediaSlaveType.Subtitle, downloaded.UriString, true);
            _vlcAppliedExternalSubUrl = url;
            _activeExternalSubtitleUrl = url ?? string.Empty;
            _activeExternalSubtitlePath = downloaded.LocalPath ?? string.Empty;
            _activeExternalSubtitleCues = !string.IsNullOrWhiteSpace(downloaded.LocalPath)
                ? SubtitleAutoSync.ParseSubtitleFile(downloaded.LocalPath)
                : new List<SubtitleAutoSync.Cue>();
            CancelSubtitleAutoSync();
            _subtitleEditGeneration++;
            if (!string.IsNullOrWhiteSpace(languageKey)) LoadSubtitleOffsetFor(languageKey);
            ApplyVlcSubtitleDelay();
            if (_activeExternalSubtitleCues.Count >= 8 && !string.IsNullOrWhiteSpace(downloaded.LocalPath))
                StartSubtitleAutoSync(automatic: true);
            return true;
        }

        private async void TryApplyVlcExternalEnglishSubtitle()
        {
            if (_disposed || _mediaPlayer == null || _subtitlePreferenceApplied) return;
            try
            {
                string preferredUrl = _pendingVlcExternalSubtitleUrl;
                string languageKey = null;
                if (string.IsNullOrWhiteSpace(preferredUrl))
                {
                    var prefExt = _externalSubtitles.FirstOrDefault(s =>
                        !string.IsNullOrWhiteSpace(s.Url) && IsPreferredLanguageTrack(s.Lang));
                    if (prefExt == null) return;
                    preferredUrl = prefExt.Url;
                    languageKey = prefExt.Lang;
                }
                else
                {
                    var match = _externalSubtitles.FirstOrDefault(s => string.Equals(s.Url, preferredUrl, StringComparison.OrdinalIgnoreCase));
                    if (match != null) languageKey = match.Lang;
                }
                bool applied = await ApplyVlcExternalSubtitleAsync(preferredUrl, languageKey);
                if (applied)
                {
                    _pendingVlcExternalSubtitleUrl = null;
                    _subtitlePreferenceApplied = true;
                }
                else
                {
                    // Roll back cleanly: don't mark preference applied, clear the
                    // pending request so auto-apply doesn't loop, and tell the user.
                    _pendingVlcExternalSubtitleUrl = null;
                    RunOnUiSafe(() => ShowSeekToast("Subtitle download failed"));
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
                // Explicit preferred language (Settings) wins; legacy "eng"
                // default and "system" both follow the Xbox/PC system language.
                // Only an exact two-letter code counts as explicit: the
                // settings combo writes two-letter codes, and it displays
                // "System" for any unmatched legacy value (e.g. "it-IT") —
                // the player must agree with that display instead of
                // treating such a value as an explicit preference.
                string prefLang = SettingsService.Instance.Settings.PreferredSubtitleLanguage;
                string normalized = prefLang?.Trim().ToLowerInvariant() ?? string.Empty;
                bool isExplicitCode = normalized.Length == 2 &&
                    normalized.All(ch => ch >= 'a' && ch <= 'z');
                string tag = isExplicitCode
                    ? normalized
                    : GlobalizationPreferences.Languages?.FirstOrDefault();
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
            TorrentStreamingService.Instance.LogPlaybackEvent(
                $"player: language pref stored={SettingsService.Instance.Settings.PreferredSubtitleLanguage} tokens={_systemLangVlcArg}");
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

        private static string NormalizeTrackIdentity(string value)
            => Regex.Replace((value ?? string.Empty).Trim().ToLowerInvariant(), @"[\s\-_\(\)\[\]:/\.]+", " ").Trim();

        private static bool TrackIdentityMatches(string candName, string candLang, string wantedName, string wantedLang)
        {
            string cn = NormalizeTrackIdentity(candName);
            string cl = NormalizeTrackIdentity(candLang);
            string wn = NormalizeTrackIdentity(wantedName);
            string wl = NormalizeTrackIdentity(wantedLang);

            if (cn.Length > 0 && wn.Length > 0)
            {
                if (cn == wn) return true;
                if (wn.Length >= 4 && (cn.Contains(wn) || wn.Contains(cn))) return true;
            }
            if (cl.Length > 0 && wl.Length > 0)
            {
                if (cl == wl) return true;
                if (wl.Length >= 3 && (" " + cl + " ").Contains(" " + wl + " ")) return true;
            }
            if (cn.Length > 0 && wl.Length >= 2 && (" " + cn + " ").Contains(" " + wl + " "))
                return true;
            if (cl.Length > 0 && wn.Length >= 2 && (" " + cl + " ").Contains(" " + wn + " "))
                return true;
            return false;
        }

        private bool HasUserAudioChoice()
            => !string.IsNullOrWhiteSpace(_userAudioName)
                || !string.IsNullOrWhiteSpace(_userAudioLanguage)
                || _userAudioIndex >= 0;

        private void RememberAudioChoice(PlayerTrackChoice choice)
        {
            if (choice == null) return;
            _userAudioName = choice.TrackName;
            _userAudioLanguage = choice.TrackLanguage;
            _userAudioIndex = choice.TrackId ?? -1;
        }

        private void RememberSubtitleChoice(PlayerTrackChoice choice)
        {
            if (choice == null) return;
            if (choice.DisableSubtitles)
            {
                _userSubtitlesOff = true;
                _userSubtitleName = null;
                _userSubtitleLanguage = null;
                _userSubtitleExternalUrl = null;
                _userSubtitleIndex = -1;
                _pendingVlcExternalSubtitleUrl = null;
                return;
            }
            _userSubtitlesOff = false;
            _userSubtitleName = choice.TrackName;
            _userSubtitleLanguage = choice.TrackLanguage;
            if (!string.IsNullOrWhiteSpace(choice.ExternalSubUrl))
            {
                _userSubtitleExternalUrl = choice.ExternalSubUrl;
                _userSubtitleIndex = -1;
                _pendingVlcExternalSubtitleUrl = choice.ExternalSubUrl;
            }
            else
            {
                _userSubtitleExternalUrl = null;
                _userSubtitleIndex = choice.TrackId ?? -1;
            }
        }

        private int FindNativeAudioIndexForChoice()
        {
            var tracks = _nativeItem?.AudioTracks;
            if (tracks == null || tracks.Count == 0 || !HasUserAudioChoice()) return -1;
            for (int i = 0; i < tracks.Count; i++)
            {
                var t = tracks[i];
                if (TrackIdentityMatches(t.Label, t.Language, _userAudioName, _userAudioLanguage))
                    return i;
            }
            if (_userAudioIndex >= 0 && _userAudioIndex < tracks.Count) return _userAudioIndex;
            return -1;
        }

        private int FindVlcAudioIdForChoice(TrackDescription[] tracks)
        {
            if (tracks == null || tracks.Length == 0 || !HasUserAudioChoice()) return int.MinValue;
            foreach (var t in tracks)
            {
                if (t.Id == -1) continue;
                if (TrackIdentityMatches(t.Name, null, _userAudioName, _userAudioLanguage))
                    return t.Id;
            }
            if (_userAudioIndex >= 0)
            {
                foreach (var t in tracks)
                    if (t.Id == _userAudioIndex) return t.Id;
            }
            return int.MinValue;
        }

        private int FindNativeSubtitleIndexForChoice()
        {
            var tracks = _nativeItem?.TimedMetadataTracks;
            if (tracks == null || tracks.Count == 0) return -1;
            if (_userSubtitlesOff || !string.IsNullOrWhiteSpace(_userSubtitleExternalUrl)) return -1;
            for (int i = 0; i < tracks.Count; i++)
            {
                var t = tracks[i];
                if (t.TimedMetadataKind != TimedMetadataKind.Subtitle && t.TimedMetadataKind != TimedMetadataKind.Caption)
                    continue;
                if (TrackIdentityMatches(t.Label, t.Language, _userSubtitleName, _userSubtitleLanguage))
                    return i;
            }
            if (_userSubtitleIndex >= 0 && _userSubtitleIndex < tracks.Count)
            {
                var t = tracks[_userSubtitleIndex];
                if (t.TimedMetadataKind == TimedMetadataKind.Subtitle || t.TimedMetadataKind == TimedMetadataKind.Caption)
                    return _userSubtitleIndex;
            }
            return -1;
        }

        private int FindVlcSubtitleIdForChoice(TrackDescription[] tracks)
        {
            if (tracks == null || tracks.Length == 0) return int.MinValue;
            if (_userSubtitlesOff || !string.IsNullOrWhiteSpace(_userSubtitleExternalUrl)) return int.MinValue;
            foreach (var t in tracks)
            {
                if (t.Id == -1) continue;
                if (TrackIdentityMatches(t.Name, null, _userSubtitleName, _userSubtitleLanguage))
                    return t.Id;
            }
            if (_userSubtitleIndex >= 0)
            {
                foreach (var t in tracks)
                    if (t.Id == _userSubtitleIndex) return t.Id;
            }
            return int.MinValue;
        }

        private void ApplyNativeExternalSubtitleChoice(string url, string languageKey, string label)
        {
            if (_nativeSource == null || _nativeItem == null || string.IsNullOrWhiteSpace(url)) return;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var subUri)) return;
            if (IsAssOrSsaUrl(url))
            {
                if (_assVlcSwitchRequested) return;
                _assVlcSwitchRequested = true;
                _pendingVlcExternalSubtitleUrl = url;
                _subtitlePreferenceApplied = false;
                SwitchToVlcFallback("ASS/SSA subtitles render in VLC — switching player...");
                return;
            }
            LoadSubtitleOffsetFor(languageKey);
            _subtitlePreferenceApplied = true;
            if (_nativeAppliedExternalSubUrls.Contains(url))
            {
                int existingIdx = _nativeItem.TimedMetadataTracks.Count - 1;
                if (existingIdx >= 0) SelectNativeSubtitleTrack(existingIdx);
                return;
            }
            _nativeAppliedExternalSubUrls.Add(url);
            string trackLabel = string.IsNullOrWhiteSpace(label) ? "External" : label;
            var tts = TimedTextSource.CreateFromUri(subUri);
            tts.Resolved += (s, ev) =>
            {
                if (ev.Error == null && ev.Tracks.Count > 0)
                {
                    ev.Tracks[0].Label = trackLabel;
                    RunOnUiSafe(() =>
                    {
                        if (_nativeItem == null || !_useNativeEngine) return;
                        int idx = _nativeItem.TimedMetadataTracks.Count - 1;
                        if (idx >= 0) SelectNativeSubtitleTrack(idx);
                    });
                }
            };
            _nativeSource.ExternalTimedTextSources.Add(tts);
        }

        private async Task ApplyVlcSavedExternalSubtitleAsync(string url, string languageKey)
        {
            if (_subtitlePreferenceApplied || string.IsNullOrWhiteSpace(url)) return;
            bool applied = await ApplyVlcExternalSubtitleAsync(url, languageKey);
            if (applied && !_disposed && _mediaPlayer != null)
            {
                _pendingVlcExternalSubtitleUrl = null;
                _subtitlePreferenceApplied = true;
            }
            else if (!_disposed)
            {
                RunOnUiSafe(() => ShowSeekToast("Subtitle download failed"));
            }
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

        private static async Task<DownloadedSubtitleFile> DownloadAndSanitizeExternalSubtitleFileAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return new DownloadedSubtitleFile { UriString = url, LocalPath = null };
            try
            {
                string content = await _subHttp.GetStringAsync(url);
                if (string.IsNullOrWhiteSpace(content))
                    return new DownloadedSubtitleFile { UriString = url, LocalPath = null };
                bool isAss = IsAssOrSsaUrl(url) ||
                             content.TrimStart().StartsWith("[Script Info]", StringComparison.OrdinalIgnoreCase) ||
                             Regex.IsMatch(content, @"(?m)^\s*Dialogue\s*:");
                string cleaned = isAss ? content : SanitizeSubtitleFileContent(content);
                string ext = isAss ? ".ass"
                    : (content.TrimStart().StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase) ? ".vtt" : ".srt");
                string fileName = $"nuvio_sub_{Guid.NewGuid():N}{ext}";
                var file = await ApplicationData.Current.TemporaryFolder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, cleaned, Windows.Storage.Streams.UnicodeEncoding.Utf8);
                return new DownloadedSubtitleFile
                {
                    UriString = new Uri(file.Path).AbsoluteUri,
                    LocalPath = file.Path
                };
            }
            catch
            {
                return new DownloadedSubtitleFile { UriString = url, LocalPath = null };
            }
        }

        private void SelectNativeSubtitleTrack(int targetIdx)
        {
            if (_nativeItem?.TimedMetadataTracks == null) return;
            _nativeCueDiagCount = 0;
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
                if (_nativeCueDiagCount < 20)
                {
                    _nativeCueDiagCount++;
                    try
                    {
                        var cue = args.Cue;
                        long posMs = _nativePlayer != null && _nativePlayer.PlaybackSession != null
                            ? (long)_nativePlayer.PlaybackSession.Position.TotalMilliseconds
                            : -1;
                        string snip = string.Empty;
                        if (cue is TimedTextCue ttc && ttc.Lines != null)
                        {
                            foreach (var line in ttc.Lines)
                            {
                                string cleaned = SanitizeSubtitleText(line?.Text);
                                if (!string.IsNullOrEmpty(cleaned)) { snip = cleaned; break; }
                            }
                        }
                        if (snip.Length > 70) snip = snip.Substring(0, 70);
                        Services.P2PDiagnostics.Log(
                            $"[subs] native cue#{_nativeCueDiagCount} start={cue.StartTime.TotalMilliseconds:F0}ms dur={cue.Duration.TotalMilliseconds:F0}ms pos={posMs}ms pos-start={posMs - (long)cue.StartTime.TotalMilliseconds}ms text={snip}");
                    }
                    catch { }
                }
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
                    long posSecond = timeMs / 1000;
                    if (posSecond != _lastDisplayedSecond)
                    {
                        _lastDisplayedSecond = posSecond;
                        _updatingSlider = true;
                        SeekSlider.Maximum = lenMs;
                        SeekSlider.Value = Math.Min(lenMs, timeMs);
                        _updatingSlider = false;

                        PositionText.Text = FormatTime(timeMs);
                        DurationText.Text = FormatTime(lenMs);
                    }

                    long nowMs = Environment.TickCount;
                    if (Math.Abs(nowMs - _lastProgressSaveTickMs) >= 30000)
                    {
                        _lastProgressSaveTickMs = nowMs;
                        await SaveProgressAsync(isStopping: false);
                    }

                    UpdateUpNextCountdown(timeMs, lenMs);
                    UpdateSkipIntro(timeMs);
                    if (!_useNativeEngine && _vlcChapters.Count == 0 && _chapterProbeAttempts < 6)
                    {
                        _chapterProbeAttempts++;
                        RefreshVlcChapters();
                    }
                }
            }
            catch
            {
            }
        }

        private async Task SaveProgressAsync(bool isStopping, bool ended = false)
        {
            if (_args == null) return;
            long pos = GetCurrentPositionMs();
            long dur = GetCurrentDurationMs();
            if (pos <= 0 || dur <= 0) return;

            if (ended)
            {
                // At natural end the player's clock has already reset
                // (VLC Time returns ~0); saving that would overwrite the
                // correct near-end position with a near-zero one.
                pos = dur;
            }
            else if (isStopping)
            {
                // Safety net: a stopping save must never regress a completed
                // entry back to near-zero (e.g. exiting after the player
                // already reset its clock at end-of-stream).
                string contentKey = _args.Meta?.Id ?? _args.VideoId;
                var existing = SettingsService.Instance.GetProgressForEpisode(contentKey, _args.VideoId);
                if (existing != null && existing.DurationMs > 0 &&
                    existing.PositionMs >= (long)(existing.DurationMs * 0.9) &&
                    pos < existing.DurationMs / 2)
                {
                    pos = existing.PositionMs;
                }
            }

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
                try { await SettingsService.Instance.FlushPendingProgressPushAsync(); } catch { }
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
            // From a playback error, Back should return directly to the current
            // episode's stream list instead of requiring two presses to hide the
            // OSD first (or landing on the wrong screen if the frame stack is gone).
            if (_playbackErrorActive && _args != null)
            {
                ReturnToCurrentEpisodeStreamsFromError();
                return true;
            }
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
            // B closes the open player menu first, then a second press exits
            // playback. With the menu already hidden, B exits in one press.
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

            var orig = e.OriginalKey;
            var key = e.Key;

            if (OsdOverlay.Visibility != Visibility.Collapsed) return;

            if (orig == VirtualKey.GamepadDPadUp || orig == VirtualKey.GamepadDPadDown ||
                orig == VirtualKey.GamepadA || key == VirtualKey.Up ||
                key == VirtualKey.Down || key == VirtualKey.Enter)
            {
                ShowOsdWithFocus();
                e.Handled = true;
            }
        }

        private void CoreWindow_KeyDown(CoreWindow sender, KeyEventArgs e)
        {
            if (_disposed) return;

            var key = e.VirtualKey;

            if (OsdOverlay.Visibility == Visibility.Visible)
            {
                ResetOsdTimer();
            }

            int stepMs = Math.Max(5, SettingsService.Instance.Settings.SeekStepSeconds) * 1000;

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
                if (_playbackErrorActive && _args != null)
                {
                    ReturnToCurrentEpisodeStreamsFromError();
                }
                else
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
                if (key == VirtualKey.GamepadDPadUp || key == VirtualKey.GamepadDPadDown ||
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
                // Use HideOsdKeepFocus (not direct collapse) so focus moves to the
                // focus sink instead of staying on the now-hidden Play/Pause button,
                // which would strand controller XY navigation after a mouse click.
                HideOsdKeepFocus();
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
                // ShowOsdWithFocus (rather than bare visibility) so controller
                // navigation has a focused button to start from after mouse wake.
                ShowOsdWithFocus();
                return;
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
                {
                    _pausedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    _nativePlayer.Pause();
                }
                else
                {
                    long pausedMs = ConsumePauseDurationMs();
                    _nativePlayer.Play();
                    if (pausedMs >= LongPauseResyncThresholdMs)
                        _ = ResyncNativeAfterLongPauseAsync(pausedMs);
                }
            }
            else
            {
                if (_mediaPlayer == null) return;
                if (_mediaPlayer.IsPlaying)
                {
                    _pausedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    _mediaPlayer.Pause();
                }
                else
                {
                    long pausedMs = ConsumePauseDurationMs();
                    _mediaPlayer.Play();
                    if (pausedMs >= LongPauseResyncThresholdMs)
                        _ = ResyncVlcAfterLongPauseAsync(pausedMs);
                }
            }
            ResetOsdTimer();
        }

        private long ConsumePauseDurationMs()
        {
            long pausedAt = _pausedAtMs;
            _pausedAtMs = 0;
            if (pausedAt <= 0) return 0;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return now > pausedAt ? now - pausedAt : 0;
        }

        /// <summary>
        /// libVLC 3 can resume with an oscillating audio clock / stale input
        /// buffer after a long pause (audible stuttering for several seconds).
        /// A tiny relative seek flushes the stale buffer and re-syncs the clock,
        /// and also re-opens HTTP/P2P connections that may have timed out while
        /// paused. The jump is imperceptible.
        /// </summary>
        private async Task ResyncVlcAfterLongPauseAsync(long pausedMs)
        {
            try
            {
                P2PDiagnostics.Log($"[player] long pause {pausedMs}ms -> VLC resume resync");
                await Task.Delay(150);
                if (_disposed || _useNativeEngine || _mediaPlayer == null) return;

                long now = Math.Max(0, _mediaPlayer.Time);
                long len = Math.Max(0, _mediaPlayer.Length);
                if (_mediaPlayer.IsSeekable && now > 0)
                {
                    long target = now + 250;
                    if (len > 0 && target >= len) target = Math.Max(0, len - 500);
                    _mediaPlayer.Time = target;
                    P2PDiagnostics.Log($"[player] VLC resume resync seek {now}ms -> {target}ms");
                }
                else
                {
                    // Non-seekable streams cannot be flushed by seeking; nudge
                    // the audio output by re-selecting the current track.
                    int trackId = _mediaPlayer.AudioTrack;
                    if (trackId >= 0 && _mediaPlayer.AudioTrackDescription != null)
                    {
                        _mediaPlayer.SetAudioTrack(trackId);
                        P2PDiagnostics.Log($"[player] VLC resume resync re-selected audio track={trackId}");
                    }
                }
            }
            catch (Exception ex)
            {
                try { P2PDiagnostics.LogException("[player] VLC resume resync failed", ex); } catch { }
            }
        }

        private async Task ResyncNativeAfterLongPauseAsync(long pausedMs)
        {
            try
            {
                P2PDiagnostics.Log($"[player] long pause {pausedMs}ms -> native resume resync");
                await Task.Delay(120);
                if (_disposed || !_useNativeEngine || _nativePlayer == null) return;
                var session = _nativePlayer.PlaybackSession;
                if (!session.CanSeek) return;
                var pos = session.Position;
                if (pos <= TimeSpan.Zero) return;
                var target = pos + TimeSpan.FromMilliseconds(200);
                if (session.NaturalDuration > TimeSpan.Zero && target >= session.NaturalDuration)
                    target = session.NaturalDuration - TimeSpan.FromMilliseconds(400);
                if (target > TimeSpan.Zero) session.Position = target;
            }
            catch (Exception ex)
            {
                try { P2PDiagnostics.LogException("[player] native resume resync failed", ex); } catch { }
            }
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

        private void SetPlayPauseGlyph(bool playing)
        {
            if (PlayPauseIcon != null) PlayPauseIcon.Glyph = playing ? "\uE769" : "\uE768";
        }

        private void UpdateEngineButtonLabel()
        {
            EngineButton.Content = _useNativeEngine ? "Native" : "VLC";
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
            _userSelectedNativeAudioIndex = -1;
            _engineFallbackUsed = false;
            _vlcHasPlayed = false;
            _subtitlePreferenceApplied = false;
            _nativeFallbackTriggered = false;
            _nativeExternalSubRequested = false;
            _nativeAppliedExternalSubUrls.Clear();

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
                        choices.Add(new PlayerTrackChoice
                        {
                            Label = label,
                            TrackId = i,
                            IsAudio = true,
                            TrackName = t.Label,
                            TrackLanguage = t.Language
                        });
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
                        choices.Add(new PlayerTrackChoice
                        {
                            Label = t.Name,
                            TrackId = t.Id,
                            IsAudio = true,
                            TrackName = t.Name
                        });
                    }
                }
            }
            OpenTrackPanel("Audio Tracks", choices, showSubtitleSync: false, showAudioSync: !_useNativeEngine);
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
                        choices.Add(new PlayerTrackChoice
                        {
                            Label = $"Track: {label}",
                            TrackId = i,
                            LanguageKey = !string.IsNullOrWhiteSpace(t.Language) ? t.Language : t.Label,
                            TrackName = t.Label,
                            TrackLanguage = t.Language,
                            IsPreferredLanguage = IsPreferredLanguageTrack(t.Language) || IsPreferredLanguageTrack(t.Label)
                        });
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
                        choices.Add(new PlayerTrackChoice
                        {
                            Label = $"Embedded: {t.Name}",
                            TrackId = t.Id,
                            LanguageKey = t.Name,
                            TrackName = t.Name,
                            TrackLanguage = t.Name,
                            IsPreferredLanguage = IsPreferredLanguageTrack(t.Name)
                        });
                    }
                }
            }

            foreach (var ext in _externalSubtitles)
            {
                choices.Add(new PlayerTrackChoice
                {
                    Label = $"Addon: {ext.DisplayLabel}",
                    ExternalSubUrl = ext.Url,
                    LanguageKey = ext.Lang,
                    TrackName = ext.DisplayLabel,
                    TrackLanguage = ext.Lang,
                    IsPreferredLanguage = IsPreferredLanguageTrack(ext.Lang)
                });
            }

            // Preferred-language subtitles first, the rest alphabetical by
            // language so a long list is scannable, "Off" pinned at the top.
            if (choices.Count > 1)
            {
                var preferredFirst = choices.Skip(1)
                    .OrderByDescending(c => c.IsPreferredLanguage)
                    .ThenBy(c => c.LanguageKey ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(c => c.Label ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                choices = new List<PlayerTrackChoice> { choices[0] };
                choices.AddRange(preferredFirst);
            }

            OpenTrackPanel("Subtitles", choices, showSubtitleSync: true);
        }

        private async void OpenTrackPanel(string title, List<PlayerTrackChoice> choices, bool showSubtitleSync, bool showAudioSync = false)
        {
            TrackPanelTitle.Text = title;
            SubtitleSyncBar.Visibility = showSubtitleSync ? Visibility.Visible : Visibility.Collapsed;
            AudioDelayBar.Visibility = showAudioSync ? Visibility.Visible : Visibility.Collapsed;
            UpdateSubtitleSyncLabel();
            UpdateAudioDelayLabel();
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
            _episodePickerActive = false;
            EpisodeSearchBox.Visibility = Visibility.Collapsed;
            OsdOverlay.IsHitTestVisible = true;
            PlayPauseButton.Focus(FocusState.Programmatic);
            ResetOsdTimer();
        }

        private async void TrackPanelList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (!(e.ClickedItem is PlayerTrackChoice choice)) return;

            if (choice.Episode != null)
            {
                var selectedEpisode = choice.Episode;
                CloseTrackPanel();
                NavigateToEpisode(selectedEpisode);
                return;
            }

            if (choice.IsChapter)
            {
                try
                {
                    if (_mediaPlayer != null)
                    {
                        _mediaPlayer.Time = choice.ChapterStartMs;
                        CloseTrackPanel();
                        ShowSeekToast($"Chapter: {choice.Label}");
                        return;
                    }
                }
                catch
                {
                }
            }

            // Remember explicit user track choices so a Native <-> VLC rebuild
            // or automatic engine fallback re-applies them instead of resetting
            // to the preferred-language defaults.
            if (choice.IsAudio) RememberAudioChoice(choice);
            else RememberSubtitleChoice(choice);

            if (_useNativeEngine)
            {
                if (_nativeItem == null) return;
                if (choice.DisableSubtitles)
                {
                    _subtitlePreferenceApplied = true;
                    ResetSubtitleAutoSyncState();
                    ClearNativeSubtitleOverlay();
                    for (int i = 0; i < _nativeItem.TimedMetadataTracks.Count; i++)
                    {
                        _nativeItem.TimedMetadataTracks.SetPresentationMode((uint)i, TimedMetadataTrackPresentationMode.Disabled);
                    }
                }
                else if (choice.IsAudio && choice.TrackId.HasValue && choice.TrackId.Value >= 0 && choice.TrackId.Value < _nativeItem.AudioTracks.Count)
                {
                    _userSelectedNativeAudioIndex = choice.TrackId.Value;
                    _ = SetNativeAudioTrackAsync(choice.TrackId.Value);
                }
                else if (choice.TrackId.HasValue && choice.TrackId.Value >= 0 && choice.TrackId.Value < _nativeItem.TimedMetadataTracks.Count)
                {
                    _subtitlePreferenceApplied = true;
                    var chosen = _nativeItem.TimedMetadataTracks[choice.TrackId.Value];
                    LoadSubtitleOffsetFor(chosen.Language ?? chosen.Label);
                    SelectNativeSubtitleTrack(choice.TrackId.Value);
                }
                else if (!string.IsNullOrWhiteSpace(choice.ExternalSubUrl) && _nativeSource != null &&
                         Uri.TryCreate(choice.ExternalSubUrl, UriKind.Absolute, out var subUri))
                {
                    if (IsAssOrSsaUrl(choice.ExternalSubUrl))
                    {
                        _pendingVlcExternalSubtitleUrl = choice.ExternalSubUrl;
                        _subtitlePreferenceApplied = false;
                        _assVlcSwitchRequested = true;
                        CloseTrackPanel();
                        SwitchToVlcFallback("ASS/SSA subtitles render in VLC — switching player...");
                        return;
                    }
                    _subtitlePreferenceApplied = true;
                    LoadSubtitleOffsetFor(choice.LanguageKey);
                    if (_nativeAppliedExternalSubUrls.Contains(choice.ExternalSubUrl))
                    {
                        int existingIdx = _nativeItem.TimedMetadataTracks.Count - 1;
                        if (existingIdx >= 0) SelectNativeSubtitleTrack(existingIdx);
                    }
                    else
                    {
                    _nativeAppliedExternalSubUrls.Add(choice.ExternalSubUrl);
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
            }
            else if (_mediaPlayer != null)
            {
                if (choice.DisableSubtitles)
                {
                    _subtitlePreferenceApplied = true;
                    ResetSubtitleAutoSyncState();
                    _mediaPlayer.SetSpu(-1);
                }
                else if (choice.IsAudio && choice.TrackId.HasValue)
                {
                    _mediaPlayer.SetAudioTrack(choice.TrackId.Value);
                }
                else if (choice.TrackId.HasValue)
                {
                    _subtitlePreferenceApplied = true;
                    ResetSubtitleAutoSyncState();
                    _mediaPlayer.SetSpu(choice.TrackId.Value);
                    LoadSubtitleOffsetFor(choice.LanguageKey);
                }
                else if (!string.IsNullOrWhiteSpace(choice.ExternalSubUrl))
                {
                    bool applied = await ApplyVlcExternalSubtitleAsync(choice.ExternalSubUrl, choice.LanguageKey);
                    if (!applied)
                    {
                        // Keep the previous subtitle active and the panel open on failure.
                        ShowSeekToast("Subtitle download failed");
                        return;
                    }
                    _subtitlePreferenceApplied = true;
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
            string[] labels = { "Fit", "16:9", "21:9", "4:3" };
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
                if (FullscreenIcon != null) FullscreenIcon.Glyph = isFull ? "\uE73F" : "\uE740";
            }
            catch
            {
            }
        }

        private static bool IsAssOrSsaUrl(string url)
        {
            try
            {
                string path = new Uri(url).AbsolutePath.ToLowerInvariant();
                return path.EndsWith(".ass", StringComparison.Ordinal) || path.EndsWith(".ssa", StringComparison.Ordinal);
            }
            catch
            {
                string lower = (url ?? string.Empty).ToLowerInvariant();
                return lower.Contains(".ass?") || lower.Contains(".ssa?") || lower.EndsWith(".ass") || lower.EndsWith(".ssa");
            }
        }

        private static Windows.UI.Color ParseArgbColor(string hex, Windows.UI.Color fallback)
        {
            try
            {
                string value = (hex ?? string.Empty).Trim().TrimStart('#');
                if (value.Length == 6) value = "FF" + value;
                if (value.Length != 8) return fallback;
                uint argb = Convert.ToUInt32(value, 16);
                return Windows.UI.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
            }
            catch
            {
                return fallback;
            }
        }

        private void ApplyNativeSubtitleStyle()
        {
            try
            {
                var s = SettingsService.Instance.Settings;
                NativeSubtitleText.Foreground = new SolidColorBrush(ParseArgbColor(s.SubtitleTextColor, Windows.UI.Colors.White));
                NativeSubtitleOverlay.Background = new SolidColorBrush(ParseArgbColor(s.SubtitleBackgroundColor, Windows.UI.Color.FromArgb(0xB3, 0, 0, 0)));
                NativeSubtitleText.FontSize = Math.Max(12, Math.Min(48, s.SubtitleFontSize));
                NativeSubtitleText.FontFamily = new FontFamily(string.IsNullOrWhiteSpace(s.SubtitleFontFamily) ? "Segoe UI" : s.SubtitleFontFamily);
            }
            catch
            {
            }
        }

        private void AppendVlcSubtitleStyleOptions(List<string> options)
        {
            if (options == null) return;
            try
            {
                var s = SettingsService.Instance.Settings;
                var text = ParseArgbColor(s.SubtitleTextColor, Windows.UI.Colors.White);
                var bg = ParseArgbColor(s.SubtitleBackgroundColor, Windows.UI.Color.FromArgb(0xB3, 0, 0, 0));
                var outline = ParseArgbColor(s.SubtitleOutlineColor, Windows.UI.Colors.Black);
                string font = string.IsNullOrWhiteSpace(s.SubtitleFontFamily) ? "Segoe UI" : s.SubtitleFontFamily.Trim();
                int size = Math.Max(12, Math.Min(48, s.SubtitleFontSize));
                int thickness = Math.Max(0, Math.Min(3, s.SubtitleOutlineThickness));
                int shadowOpacity = string.Equals(s.SubtitleShadowStrength, "Strong", StringComparison.OrdinalIgnoreCase) ? 220
                    : (string.Equals(s.SubtitleShadowStrength, "Off", StringComparison.OrdinalIgnoreCase) ? 0 : 150);
                options.Add($"--freetype-font={font}");
                options.Add("--freetype-fontsize=" + size.ToString(CultureInfo.InvariantCulture));
                options.Add("--freetype-color=" + ((text.R << 16) | (text.G << 8) | text.B).ToString(CultureInfo.InvariantCulture));
                options.Add("--freetype-background-color=" + ((bg.R << 16) | (bg.G << 8) | bg.B).ToString(CultureInfo.InvariantCulture));
                options.Add("--freetype-background-opacity=" + bg.A.ToString(CultureInfo.InvariantCulture));
                options.Add("--freetype-outline-color=" + ((outline.R << 16) | (outline.G << 8) | outline.B).ToString(CultureInfo.InvariantCulture));
                options.Add("--freetype-outline-opacity=" + (thickness > 0 ? 255 : 0).ToString(CultureInfo.InvariantCulture));
                options.Add("--freetype-outline-thickness=" + thickness.ToString(CultureInfo.InvariantCulture));
                options.Add("--freetype-shadow-opacity=" + shadowOpacity.ToString(CultureInfo.InvariantCulture));
                options.Add("--freetype-shadow-angle=135");
                options.Add("--freetype-shadow-distance=" + (shadowOpacity > 0 ? 2 : 0).ToString(CultureInfo.InvariantCulture));
            }
            catch
            {
            }
        }

        private static string NormalizeSubtitleLanguageKey(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var match = Regex.Match(raw.ToLowerInvariant(), @"[a-z]+");
            if (!match.Success) return string.Empty;
            string token = match.Value;
            switch (token)
            {
                case "en": case "eng": case "english": return "en";
                case "es": case "spa": case "spanish": return "es";
                case "fr": case "fra": case "fre": case "french": return "fr";
                case "de": case "deu": case "ger": case "german": return "de";
                case "it": case "ita": case "italian": return "it";
                case "pt": case "por": case "portuguese": return "pt";
                case "nl": case "nld": case "dut": case "dutch": return "nl";
                case "ru": case "rus": case "russian": return "ru";
                case "ja": case "jpn": case "japanese": return "ja";
                case "ko": case "kor": case "korean": return "ko";
                case "zh": case "chi": case "zho": case "chinese": return "zh";
                case "ar": case "ara": case "arabic": return "ar";
                case "hi": case "hin": case "hindi": return "hi";
                case "pl": case "pol": case "polish": return "pl";
                case "tr": case "tur": case "turkish": return "tr";
                case "sv": case "swe": case "swedish": return "sv";
                default: return token;
            }
        }

        private void LoadSubtitleOffsetFor(string rawLanguage)
        {
            string key = NormalizeSubtitleLanguageKey(rawLanguage);
            if (string.IsNullOrEmpty(key)) return;
            _currentSubtitleLanguageKey = key;
            int saved = 0;
            var map = SettingsService.Instance.Settings.SubtitleDelayMsByLanguage;
            if (map != null)
            {
                foreach (var kv in map)
                {
                    if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        saved = kv.Value;
                        break;
                    }
                }
            }
            _subtitleDelayMs = Math.Max(-300000, Math.Min(300000, saved));
            UpdateSubtitleSyncLabel();
            if (!_useNativeEngine) ApplyVlcSubtitleDelay();
        }

        private void PersistSubtitleOffset()
        {
            string key = _currentSubtitleLanguageKey;
            if (string.IsNullOrWhiteSpace(key)) return;
            var s = SettingsService.Instance.Settings;
            if (s.SubtitleDelayMsByLanguage == null)
                s.SubtitleDelayMsByLanguage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var existing in s.SubtitleDelayMsByLanguage.Keys.ToList())
            {
                if (string.Equals(existing, key, StringComparison.OrdinalIgnoreCase))
                    s.SubtitleDelayMsByLanguage.Remove(existing);
            }
            if (_subtitleDelayMs != 0)
                s.SubtitleDelayMsByLanguage[key] = (int)_subtitleDelayMs;
            _ = SettingsService.Instance.SaveSettingsAsync();
        }

        private void RefreshVlcChapters()
        {
            if (_disposed || _useNativeEngine || _mediaPlayer == null) return;
            try
            {
                var descriptions = _mediaPlayer.FullChapterDescriptions(-1);
                if (descriptions == null || descriptions.Length == 0) return;
                var ordered = descriptions.Where(c => c.TimeOffset >= 0).OrderBy(c => c.TimeOffset).ToList();
                if (ordered.Count == 0) return;
                _vlcChapters = ordered;
                ChaptersButton.Visibility = Visibility.Visible;
                _introStartMs = -1;
                _introEndMs = -1;
                _creditsStartMs = -1;
                _creditsEndMs = -1;
                _postCreditsEndMs = -1;

                long mediaLength = 0;
                try { mediaLength = Math.Max(0, _mediaPlayer.Length); } catch { }

                // 0 = none, 1 = opening, 2 = ending, 3 = credits, 4 = intro, 5 = post-credits
                int[] kinds = new int[ordered.Count];
                long[] starts = new long[ordered.Count];
                long[] ends = new long[ordered.Count];
                bool hasExplicitOpening = false;
                for (int i = 0; i < ordered.Count; i++)
                {
                    string name = ordered[i].Name ?? string.Empty;
                    long start = Math.Max(0, ordered[i].TimeOffset);
                    long end = ordered[i].TimeOffset + Math.Max(0, ordered[i].Duration);
                    if (end <= start && i + 1 < ordered.Count) end = Math.Max(start, ordered[i + 1].TimeOffset);
                    if (end <= start && mediaLength > start) end = mediaLength;
                    starts[i] = start;
                    ends[i] = end;

                    int kind = 0;
                    if (PostCreditsChapterRegex.IsMatch(name)) kind = 5;
                    else if (OpeningChapterRegex.IsMatch(name)) kind = 1;
                    else if (EndingChapterRegex.IsMatch(name)) kind = 2;
                    else if (CreditsChapterRegex.IsMatch(name)) kind = 3;
                    else if (IntroChapterRegex.IsMatch(name)) kind = 4;
                    kinds[i] = kind;
                    if (kind == 1) hasExplicitOpening = true;
                }

                for (int i = 0; i < ordered.Count; i++)
                {
                    int kind = kinds[i];
                    if (kind == 4 && !hasExplicitOpening) kind = 1; // Intro promoted when no OP chapter
                    long start = starts[i];
                    long end = ends[i];
                    long duration = end - start;
                    if (kind == 5)
                    {
                        if (duration > 0) _postCreditsEndMs = Math.Max(_postCreditsEndMs, end);
                        continue;
                    }
                    if (kind == 0 || duration < 5000) continue;

                    if (kind == 1)
                    {
                        if (duration > 240000) continue;
                        if (_introStartMs < 0)
                        {
                            _introStartMs = start;
                            _introEndMs = end;
                        }
                    }
                    else if (kind == 2)
                    {
                        if (duration > 240000) continue;
                        _creditsStartMs = start;
                        _creditsEndMs = end;
                    }
                    else if (kind == 3)
                    {
                        if (duration > 900000) continue; // Movies can have 4-15 min credits
                        _creditsStartMs = start;
                        _creditsEndMs = end;
                    }
                }

                if (_creditsStartMs >= 0 && _introStartMs >= 0 && _creditsStartMs <= _introEndMs)
                {
                    _creditsStartMs = -1;
                    _creditsEndMs = -1;
                }
                _chapterProbeAttempts = 99;
            }
            catch
            {
            }
        }

        private void ChaptersButton_Click(object sender, RoutedEventArgs e)
        {
            if (_useNativeEngine || _mediaPlayer == null)
            {
                ShowSeekToast("Chapters are available in the VLC player.");
                return;
            }
            if (_vlcChapters.Count == 0) RefreshVlcChapters();
            if (_vlcChapters.Count == 0)
            {
                ShowSeekToast("No chapters found in this stream.");
                return;
            }
            var choices = new List<PlayerTrackChoice>();
            for (int i = 0; i < _vlcChapters.Count; i++)
            {
                var chapter = _vlcChapters[i];
                string name = string.IsNullOrWhiteSpace(chapter.Name) ? $"Chapter {i + 1}" : chapter.Name.Trim();
                choices.Add(new PlayerTrackChoice
                {
                    Label = $"{FormatTime(Math.Max(0, chapter.TimeOffset))}  •  {name}",
                    IsChapter = true,
                    ChapterStartMs = Math.Max(0, chapter.TimeOffset)
                });
            }
            OpenTrackPanel("Chapters", choices, showSubtitleSync: false);
        }

        private void SkipIntroButton_Click(object sender, RoutedEventArgs e)
        {
            if (_useNativeEngine || _mediaPlayer == null || _introStartMs < 0) return;
            try
            {
                _mediaPlayer.Time = _introEndMs;
                SkipIntroButton.Visibility = Visibility.Collapsed;
                ShowSeekToast("Skipped intro");
            }
            catch
            {
            }
        }

        private void UpdateSkipIntro(long timeMs)
        {
            if (!_useNativeEngine && _mediaPlayer != null)
            {
                var settings = SettingsService.Instance.Settings;

                if (settings.AutoSkipIntro && !_autoSkippedIntro && _introStartMs >= 0 && _introEndMs > _introStartMs &&
                    timeMs >= _introStartMs - 500 && timeMs < _introEndMs - 1200)
                {
                    _autoSkippedIntro = true;
                    try { _mediaPlayer.Time = _introEndMs; } catch { }
                    TorrentStreamingService.Instance.LogPlaybackEvent("player: auto-skip intro");
                    ShowSeekToast("Skipped intro");
                    SkipIntroButton.Visibility = Visibility.Collapsed;
                    return;
                }

                if (settings.AutoSkipOutro && !_autoSkippedOutro && _creditsStartMs >= 0 && timeMs >= _creditsStartMs - 500)
                {
                    long target = _creditsEndMs;
                    try
                    {
                        long len = _mediaPlayer.Length;
                        if (len > _creditsStartMs) target = Math.Max(_creditsStartMs, len - 1500);
                    }
                    catch { }

                    if (target > _creditsStartMs)
                    {
                        _autoSkippedOutro = true;
                        try { _mediaPlayer.Time = target; } catch { }
                        TorrentStreamingService.Instance.LogPlaybackEvent("player: auto-skip outro/credits");
                        ShowSeekToast("Skipped credits");
                        SkipIntroButton.Visibility = Visibility.Collapsed;
                        return;
                    }
                }
            }

            bool show = !_useNativeEngine && _introStartMs >= 0 && _introEndMs > _introStartMs &&
                        timeMs >= _introStartMs - 500 && timeMs < _introEndMs - 1200;
            if (show)
            {
                bool wasCollapsed = SkipIntroButton.Visibility != Visibility.Visible;
                SkipIntroButton.Visibility = Visibility.Visible;
                if (wasCollapsed && OsdOverlay.Visibility == Visibility.Collapsed && TrackPanel.Visibility == Visibility.Collapsed)
                    SkipIntroButton.Focus(FocusState.Programmatic);
            }
            else
            {
                SkipIntroButton.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateAudioDelayLabel()
        {
            if (AudioDelayLabel == null) return;
            double sec = _audioDelayMs / 1000.0;
            string sign = sec > 0 ? "+" : string.Empty;
            AudioDelayLabel.Text = $"Audio Delay: {sign}{sec:0.0}s";
        }

        private void ApplyVlcAudioDelay()
        {
            if (_mediaPlayer == null) return;
            try
            {
                _mediaPlayer.SetAudioDelay(_audioDelayMs * 1000L);
            }
            catch
            {
            }
        }

        private void AdjustAudioDelay(long deltaMs)
        {
            _audioDelayMs = deltaMs == 0 ? 0 : Math.Max(-30000, Math.Min(30000, _audioDelayMs + deltaMs));
            SettingsService.Instance.Settings.AudioDelayMs = (int)_audioDelayMs;
            _ = SettingsService.Instance.SaveSettingsAsync();
            UpdateAudioDelayLabel();
            ApplyVlcAudioDelay();
            ShowSeekToast($"Audio Delay: {_audioDelayMs / 1000.0:+0.0;-0.0;0.0}s");
        }

        private void AudioSyncMinus_Click(object sender, RoutedEventArgs e) => AdjustAudioDelay(-100);
        private void AudioSyncReset_Click(object sender, RoutedEventArgs e) => AdjustAudioDelay(0);
        private void AudioSyncPlus_Click(object sender, RoutedEventArgs e) => AdjustAudioDelay(100);

        private static string FourCcToCodecLabel(uint raw)
        {
            if (raw == 0) return string.Empty;
            try
            {
                byte[] bytes = BitConverter.GetBytes(raw);
                string four = new string(new[] { (char)(bytes[0] & 0xff), (char)(bytes[1] & 0xff), (char)(bytes[2] & 0xff), (char)(bytes[3] & 0xff) }).TrimEnd('\0').ToLowerInvariant();
                switch (four)
                {
                    case "avc1": case "h264": case "x264": case "v264": return "H.264";
                    case "hvc1": case "hev1": case "hevc": return "HEVC";
                    case "av01": return "AV1";
                    case "vp09": case "vp90": return "VP9";
                    case "mp4a": return "AAC";
                    case "ac-3": case "ac3 ": return "AC3";
                    case "ec-3": case "eac3": return "EAC3";
                    case "dtsc": case "dtsh": case "dtsl": case "dtsx": return "DTS";
                    case "flac": return "FLAC";
                    case "opus": return "Opus";
                    case "mp3 ": case "mp3.": return "MP3";
                    default: return string.Empty;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string DetectVideoCodecLabel(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            if (Regex.IsMatch(text, @"\b(hevc|h\.?265|x265|hev1|hvc1)\b", RegexOptions.IgnoreCase)) return "HEVC";
            if (Regex.IsMatch(text, @"\b(av1|av01)\b", RegexOptions.IgnoreCase)) return "AV1";
            if (Regex.IsMatch(text, @"\b(h\.?264|x264|avc1?)\b", RegexOptions.IgnoreCase)) return "H.264";
            if (Regex.IsMatch(text, @"\b(vp9|vp09)\b", RegexOptions.IgnoreCase)) return "VP9";
            if (Regex.IsMatch(text, @"\b(mpeg-?2)\b", RegexOptions.IgnoreCase)) return "MPEG-2";
            if (Regex.IsMatch(text, @"\bxvid\b", RegexOptions.IgnoreCase)) return "XviD";
            return string.Empty;
        }

        private static string DetectAudioCodecLabel(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            if (Regex.IsMatch(text, @"\b(truehd|atmos)\b", RegexOptions.IgnoreCase)) return "TrueHD";
            if (Regex.IsMatch(text, @"\b(e-?ac-?3|eac3|ddp|dd\+)\b", RegexOptions.IgnoreCase)) return "EAC3";
            if (Regex.IsMatch(text, @"\b(ac-?3|dd5\.1|dolby digital)\b", RegexOptions.IgnoreCase)) return "AC3";
            if (Regex.IsMatch(text, @"\bdts(?:-?hd|x)?\b", RegexOptions.IgnoreCase)) return "DTS";
            if (Regex.IsMatch(text, @"\baac\b", RegexOptions.IgnoreCase)) return "AAC";
            if (Regex.IsMatch(text, @"\bflac\b", RegexOptions.IgnoreCase)) return "FLAC";
            if (Regex.IsMatch(text, @"\bopus\b", RegexOptions.IgnoreCase)) return "Opus";
            if (Regex.IsMatch(text, @"\bmp3\b", RegexOptions.IgnoreCase)) return "MP3";
            return string.Empty;
        }

        private void TryReadVlcCodecLabels(out string videoLabel, out string audioLabel)
        {
            videoLabel = string.Empty;
            audioLabel = string.Empty;
            try
            {
                if (_currentMedia?.Tracks == null) return;
                foreach (var track in _currentMedia.Tracks)
                {
                    string label = FourCcToCodecLabel((uint)track.OriginalFourcc);
                    if (string.IsNullOrEmpty(label)) label = FourCcToCodecLabel((uint)track.Codec);
                    if (string.IsNullOrEmpty(label)) continue;
                    if (track.TrackType == TrackType.Video && string.IsNullOrEmpty(videoLabel)) videoLabel = label;
                    else if (track.TrackType == TrackType.Audio && string.IsNullOrEmpty(audioLabel)) audioLabel = label;
                }
            }
            catch
            {
            }
        }

        private void UpdateTrackBadges()
        {
            try
            {
                var stream = _args?.Stream;
                if (stream == null)
                {
                    PlayerTrackBadgeText.Visibility = Visibility.Collapsed;
                    return;
                }
                var tokens = new List<string>();
                string res = stream.ResolutionHeight > 0 ? stream.ResolutionHeight + "p" : string.Empty;
                if (!string.IsNullOrEmpty(res)) tokens.Add(res);
                if (!string.IsNullOrWhiteSpace(stream.DynamicRangeBadge)) tokens.Add(stream.DynamicRangeBadge);
                string meta = $"{stream.Name} {stream.Title} {stream.Description} {stream.BehaviorHints?.Filename}";
                string video = DetectVideoCodecLabel(meta);
                string audio = DetectAudioCodecLabel(meta);
                if ((string.IsNullOrEmpty(video) || string.IsNullOrEmpty(audio)) && !_useNativeEngine)
                {
                    TryReadVlcCodecLabels(out string runtimeVideo, out string runtimeAudio);
                    if (string.IsNullOrEmpty(video)) video = runtimeVideo;
                    if (string.IsNullOrEmpty(audio)) audio = runtimeAudio;
                }
                if (!string.IsNullOrEmpty(video)) tokens.Add(video);
                if (!string.IsNullOrEmpty(audio)) tokens.Add(audio);
                var unique = tokens.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
                if (unique.Count == 0)
                {
                    PlayerTrackBadgeText.Text = string.Empty;
                    PlayerTrackBadgeText.Visibility = Visibility.Collapsed;
                }
                else
                {
                    PlayerTrackBadgeText.Text = string.Join("  •  ", unique);
                    PlayerTrackBadgeText.Visibility = Visibility.Visible;
                }
            }
            catch
            {
            }
        }

        private void UpdateNextEpisodeButton()
        {
            NextEpisodeButton.Visibility = TryGetNextEpisode(out _) ? Visibility.Visible : Visibility.Collapsed;
            EpisodesButton.Visibility = _args?.Meta?.Videos != null && _args.Meta.Videos.Count > 0
                && string.Equals(_args.ContentType, "series", StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void EpisodesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_args?.Meta?.Videos == null) return;
            _episodePickerChoices = _args.Meta.Videos
                .Where(v => v.Season.HasValue && v.Episode.HasValue && v.Season.Value > 0)
                .OrderBy(v => v.Season.Value).ThenBy(v => v.Episode.Value)
                .Select(v => new PlayerTrackChoice
                {
                    Label = $"{CodeMark(v)} {v.CodeLabel}  •  {v.Title}" +
                            (string.IsNullOrWhiteSpace(v.AirDateCompactLabel) ? string.Empty : $"  •  {v.AirDateCompactLabel}"),
                    Episode = v
                }).ToList();
            _episodePickerActive = true;
            EpisodeSearchBox.Text = string.Empty;
            EpisodeSearchBox.Visibility = Visibility.Visible;
            FilterEpisodePicker();
            OpenTrackPanel("Episodes", _episodePickerChoices.ToList(), showSubtitleSync: false);
        }

        private string CodeMark(VideoEpisode v)
        {
            if (_args != null && string.Equals(v.Id, _args.VideoId, StringComparison.OrdinalIgnoreCase)) return "▶";
            if (v.IsWatched) return "✓";
            return "•";
        }

        private void EpisodeSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_episodePickerActive) FilterEpisodePicker();
        }

        private void FilterEpisodePicker()
        {
            string query = (EpisodeSearchBox.Text ?? string.Empty).Trim();
            IEnumerable<PlayerTrackChoice> source = _episodePickerChoices;
            if (!string.IsNullOrWhiteSpace(query))
            {
                source = source.Where(c => c.Episode != null &&
                    ((c.Label ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     (c.Episode.Overview ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     (c.Episode.AirDateLabel ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0));
            }
            TrackPanelList.ItemsSource = source.ToList();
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
                var candidate = ordered[idx + 1];
                // Never auto-play or preload an episode whose air date is still
                // in the future. It remains available from the Episodes panel.
                if (!candidate.HasAired) return false;
                next = candidate;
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
                NavigateToEpisode(nextEp);
            }
        }

        private void NavigateToEpisode(VideoEpisode nextEp)
        {
            if (nextEp == null || _args == null) return;
            UpNextOverlay.Visibility = Visibility.Collapsed;
            MainShellPage.Current.NavigateToStreams(new StreamNavigationArgs
            {
                Meta = _args.Meta,
                Episode = nextEp,
                VideoId = nextEp.Id,
                ContentType = _args.ContentType,
                Title = _args.Title,
                EpisodeTitle = nextEp.Title,
                Season = nextEp.Season,
                EpisodeNumber = nextEp.Episode,
                PreferredAddonName = _args.Stream?.AddonName,
                PreferredBingeGroup = _args.Stream?.BehaviorHints?.BingeGroup
            });
        }

        private bool ShouldShowUpNextCard(long timeMs, long lenMs)
        {
            const long thresholdMs = 30000;
            if (lenMs < 60000) return false;
            long userThresholdMs = Math.Max(0, lenMs - thresholdMs);
            long earliestMs = userThresholdMs;

            if (_postCreditsEndMs > 0 && _postCreditsEndMs <= lenMs)
            {
                // Known post-credits scene: hold the card until the scene ends.
                earliestMs = Math.Max(earliestMs, _postCreditsEndMs);
            }
            else if (_creditsEndMs > 0 && _creditsEndMs < lenMs - 5000)
            {
                // Heuristic post-credits tail after the credits chapter: follow the
                // user's threshold, but never show the card before the credits end.
                long tailMs = lenMs - _creditsEndMs;
                if (tailMs < thresholdMs) earliestMs = Math.Max(earliestMs, _creditsEndMs);
            }

            return timeMs >= earliestMs && (lenMs - timeMs) > 2000;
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
                if (ShouldShowUpNextCard(timeMs, lenMs) && IsCurrentlyPlaying() && TryGetNextEpisode(out var nextEp))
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

        private void AutoSyncButton_Click(object sender, RoutedEventArgs e)
        {
            StartSubtitleAutoSync(automatic: false);
        }

        private void CancelSubtitleAutoSync()
        {
            try { if (_autoSyncCts != null) _autoSyncCts.Cancel(); } catch { }
            _autoSyncCts = null;
        }

        private void ResetSubtitleAutoSyncState()
        {
            CancelSubtitleAutoSync();
            _subtitleEditGeneration++;
            _activeExternalSubtitleUrl = string.Empty;
            _activeExternalSubtitlePath = string.Empty;
            _activeExternalSubtitleCues = new List<SubtitleAutoSync.Cue>();
        }

        private void StartSubtitleAutoSync(bool automatic)
        {
            if (_disposed) return;
            if (_useNativeEngine)
            {
                if (!automatic) ShowSeekToast("Auto Sync requires the VLC player engine");
                return;
            }
            if (_mediaPlayer == null || string.IsNullOrWhiteSpace(_activeExternalSubtitlePath) ||
                _activeExternalSubtitleCues == null || _activeExternalSubtitleCues.Count < 8)
            {
                if (!automatic) ShowSeekToast("Select an add-on subtitle to auto-sync");
                return;
            }
            if (_args == null || string.IsNullOrWhiteSpace(_args.StreamUrl)) return;
            if (TorrentStreamingService.IsLocalTorrentUrl(_args.StreamUrl))
            {
                if (!automatic) ShowSeekToast("Auto Sync is unavailable on P2P streams; use -0.5s / +0.5s");
                return;
            }

            CancelSubtitleAutoSync();
            int generation = _subtitleEditGeneration;
            string targetUrl = _activeExternalSubtitleUrl ?? string.Empty;
            string subtitlePath = _activeExternalSubtitlePath;
            var cues = new List<SubtitleAutoSync.Cue>(_activeExternalSubtitleCues);
            string streamUrl = _args.StreamUrl;
            IDictionary<string, string> headers = null;
            try
            {
                headers = _args.Stream?.BehaviorHints?.ProxyHeaders?.Request;
            }
            catch { }

            var cts = new CancellationTokenSource();
            _autoSyncCts = cts;
            ShowSeekToast(automatic ? "Auto-syncing add-on subtitles..." : "Auto-syncing subtitles to video...");
            P2PDiagnostics.Log($"[sub-autosync] start automatic={automatic} cues={cues.Count} lang={_currentSubtitleLanguageKey}");

            _ = Task.Run(async () =>
            {
                try
                {
                    long duration = 0;
                    for (int i = 0; i < 40 && !cts.IsCancellationRequested && !_disposed; i++)
                    {
                        try { duration = GetCurrentDurationMs(); } catch { }
                        if (duration > 0) break;
                        await Task.Delay(250, cts.Token);
                    }
                    if (duration <= 0 || cts.IsCancellationRequested || _disposed) return;
                    var result = await SubtitleAutoSync.TryComputeAsync(
                        streamUrl, cues, duration, headers, cts.Token);
                    RunOnUiSafe(() =>
                    {
                        OnSubtitleAutoSyncCompleted(result, generation, targetUrl, subtitlePath, automatic);
                    });
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    P2PDiagnostics.LogException("[sub-autosync] failed", ex);
                }
                finally
                {
                    RunOnUiSafe(() =>
                    {
                        if (ReferenceEquals(_autoSyncCts, cts)) _autoSyncCts = null;
                        try { cts.Dispose(); } catch { }
                    });
                }
            }, cts.Token);
        }

        private void OnSubtitleAutoSyncCompleted(
            SubtitleAutoSync.Result result, int generation, string targetUrl, string subtitlePath, bool automatic)
        {
            if (_disposed) return;
            if (generation != _subtitleEditGeneration ||
                !string.Equals(_activeExternalSubtitleUrl ?? string.Empty, targetUrl ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                P2PDiagnostics.Log("[sub-autosync] result discarded (subtitle changed)");
                return;
            }
            if (result == null || !result.Success)
            {
                P2PDiagnostics.Log($"[sub-autosync] no reliable match: {result?.Detail}");
                ShowSeekToast("Auto-sync couldn't match this subtitle; adjust manually");
                return;
            }

            if (result.NeedsRetime)
            {
                string tempDir = string.Empty;
                try { tempDir = ApplicationData.Current.TemporaryFolder.Path; } catch { }
                string retimed = SubtitleAutoSync.WriteRetimedSubtitleFile(
                    subtitlePath, result.Scale, result.InterceptMs, tempDir);
                if (string.IsNullOrWhiteSpace(retimed))
                {
                    ShowSeekToast("Auto-sync couldn't rescale this subtitle");
                    return;
                }
                _subtitleDelayMs = 0;
                ApplyVlcSubtitleDelay();
                UpdateSubtitleSyncLabel();
                _ = ReloadRetimedSubtitleAsync(retimed, generation);
                _activeExternalSubtitlePath = retimed;
                try
                {
                    var newCues = SubtitleAutoSync.ParseSubtitleFile(retimed);
                    if (newCues.Count > 0) _activeExternalSubtitleCues = newCues;
                }
                catch { }
                double pct = Math.Abs(result.Scale - 1.0) * 100.0;
                string sign = result.Scale >= 1.0 ? "+" : "-";
                ShowSeekToast($"Subtitles auto-synced to video ({sign}{pct:F1}% stretch)");
                P2PDiagnostics.Log($"[sub-autosync] applied timeremap scale={result.Scale:F5} automatic={automatic} {result.Detail}");
                return;
            }

            _subtitleDelayMs = (long)Math.Max(-300000, Math.Min(300000, result.InterceptMs));
            ApplyVlcSubtitleDelay();
            UpdateSubtitleSyncLabel();
            string offsetSign = _subtitleDelayMs >= 0 ? "+" : string.Empty;
            ShowSeekToast($"Subtitles auto-synced to video ({offsetSign}{_subtitleDelayMs / 1000.0:0.0}s)");
            P2PDiagnostics.Log($"[sub-autosync] applied offset={_subtitleDelayMs}ms automatic={automatic} {result.Detail}");
        }

        private async Task ReloadRetimedSubtitleAsync(string localPath, int generation)
        {
            try
            {
                if (_disposed || _mediaPlayer == null || string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath)) return;
                int beforeCount = 0;
                try { beforeCount = _mediaPlayer.SpuDescription != null ? _mediaPlayer.SpuDescription.Length : 0; } catch { }
                if (!_mediaPlayer.AddSlave(MediaSlaveType.Subtitle, new Uri(localPath).AbsoluteUri, true)) return;
                await Task.Delay(450);
                if (_disposed || _mediaPlayer == null || generation != _subtitleEditGeneration) return;
                try
                {
                    var spu = _mediaPlayer.SpuDescription;
                    if (spu != null && spu.Length > beforeCount)
                    {
                        var chosen = spu[spu.Length - 1];
                        if (chosen.Id != -1 && _mediaPlayer.Spu != chosen.Id) _mediaPlayer.SetSpu(chosen.Id);
                    }
                }
                catch { }
                UpdateSubtitleSyncLabel();
            }
            catch (Exception ex)
            {
                P2PDiagnostics.LogException("[sub-autosync] reload retimed subtitle failed", ex);
            }
        }

        private void AdjustSubtitleDelay(long deltaMs)
        {
            CancelSubtitleAutoSync();
            _subtitleEditGeneration++;
            _subtitleDelayMs = deltaMs == 0 ? 0 : Math.Max(-300000, Math.Min(300000, _subtitleDelayMs + deltaMs));
            PersistSubtitleOffset();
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

                // Same resolution as now, refresh rate closest to current.
                Func<HdmiDisplayMode, bool> sameResolution = m =>
                    m.ResolutionWidthInRawPixels == current.ResolutionWidthInRawPixels &&
                    m.ResolutionHeightInRawPixels == current.ResolutionHeightInRawPixels;
                Func<IEnumerable<HdmiDisplayMode>, HdmiDisplayMode> closestRefresh = modes =>
                    modes.OrderBy(m => Math.Abs(m.RefreshRate - current.RefreshRate)).FirstOrDefault();

                if (stream.HasDolbyVision)
                {
                    bestMode = closestRefresh(supported.Where(m =>
                        sameResolution(m) && m.IsDolbyVisionLowLatencySupported));
                    if (bestMode != null)
                    {
                        hdrOption = HdmiDisplayHdrOption.DolbyVisionLowLatency;
                    }
                }

                // Fall back to HDR10 (Eotf2084) for DV streams too: many TVs
                // support standard Dolby Vision but not low-latency DV, and a
                // DV-only stream has HasHdr10 == false, so without this the
                // display never switches out of SDR at all.
                if (bestMode == null && (stream.HasHdr10 || stream.HasDolbyVision))
                {
                    bestMode = closestRefresh(supported.Where(m =>
                        sameResolution(m) &&
                        (m.Is2086MetadataSupported || m.ColorSpace == HdmiDisplayColorSpace.BT2020)));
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
                    P2PDiagnostics.Log(
                        $"[hdr] stream dv={stream.HasDolbyVision} hdr10={stream.HasHdr10} " +
                        $"option={hdrOption} mode={bestMode.ResolutionWidthInRawPixels}x{bestMode.ResolutionHeightInRawPixels}@{bestMode.RefreshRate:0.##} switched={switched}");
                }
                else
                {
                    P2PDiagnostics.Log(
                        $"[hdr] no HDR display mode found at {current.ResolutionWidthInRawPixels}x{current.ResolutionHeightInRawPixels} " +
                        $"for stream dv={stream.HasDolbyVision} hdr10={stream.HasHdr10} ({supported.Count} supported modes)");
                }
            }
            catch (Exception ex)
            {
                try { P2PDiagnostics.LogException("[hdr] HDMI HDR switch failed", ex); } catch { }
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

        private async void SourcesButton_Click(object sender, RoutedEventArgs e)
        {
            // Save the exact playback position before returning to the stream list.
            // Choosing another source then resumes from that saved position.
            try { await SaveProgressAsync(isStopping: false); } catch { }
            MainShellPage.Current.GoBack();
        }

        private void CleanupNativeOnly()
        {
            try
            {
                _nativeVideoWatchdogTimer?.Stop();
                _nativeMediaOpened = false;
                _nativeTrackHandlersAttached = false;
                _nativeCueDiagCount = 0;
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
                _vlcChapters.Clear();
                _introStartMs = -1;
                _introEndMs = -1;
                _chapterProbeAttempts = 0;
                if (SkipIntroButton != null) SkipIntroButton.Visibility = Visibility.Collapsed;
                if (ChaptersButton != null) ChaptersButton.Visibility = Visibility.Collapsed;
            }
            catch
            {
            }
        }

        private void CleanupPlayer()
        {
            CancelSubtitleAutoSync();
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
