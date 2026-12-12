using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LibVLCSharp.Platforms.Windows;
using LibVLCSharp.Shared;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.System;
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
        private bool _useNativeEngine = true;
        private bool _nativeFallbackTriggered;
        private bool _nativeExternalSubRequested;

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
        private long _resumeOverrideMs;
        private int _aspectModeIndex;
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

            _args = e.Parameter as PlayerNavigationArgs;
            if (_args == null) return;

            // Use Native Xbox hardware player by default unless the stream requires custom HTTP proxy headers.
            var proxyHeaders = _args.Stream?.BehaviorHints?.ProxyHeaders?.Request;
            bool hasProxyHeaders = proxyHeaders != null && proxyHeaders.Any(kv => !string.IsNullOrWhiteSpace(kv.Value));
            _useNativeEngine = !hasProxyHeaders;
            UpdateEngineButtonLabel();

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
                    OsdOverlay.Visibility = Visibility.Collapsed;
                }
            };

            _seekToastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
            _seekToastTimer.Tick += (s, ev) =>
            {
                _seekToastTimer.Stop();
                SeekToast.Visibility = Visibility.Collapsed;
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

                _nativeSource = MediaSource.CreateFromUri(streamUri);
                _nativeItem = new MediaPlaybackItem(_nativeSource);
                _nativeItem.AudioTracksChanged += (s, ev) => RunOnUiSafe(ApplyNativeDefaultTracks);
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
                        BufferingText.Text = $"Buffering {(int)pct}%...";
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
                BufferingPanel.Visibility = Visibility.Collapsed;
                PlayPauseButton.Content = "⏸ Pause";

                long seekTarget = _resumeOverrideMs > 0 ? _resumeOverrideMs : _args.StartPositionMs;
                if (!_appliedInitialSeek && seekTarget > 5000 && _nativePlayer.PlaybackSession.CanSeek)
                {
                    _appliedInitialSeek = true;
                    _nativePlayer.PlaybackSession.Position = TimeSpan.FromMilliseconds(seekTarget);
                }

                ApplyNativeDefaultTracks();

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

        private void OnNativePlaybackStateChanged()
        {
            if (_disposed || _nativePlayer == null) return;
            var state = _nativePlayer.PlaybackSession.PlaybackState;
            if (state == MediaPlaybackState.Playing)
            {
                BufferingPanel.Visibility = Visibility.Collapsed;
                PlayPauseButton.Content = "⏸ Pause";
            }
            else if (state == MediaPlaybackState.Paused)
            {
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
                _nativeFallbackTriggered = true;
                SwitchToVlcFallback("Switching to VLC player for this format...");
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

                Core.Initialize();

                var options = new List<string>(_swapChainOptions ?? Array.Empty<string>())
                {
                    "--audio-language=en,eng,english",
                    "--sub-language=en,eng,english",
                    "--sub-text-scale=75",
                    "--network-caching=5000",
                    "--file-caching=3000",
                    "--live-caching=3000",
                    "--no-spdif",
                    "--no-audio-time-stretch",
                    "--avcodec-threads=4"
                };
                if (!SettingsService.Instance.Settings.HardwareDecoding)
                {
                    options.Add("--avcodec-hw=none");
                }

                try
                {
                    _libVLC = new LibVLC(options.ToArray());
                }
                catch
                {
                    var swOptions = new List<string>(_swapChainOptions ?? Array.Empty<string>())
                    {
                        "--audio-language=en,eng,english",
                        "--sub-language=en,eng,english",
                        "--sub-text-scale=75",
                        "--network-caching=5000",
                        "--file-caching=3000",
                        "--live-caching=3000",
                        "--no-spdif",
                        "--no-audio-time-stretch",
                        "--avcodec-threads=4",
                        "--avcodec-hw=none"
                    };
                    _libVLC = new LibVLC(swOptions.ToArray());
                }

                _mediaPlayer = new VlcMediaPlayer(_libVLC);
                VideoView.MediaPlayer = _mediaPlayer;

                _mediaPlayer.Playing += (s, ev) => RunOnUiSafe(OnVlcPlaying);
                _mediaPlayer.Paused += (s, ev) => RunOnUiSafe(() => PlayPauseButton.Content = "▶ Play");
                _mediaPlayer.Buffering += (s, ev) => RunOnUiSafe(() =>
                {
                    BufferingPanel.Visibility = ev.Cache < 100f ? Visibility.Visible : Visibility.Collapsed;
                    BufferingText.Text = $"Buffering {(int)ev.Cache}%...";
                });
                _mediaPlayer.EncounteredError += (s, ev) => RunOnUiSafe(() =>
                {
                    BufferingPanel.Visibility = Visibility.Visible;
                    BufferingText.Text = "Playback error. Try another stream source.";
                });
                _mediaPlayer.EndReached += (s, ev) => RunOnUiSafe(OnEndReached);

                _currentMedia = new Media(_libVLC, streamUri);
                _currentMedia.AddOption(":network-caching=5000");
                _currentMedia.AddOption(":http-reconnect");
                _currentMedia.AddOption(":sub-text-scale=75");
                var headers = _args.Stream?.BehaviorHints?.ProxyHeaders?.Request;
                if (headers != null)
                {
                    foreach (var kv in headers)
                    {
                        if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                        if (string.Equals(kv.Key, "User-Agent", StringComparison.OrdinalIgnoreCase))
                            _currentMedia.AddOption($":http-user-agent={kv.Value}");
                        else if (string.Equals(kv.Key, "Referer", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(kv.Key, "Referrer", StringComparison.OrdinalIgnoreCase))
                            _currentMedia.AddOption($":http-referrer={kv.Value}");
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
                BufferingPanel.Visibility = Visibility.Collapsed;
                PlayPauseButton.Content = "⏸ Pause";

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
                    int cur = _nativeItem.AudioTracks.SelectedIndex;
                    bool curIsEng = cur >= 0 && cur < _nativeItem.AudioTracks.Count &&
                        (IsEnglishTrackName(_nativeItem.AudioTracks[cur].Language) || IsEnglishTrackName(_nativeItem.AudioTracks[cur].Label));
                    if (!curIsEng)
                    {
                        for (int i = 0; i < _nativeItem.AudioTracks.Count; i++)
                        {
                            var t = _nativeItem.AudioTracks[i];
                            if (IsEnglishTrackName(t.Language) || IsEnglishTrackName(t.Label))
                            {
                                _nativeItem.AudioTracks.SelectedIndex = i;
                                break;
                            }
                        }
                    }
                }

                if (!_subtitlePreferenceApplied && _nativeItem.TimedMetadataTracks != null)
                {
                    int engIdx = -1;
                    for (int i = 0; i < _nativeItem.TimedMetadataTracks.Count; i++)
                    {
                        var t = _nativeItem.TimedMetadataTracks[i];
                        if (t.TimedMetadataKind != TimedMetadataKind.Subtitle && t.TimedMetadataKind != TimedMetadataKind.Caption)
                            continue;
                        if (IsEnglishTrackName(t.Language) || IsEnglishTrackName(t.Label))
                        {
                            engIdx = i;
                            break;
                        }
                    }

                    if (engIdx >= 0)
                    {
                        for (int i = 0; i < _nativeItem.TimedMetadataTracks.Count; i++)
                        {
                            _nativeItem.TimedMetadataTracks.SetPresentationMode((uint)i,
                                i == engIdx ? TimedMetadataTrackPresentationMode.PlatformPresented : TimedMetadataTrackPresentationMode.Disabled);
                        }
                        _subtitlePreferenceApplied = true;
                    }
                    else if (!_nativeExternalSubRequested && _nativeSource != null)
                    {
                        var engExt = _externalSubtitles.FirstOrDefault(s =>
                            !string.IsNullOrWhiteSpace(s.Url) && IsEnglishTrackName(s.Lang));
                        if (engExt != null && Uri.TryCreate(engExt.Url, UriKind.Absolute, out var subUri))
                        {
                            _nativeExternalSubRequested = true;
                            var tts = TimedTextSource.CreateFromUri(subUri);
                            tts.Resolved += (s, ev) =>
                            {
                                if (ev.Error == null && ev.Tracks.Count > 0)
                                {
                                    ev.Tracks[0].Label = $"English ({engExt.AddonName})";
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
                    if (currentAudio.Id <= 0 || !IsEnglishTrackName(currentAudio.Name))
                    {
                        var engAudio = audioTracks.FirstOrDefault(t => t.Id != -1 && IsEnglishTrackName(t.Name));
                        if (engAudio.Id > 0)
                        {
                            _mediaPlayer.SetAudioTrack(engAudio.Id);
                        }
                    }
                }

                if (!_subtitlePreferenceApplied)
                {
                    var spuTracks = _mediaPlayer.SpuDescription;
                    if (spuTracks != null && spuTracks.Length > 0)
                    {
                        var engSub = spuTracks.FirstOrDefault(t => t.Id != -1 && IsEnglishTrackName(t.Name));
                        if (engSub.Id > 0)
                        {
                            _mediaPlayer.SetSpu(engSub.Id);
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

        private void TryApplyVlcExternalEnglishSubtitle()
        {
            if (_disposed || _mediaPlayer == null || _subtitlePreferenceApplied) return;
            try
            {
                var engExt = _externalSubtitles.FirstOrDefault(s =>
                    !string.IsNullOrWhiteSpace(s.Url) && IsEnglishTrackName(s.Lang));
                if (engExt != null)
                {
                    _mediaPlayer.AddSlave(MediaSlaveType.Subtitle, engExt.Url, true);
                    _subtitlePreferenceApplied = true;
                }
            }
            catch
            {
            }
        }

        private static bool IsEnglishTrackName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            return Regex.IsMatch(value, @"(^|[\s\[\(\-_:,/])(en|eng|english)([\s\]\)\-_:,/]|$)", RegexOptions.IgnoreCase);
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
                await TraktService.Instance.ScrobbleAsync(
                    pct >= 85 ? "stop" : "pause",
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
            if (OsdOverlay.Visibility == Visibility.Visible)
            {
                OsdOverlay.Visibility = Visibility.Collapsed;
                return true;
            }
            return false;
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

            if (key == VirtualKey.GamepadMenu || key == VirtualKey.GamepadY)
            {
                if (TrackPanel.Visibility == Visibility.Visible)
                {
                    CloseTrackPanel();
                }
                else
                {
                    bool show = OsdOverlay.Visibility != Visibility.Visible;
                    OsdOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    if (show)
                    {
                        PlayPauseButton.Focus(FocusState.Programmatic);
                        ResetOsdTimer();
                    }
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
                    SeekBy(-30000);
                    ShowSeekToast("⏪ -30s");
                    e.Handled = true;
                }
                else if (key == VirtualKey.GamepadDPadRight || key == VirtualKey.Right)
                {
                    SeekBy(30000);
                    ShowSeekToast("+30s ⏩");
                    e.Handled = true;
                }
                else if (key == VirtualKey.GamepadDPadUp || key == VirtualKey.GamepadDPadDown ||
                         key == VirtualKey.GamepadA)
                {
                    OsdOverlay.Visibility = Visibility.Visible;
                    PlayPauseButton.Focus(FocusState.Programmatic);
                    ResetOsdTimer();
                    e.Handled = true;
                }
            }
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
                long target = Math.Max(0, Math.Min(_mediaPlayer.Length, _mediaPlayer.Time + deltaMs));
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
            OpenTrackPanel("Audio Tracks", choices);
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

            OpenTrackPanel("Subtitles", choices);
        }

        private async void OpenTrackPanel(string title, List<PlayerTrackChoice> choices)
        {
            TrackPanelTitle.Text = title;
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

        private void TrackPanelList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (!(e.ClickedItem is PlayerTrackChoice choice)) return;

            if (_useNativeEngine)
            {
                if (_nativeItem == null) return;
                if (choice.DisableSubtitles)
                {
                    _subtitlePreferenceApplied = true;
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
                    for (int i = 0; i < _nativeItem.TimedMetadataTracks.Count; i++)
                    {
                        _nativeItem.TimedMetadataTracks.SetPresentationMode((uint)i,
                            i == choice.TrackId.Value ? TimedMetadataTrackPresentationMode.PlatformPresented : TimedMetadataTrackPresentationMode.Disabled);
                    }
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
                                for (int i = 0; i < _nativeItem.TimedMetadataTracks.Count; i++)
                                {
                                    _nativeItem.TimedMetadataTracks.SetPresentationMode((uint)i,
                                        i == targetIdx ? TimedMetadataTrackPresentationMode.PlatformPresented : TimedMetadataTrackPresentationMode.Disabled);
                                }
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
                    _mediaPlayer.AddSlave(MediaSlaveType.Subtitle, choice.ExternalSubUrl, true);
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

        private void ExitPlayerButton_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current.GoBack();
        }

        private void CleanupNativeOnly()
        {
            try
            {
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
