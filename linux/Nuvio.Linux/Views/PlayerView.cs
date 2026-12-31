using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using Nuvio.Core.Models;
using Nuvio.Core.Services;
using SubtitleTrack = Nuvio.Core.Models.SubtitleTrack;

namespace Nuvio.Linux;

/// <summary>
/// Embedded, Xbox-style playback UI. Video is rendered by libvlc into an
/// Avalonia VideoView; the controls live in the VideoView's transparent overlay
/// window so they remain usable over the native video surface on X11/Wayland.
/// </summary>
public sealed class PlayerView : UserControl
{
    private static readonly Regex OpeningChapterRegex = new(@"^\s*(op(ening)?)(\s*(credits|theme))?\s*\d*(\s*[-:|(""\u2013\u2014]\s*.*)?\s*$", RegexOptions.IgnoreCase);
    private static readonly Regex EndingChapterRegex = new(@"^\s*(ed|ending)(\s*(credits|theme))?\s*\d*(\s*[-:|(""\u2013\u2014]\s*.*)?\s*$", RegexOptions.IgnoreCase);
    private static readonly Regex CreditsChapterRegex = new(@"^\s*(end|closing)?\s*credits\s*$", RegexOptions.IgnoreCase);
    private static readonly Regex IntroChapterRegex = new(@"^\s*intro\s*$", RegexOptions.IgnoreCase);
    private static readonly Regex PostCreditsChapterRegex = new(@"(post|mid|after)[\s-]credits", RegexOptions.IgnoreCase);
    private static readonly Regex SubtitleTagRegex = new(@"\{\\[^}]*\}|</?[a-zA-Z][^>]*>", RegexOptions.Compiled);

    private readonly MainWindow _shell;
    private readonly PlayerArgs _args;
    private readonly VideoView _videoView;
    private readonly Grid _overlayRoot;
    private readonly Border _inputCatcher;
    private readonly Grid _osd;

    private readonly TextBlock _titleText;
    private readonly TextBlock _subtitleText;
    private readonly TextBlock _trackBadgeText;
    private readonly Slider _seekSlider;
    private readonly TextBlock _positionText;
    private readonly TextBlock _durationText;
    private readonly Button _playPauseButton;
    private readonly Button _nextEpisodeButton;
    private readonly Button _chaptersButton;
    private readonly Button _episodesButton;
    private readonly Button _aspectButton;
    private readonly Button _fullscreenButton;
    private readonly Button _skipIntroButton;

    private readonly Border _bufferingPanel;
    private readonly TextBlock _bufferingText;
    private readonly Border _seekToast;
    private readonly TextBlock _seekToastText;
    private readonly Border _upNextPanel;
    private readonly TextBlock _upNextTitle;
    private readonly TextBlock _upNextCountdown;
    private readonly Button _upNextPlay;
    private readonly Button _upNextDismiss;
    private readonly Border _errorPanel;
    private readonly TextBlock _errorText;
    private readonly Button _errorBackButton;

    private readonly Border _trackPanel;
    private TextBlock _panelTitle;
    private TextBox _episodeSearchBox;
    private Border _subtitleSyncBar;
    private TextBlock _subtitleSyncLabel;
    private Border _audioSyncBar;
    private TextBlock _audioSyncLabel;
    private StackPanel _panelList;
    private Button _panelCloseButton;

    private readonly DispatcherTimer _progressTimer;
    private readonly DispatcherTimer _osdHideTimer;
    private readonly DispatcherTimer _seekToastTimer;

    private readonly HashSet<string> _preferredLanguageTokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _preferredLanguageOrdered = new();
    private readonly HashSet<string> _downloadedSubtitleFiles = new(StringComparer.OrdinalIgnoreCase);
    private List<SubtitleTrack> _externalSubtitles = new();
    private bool _externalSubtitlesLoaded;

    private LibVLC _libVlc;
    private MediaPlayer _mediaPlayer;
    private Media _currentMedia;

    private bool _videoInitialized;
    private bool _loaded;
    private bool _playbackStarted;
    private bool _disposed;
    private bool _exiting;
    private bool _ended;
    private bool _teardownStarted;
    private volatile bool _firstPlayingHandled;
    private bool _appliedInitialSeek;
    private bool _scrobbledStart;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private bool _seeking;
    private int _subtitleProbeAttempts;
    private int _subtitleEditGeneration;
    private CancellationTokenSource _autoSyncCts;
    private string _activeExternalFilePath;
    private List<SubtitleAutoSync.Cue> _activeExternalCues = new();
    private bool _updatingSlider;
    private bool _panelOpen;
    private string _panelKind = string.Empty;
    private List<PanelChoice> _panelChoices = new();
    private List<PanelChoice> _episodeChoices = new();
    private string _activeExternalSubUrl;
    private long _lastSaveTickMs;
    private long _lastDisplayedSecond = -1;
    private long _lastToggleTickMs;
    private long _pausedAtMs;
    private long _durationMs;
    private int _subDelayMs;
    private int _audioDelayMs;
    private bool _subtitlePreferenceApplied;
    private bool _userSubtitlesOff;
    private int? _userAudioTrackId;
    private string _currentSubtitleLanguageKey = string.Empty;
    private bool _audioPreferenceApplied;

    private readonly List<ChapterDescription> _vlcChapters = new();
    private long _introStartMs = -1;
    private long _introEndMs = -1;
    private long _creditsStartMs = -1;
    private long _creditsEndMs = -1;
    private long _postCreditsEndMs = -1;
    private bool _autoSkippedIntro;
    private bool _autoSkippedOutro;
    private int _chapterProbeAttempts;

    private bool _upNextShown;
    private bool _upNextDismissed;
    private int _upNextCountdownSeconds;
    private VideoEpisode _upNextEpisode;

    private int _aspectModeIndex;
    private int _bufferingPercent = -1;
    private static readonly string[] AspectRatios = { null, "16:9", "21:9", "4:3" };
    private static readonly string[] AspectLabels = { "Fit", "16:9", "21:9", "4:3" };

    private readonly HttpClient _subHttp;

    private sealed class PanelChoice
    {
        public string Label { get; set; } = string.Empty;
        public string LanguageKey { get; set; } = string.Empty;
        public bool Selected { get; set; }
        public bool Disabled { get; set; }
        public Action OnSelect { get; set; }
    }

    public PlayerView(MainWindow shell, PlayerArgs args)
    {
        _shell = shell;
        _args = args ?? new PlayerArgs();
        _subDelayMs = SettingsService.Instance.Settings.SubtitleDelayMs;
        _audioDelayMs = SettingsService.Instance.Settings.AudioDelayMs;

        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        };
        _subHttp = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        AppInfo.ApplyUserAgent(_subHttp);

        DetectSystemLanguagePreference();

        _videoView = new VideoView
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _videoView.Initialized += (_, _) =>
        {
            _videoInitialized = true;
            MaybeStartPlayback();
        };

        _overlayRoot = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ClipToBounds = true
        };
        _overlayRoot.AddHandler(InputElement.KeyDownEvent, OnOverlayKeyDown, RoutingStrategies.Bubble);
        _overlayRoot.PointerMoved += OnOverlayPointerMoved;

        _inputCatcher = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            Focusable = true
        };
        _inputCatcher.PointerPressed += OnInputCatcherPressed;
        _overlayRoot.Children.Add(_inputCatcher);

        // ---------- Primary overlay ----------
        _titleText = Ui.Label(_args.Title ?? "Playing", 28, true, Brushes.White, wrap: false, maxLines: 1, trim: true);
        _subtitleText = Ui.Label(BuildSubtitleLine(), 15, false, new SolidColorBrush(Color.Parse("#E6FFFFFF")), wrap: false, maxLines: 1, trim: true);
        _trackBadgeText = Ui.Label(string.Empty, 12, true, new SolidColorBrush(Color.Parse("#FFB8D8FF")), wrap: false, maxLines: 1, trim: true);
        _trackBadgeText.IsVisible = false;

        _seekSlider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            Height = 40,
            MinHeight = 36,
            Margin = new Thickness(0, 2, 0, 6),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false
        };
        _seekSlider.PointerPressed += (_, _) => _seeking = true;
        _seekSlider.PointerReleased += (_, _) =>
        {
            if (!_seeking) return;
            _seeking = false;
            SeekTo((long)Math.Round(_seekSlider.Value));
        };
        _seekSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            if (_updatingSlider || _seeking || _disposed || _ended) return;
            if (!_seekSlider.IsFocused) return;
            SeekTo((long)Math.Round(_seekSlider.Value));
        };

        _positionText = Ui.Label("00:00", 14, false, new SolidColorBrush(Color.Parse("#E6FFFFFF")), wrap: false);
        _durationText = Ui.Label("00:00", 14, false, new SolidColorBrush(Color.Parse("#E6FFFFFF")), wrap: false);

        _playPauseButton = MakePlayerButton("▶", TogglePlayPause, "Play / Pause");
        _nextEpisodeButton = MakePlayerButton("⏭", () => { if (TryGetNextEpisode(out var next)) _ = GoToEpisodeAsync(next); }, "Next episode");
        _nextEpisodeButton.IsVisible = false;
        var back30 = MakeTextButton("↺ 30s", () => SeekBy(-30000), "Back 30 seconds");
        var fwd30 = MakeTextButton("30s ↻", () => SeekBy(30000), "Forward 30 seconds");
        _chaptersButton = MakeTextButton("Chapters", OpenChaptersPanel, "Chapters");
        _chaptersButton.IsVisible = false;
        _episodesButton = MakeTextButton("Episodes", OpenEpisodesPanel, "Episodes");
        _episodesButton.IsVisible = false;
        _aspectButton = MakeTextButton("Fit", CycleAspectRatio, "Aspect ratio");
        _fullscreenButton = MakeTextButton("⛶", ToggleFullscreen, "Fullscreen");

        var subtitlesButton = MakeTextButton("CC", OpenSubtitlesPanel, "Subtitles");
        var audioButton = MakeTextButton("Audio", OpenAudioPanel, "Audio tracks");
        var sourcesButton = MakeTextButton("Sources", () => _ = ExitToStreamsAsync(fallback: false), "Back to sources");

        var topBar = new Border
        {
            Background = VerticalGradient("#B3000000", "#00000000"),
            Padding = new Thickness(30, 20, 30, 26),
            Child = BuildTopBar()
        };
        Grid.SetRow(topBar, 0);

        var bottomControls = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(0, 6, 0, 0)
        };
        var primaryButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        primaryButtons.Children.Add(_playPauseButton);
        primaryButtons.Children.Add(_nextEpisodeButton);
        primaryButtons.Children.Add(back30);
        primaryButtons.Children.Add(fwd30);
        Grid.SetColumn(primaryButtons, 0);
        bottomControls.Children.Add(primaryButtons);

        var secondaryButtons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        secondaryButtons.Children.Add(subtitlesButton);
        secondaryButtons.Children.Add(audioButton);
        secondaryButtons.Children.Add(_chaptersButton);
        secondaryButtons.Children.Add(sourcesButton);
        secondaryButtons.Children.Add(_episodesButton);
        secondaryButtons.Children.Add(_aspectButton);
        secondaryButtons.Children.Add(_fullscreenButton);
        Grid.SetColumn(secondaryButtons, 2);
        bottomControls.Children.Add(secondaryButtons);

        var timeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 6,
            Margin = new Thickness(0, 2, 0, 0)
        };
        timeRow.Children.Add(_positionText);
        timeRow.Children.Add(Ui.Label("/", 14, false, new SolidColorBrush(Color.Parse("#99FFFFFF")), wrap: false));
        timeRow.Children.Add(_durationText);

        var bottomStack = new StackPanel { Spacing = 7 };
        var titleStack = new StackPanel { Spacing = 1 };
        titleStack.Children.Add(_titleText);
        titleStack.Children.Add(_subtitleText);
        titleStack.Children.Add(_trackBadgeText);
        bottomStack.Children.Add(titleStack);
        bottomStack.Children.Add(_seekSlider);
        bottomStack.Children.Add(bottomControls);
        bottomStack.Children.Add(timeRow);

        var bottomBar = new Border
        {
            Background = VerticalGradient("#00000000", "#E6000000"),
            Padding = new Thickness(44, 26, 44, 34),
            ClipToBounds = false,
            Child = bottomStack
        };
        Grid.SetRow(bottomBar, 2);

        _osd = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto")
        };
        _osd.Children.Add(topBar);
        _osd.Children.Add(bottomBar);
        _overlayRoot.Children.Add(_osd);

        // ---------- Skip Intro ----------
        _skipIntroButton = new Button
        {
            Content = "⏭ Skip Intro",
            Background = Ui.Accent,
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(20, 12),
            FontSize = 15,
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 44, 148),
            IsVisible = false,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        _skipIntroButton.Click += (_, _) => SkipIntro();
        _overlayRoot.Children.Add(_skipIntroButton);

        // ---------- Up Next ----------
        _upNextTitle = Ui.Label("", 16, true, Brushes.White, maxLines: 2);
        _upNextCountdown = Ui.Label("UP NEXT IN 10s", 12, true, Ui.Accent, wrap: false);
        _upNextPlay = Ui.Btn("▶ Play Now", () => StartNextEpisode(), primary: true, width: 140);
        _upNextDismiss = Ui.Btn("Dismiss", () => DismissUpNext(), width: 110);
        var upNextButtons = Ui.HRow(6);
        upNextButtons.Children.Add(_upNextPlay);
        upNextButtons.Children.Add(_upNextDismiss);
        var upNextStack = new StackPanel { Spacing = 10 };
        upNextStack.Children.Add(_upNextCountdown);
        upNextStack.Children.Add(_upNextTitle);
        upNextStack.Children.Add(upNextButtons);
        _upNextPanel = new Border
        {
            Width = 380,
            Background = new SolidColorBrush(Color.Parse("#EE141414")),
            BorderBrush = Ui.Accent,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(20, 16),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 44, 148),
            Child = upNextStack,
            IsVisible = false,
            ZIndex = 30
        };
        _overlayRoot.Children.Add(_upNextPanel);

        // ---------- Buffering ----------
        _bufferingText = Ui.Label("Loading stream...", 16, true, Brushes.White);
        _bufferingText.HorizontalAlignment = HorizontalAlignment.Center;
        _bufferingText.TextAlignment = TextAlignment.Center;
        var progress = new ProgressBar
        {
            Width = 260,
            Height = 5,
            IsIndeterminate = true,
            Foreground = Ui.Accent,
            Background = new SolidColorBrush(Color.Parse("#44FFFFFF"))
        };
        var bufferingStack = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
        bufferingStack.Children.Add(progress);
        bufferingStack.Children.Add(_bufferingText);
        _bufferingPanel = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#B3000000")),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(34, 26),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = bufferingStack,
            ZIndex = 35
        };
        _overlayRoot.Children.Add(_bufferingPanel);

        // ---------- Seek toast ----------
        _seekToastText = Ui.Label("", 18, true, Brushes.White, wrap: false);
        _seekToast = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#CC000000")),
            BorderBrush = new SolidColorBrush(Color.Parse("#33FFFFFF")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(22, 12),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 104),
            IsHitTestVisible = false,
            IsVisible = false,
            Child = _seekToastText,
            ZIndex = 40
        };
        _overlayRoot.Children.Add(_seekToast);

        // ---------- Error panel ----------
        _errorText = Ui.Label("Playback failed", 18, true, Brushes.White);
        _errorText.TextAlignment = TextAlignment.Center;
        _errorBackButton = Ui.Btn("Back to streams", () => _ = ExitToStreamsAsync(fallback: true, save: false), primary: true, width: 190);
        _errorBackButton.HorizontalAlignment = HorizontalAlignment.Center;
        var errorStack = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center };
        errorStack.Children.Add(_errorText);
        errorStack.Children.Add(_errorBackButton);
        _errorPanel = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#E6141414")),
            BorderBrush = Ui.Accent,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(30, 24),
            MinWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = errorStack,
            IsVisible = false,
            ZIndex = 80
        };
        _overlayRoot.Children.Add(_errorPanel);

        // ---------- Track / chapter / episode side panel ----------
        _trackPanel = BuildTrackPanel();
        _overlayRoot.Children.Add(_trackPanel);

        // Add the overlay as VideoView content. LibVLCSharp.Avalonia mirrors it
        // in a transparent child window above the native video surface.
        _videoView.Content = _overlayRoot;

        var rootGrid = new Grid { Background = Brushes.Black };
        rootGrid.Children.Add(_videoView);
        Content = rootGrid;

        _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _progressTimer.Tick += (_, _) => OnProgressTick();

        _osdHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _osdHideTimer.Tick += (_, _) => OnOsdHideTimerTick();

        _seekToastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        _seekToastTimer.Tick += (_, _) =>
        {
            _seekToastTimer.Stop();
            _seekToast.IsVisible = false;
        };

        UpdateSyncLabels();
        UpdateTrackBadge();
        UpdateNextEpisodeAndEpisodesButtons();

        Loaded += (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            _shell.EnterPlayerMode();
            _progressTimer.Start();
            ResetOsdTimer();
            MaybeStartPlayback();
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && _osd.IsVisible)
                {
                    try { _playPauseButton.Focus(); } catch { }
                }
            }, DispatcherPriority.Background);
        };
        Unloaded += (_, _) =>
        {
            _disposed = true;
            StopTimers();
            try { _videoView.MediaPlayer = null; } catch { }
            if (!_exiting && !_teardownStarted)
            {
                _exiting = true;
                _ = SaveProgressAsync(ended: false);
                _ = TeardownVlcAsync();
            }
            _shell.ExitPlayerMode();
        };
    }

    // =====================================================================
    // UI construction helpers
    // =====================================================================

    private Control BuildTopBar()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var exitBtn = MakePlayerButton("←", () => _ = ExitToStreamsAsync(fallback: false), "Exit player");
        exitBtn.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(exitBtn, 0);
        grid.Children.Add(exitBtn);
        var brand = Ui.Label("NUVIO", 13, true, new SolidColorBrush(Color.Parse("#99FFFFFF")), wrap: false);
        brand.HorizontalAlignment = HorizontalAlignment.Right;
        brand.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(brand, 2);
        grid.Children.Add(brand);
        return grid;
    }

    private Border BuildTrackPanel()
    {
        _panelTitle = Ui.Label("Tracks", 22, true, Brushes.White);
        var closeTop = MakePlayerButton("✕", ClosePanel, "Close panel");
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 14) };
        header.Children.Add(_panelTitle);
        Grid.SetColumn(closeTop, 1);
        header.Children.Add(closeTop);
        Grid.SetRow(header, 0);

        _episodeSearchBox = new TextBox
        {
            Watermark = "Search episodes...",
            Margin = new Thickness(0, 0, 0, 12),
            IsVisible = false
        };
        _episodeSearchBox.TextChanged += (_, _) =>
        {
            if (!_panelOpen || _panelKind != "episodes") return;
            string query = _episodeSearchBox.Text?.Trim() ?? string.Empty;
            var filtered = string.IsNullOrEmpty(query)
                ? _episodeChoices
                : _episodeChoices.Where(c => c.Label.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
            RenderPanelChoices(filtered);
        };
        Grid.SetRow(_episodeSearchBox, 1);

        _subtitleSyncLabel = Ui.Label("Subtitle Sync: 0.0s", 13, true, new SolidColorBrush(Color.Parse("#FFCCCCCC")));
        var subSyncButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        subSyncButtons.Children.Add(Ui.Btn("-0.5s", () => AdjustSubtitleDelay(-500), width: 68));
        subSyncButtons.Children.Add(Ui.Btn("Reset", () => AdjustSubtitleDelay(0, reset: true), width: 72));
        subSyncButtons.Children.Add(Ui.Btn("+0.5s", () => AdjustSubtitleDelay(500), width: 68));
        subSyncButtons.Children.Add(Ui.Btn("Auto Sync", () => _ = RunManualAutoSyncAsync(), primary: true, width: 96));
        var subSyncStack = new StackPanel { Spacing = 8 };
        subSyncStack.Children.Add(_subtitleSyncLabel);
        subSyncStack.Children.Add(subSyncButtons);
        _subtitleSyncBar = new Border { Child = subSyncStack, Margin = new Thickness(0, 0, 0, 12), IsVisible = false };
        Grid.SetRow(_subtitleSyncBar, 2);

        _audioSyncLabel = Ui.Label("Audio Delay: 0.0s", 13, true, new SolidColorBrush(Color.Parse("#FFCCCCCC")));
        var audioSyncButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        audioSyncButtons.Children.Add(Ui.Btn("-0.1s", () => AdjustAudioDelay(-100), width: 75));
        audioSyncButtons.Children.Add(Ui.Btn("Reset", () => AdjustAudioDelay(0, reset: true), width: 80));
        audioSyncButtons.Children.Add(Ui.Btn("+0.1s", () => AdjustAudioDelay(100), width: 75));
        var audioSyncStack = new StackPanel { Spacing = 8 };
        audioSyncStack.Children.Add(_audioSyncLabel);
        audioSyncStack.Children.Add(audioSyncButtons);
        _audioSyncBar = new Border { Child = audioSyncStack, Margin = new Thickness(0, 0, 0, 12), IsVisible = false };
        Grid.SetRow(_audioSyncBar, 3);

        _panelList = new StackPanel { Spacing = 6 };
        var listScroll = new ScrollViewer
        {
            Content = _panelList,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 2, 0, 10)
        };
        Grid.SetRow(listScroll, 4);

        _panelCloseButton = Ui.Btn("Close", ClosePanel);
        _panelCloseButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetRow(_panelCloseButton, 5);

        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto"),
            Margin = new Thickness(0)
        };
        grid.Children.Add(header);
        grid.Children.Add(_episodeSearchBox);
        grid.Children.Add(_subtitleSyncBar);
        grid.Children.Add(_audioSyncBar);
        grid.Children.Add(listScroll);
        grid.Children.Add(_panelCloseButton);

        return new Border
        {
            Width = 420,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Color.Parse("#F2141414")),
            BorderBrush = new SolidColorBrush(Color.Parse("#33FFFFFF")),
            BorderThickness = new Thickness(1, 0, 0, 0),
            Padding = new Thickness(24, 26, 20, 22),
            Child = grid,
            IsVisible = false,
            ZIndex = 60
        };
    }

    private static Button MakePlayerButton(string content, Action onClick, string tooltip)
    {
        var btn = new Button
        {
            Content = content,
            Width = 48,
            Height = 48,
            MinWidth = 48,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(24),
            Background = new SolidColorBrush(Color.Parse("#26000000")),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(2),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        if (!string.IsNullOrWhiteSpace(tooltip)) ToolTip.SetTip(btn, tooltip);
        var normal = btn.Background;
        btn.PointerEntered += (_, _) => btn.Background = new SolidColorBrush(Color.Parse("#38FFFFFF"));
        btn.PointerExited += (_, _) => btn.Background = normal;
        btn.Click += (_, _) => onClick?.Invoke();
        return btn;
    }

    private static Button MakeTextButton(string content, Action onClick, string tooltip)
    {
        var btn = new Button
        {
            Content = content,
            Height = 48,
            MinWidth = 48,
            Padding = new Thickness(15, 0),
            CornerRadius = new CornerRadius(24),
            Background = new SolidColorBrush(Color.Parse("#26000000")),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(2),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        if (!string.IsNullOrWhiteSpace(tooltip)) ToolTip.SetTip(btn, tooltip);
        var normal = btn.Background;
        btn.PointerEntered += (_, _) => btn.Background = new SolidColorBrush(Color.Parse("#38FFFFFF"));
        btn.PointerExited += (_, _) => btn.Background = normal;
        btn.Click += (_, _) => onClick?.Invoke();
        return btn;
    }

    private static LinearGradientBrush VerticalGradient(string top, string bottom)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative)
        };
        brush.GradientStops.Add(new GradientStop(Color.Parse(top), 0));
        brush.GradientStops.Add(new GradientStop(Color.Parse(bottom), 1));
        return brush;
    }

    private string BuildSubtitleLine()
    {
        if (_args.Season.HasValue && _args.EpisodeNumber.HasValue)
        {
            string ep = $"S{_args.Season:D2}E{_args.EpisodeNumber:D2}";
            return string.IsNullOrWhiteSpace(_args.EpisodeTitle) ? ep : $"{ep}  •  {_args.EpisodeTitle}";
        }
        return _args.Stream?.AddonName ?? _args.ContentType?.ToUpperInvariant() ?? string.Empty;
    }

    // =====================================================================
    // Start / playback lifecycle
    // =====================================================================

    private void MaybeStartPlayback()
    {
        if (!_loaded || !_videoInitialized || _playbackStarted || _disposed) return;
        _playbackStarted = true;
        StartPlayback();
    }

    private void StartPlayback()
    {
        try
        {
            LibVLCSharp.Shared.Core.Initialize();
            var options = BuildVlcOptions();
            _libVlc = new LibVLC(options.ToArray());
            _mediaPlayer = new MediaPlayer(_libVlc);
            _mediaPlayer.EnableKeyInput = false;
            _mediaPlayer.EnableMouseInput = false;

            _videoView.MediaPlayer = _mediaPlayer;

            _mediaPlayer.Playing += (_, _) => Dispatcher.UIThread.Post(OnPlaying);
            _mediaPlayer.Paused += (_, _) => Dispatcher.UIThread.Post(OnPaused);
            _mediaPlayer.Stopped += (_, _) => Dispatcher.UIThread.Post(UpdatePlayPauseIcon);
            _mediaPlayer.Buffering += (_, ev) => Dispatcher.UIThread.Post(() => OnBuffering(ev.Cache));
            _mediaPlayer.EncounteredError += (_, _) => Dispatcher.UIThread.Post(OnEncounteredError);
            _mediaPlayer.EndReached += (_, _) => Dispatcher.UIThread.Post(() => _ = HandleEndReachedAsync());
            _mediaPlayer.ESAdded += (_, _) => Dispatcher.UIThread.Post(OnElementaryStreamAdded);
            _mediaPlayer.ESSelected += (_, _) => Dispatcher.UIThread.Post(UpdateTrackBadge);

            var streamUri = new Uri(_args.StreamUrl, UriKind.Absolute);
            _currentMedia = new Media(_libVlc, streamUri);
            bool isLocalP2P = TorrentStreamingService.IsLocalTorrentUrl(_args.StreamUrl);
            int bufferMs = Math.Max(1000, Math.Min(30000, SettingsService.Instance.Settings.NetworkBufferSeconds * 1000));
            int cacheMs = isLocalP2P ? Math.Min(bufferMs, 2500) : bufferMs;
            _currentMedia.AddOption($":network-caching={cacheMs}");
            _currentMedia.AddOption(":http-reconnect");
            ApplyProxyHeaderOptions(_currentMedia);

            P2PDiagnostics.Log(
                $"[linux] VLC start url={(_args.StreamUrl ?? string.Empty).Split('?')[0]} localP2P={isLocalP2P} cacheMs={cacheMs} hw={SettingsService.Instance.Settings.HardwareDecoding}");
            TorrentStreamingService.Instance.LogPlaybackEvent("player: VLC start requested");

            if (isLocalP2P)
                TorrentStreamingService.Instance.FirstByteTimeout += OnP2PFirstByteTimeout;

            _bufferingPanel.IsVisible = true;
            _bufferingText.Text = isLocalP2P ? "Starting P2P stream..." : "Loading stream...";
            _osd.IsVisible = true;
            ResetOsdTimer();

            bool ok = _mediaPlayer.Play(_currentMedia);
            if (!ok)
            {
                P2PDiagnostics.Log("[linux] VLC Play() returned false");
                OnEncounteredError();
                return;
            }

            _ = LoadExternalSubtitlesAsync();
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] VLC start failed", ex);
            ShowPlaybackError("Player failed to start: " + ex.Message);
        }
    }

    private void OnPlaying()
    {
        if (_disposed) return;
        _bufferingPanel.IsVisible = false;
        _bufferingPercent = 100;
        if (_playPauseButton != null) _playPauseButton.Content = "⏸";
        UpdatePlayPauseIcon();
        ResetOsdTimer();

        if (!_firstPlayingHandled)
        {
            _firstPlayingHandled = true;
            TorrentStreamingService.Instance.LogPlaybackEvent("player: VLC reported Playing");

            ApplyVlcSubtitleDelay();
            ApplyVlcAudioDelay();

            long seekTarget = Math.Max(0, _args.StartPositionMs);
            if (!_appliedInitialSeek && seekTarget > 5000)
            {
                _appliedInitialSeek = true;
                try
                {
                    if (_mediaPlayer != null && _mediaPlayer.IsSeekable)
                    {
                        _mediaPlayer.Time = seekTarget;
                        P2PDiagnostics.Log($"[linux] VLC initial resume seek {seekTarget}ms");
                    }
                }
                catch
                {
                }
            }

            _subtitleProbeAttempts = 0;
            _ = ApplyDefaultTracksAsync();
            _chapterProbeAttempts = 1;
            RefreshChapters();
            UpdateTrackBadge();
            _ = ScrobbleStartAsync();
        }
    }

    private void OnPaused()
    {
        if (_disposed) return;
        if (_playPauseButton != null) _playPauseButton.Content = "▶";
        UpdatePlayPauseIcon();
        ShowOsd(focusPlayPause: false);
        _osdHideTimer.Stop();
    }

    private void OnBuffering(float cache)
    {
        if (_disposed || _ended) return;
        int pct = (int)Math.Round(cache);
        if (pct == _bufferingPercent) return;
        _bufferingPercent = pct;
        if (pct >= 100)
        {
            _bufferingPanel.IsVisible = false;
            return;
        }
        _bufferingPanel.IsVisible = true;
        string stats = string.Empty;
        if (TorrentStreamingService.IsLocalTorrentUrl(_args.StreamUrl))
        {
            try { stats = TorrentStreamingService.Instance.GetLiveStatsSummary(); } catch { }
        }
        _bufferingText.Text = string.IsNullOrWhiteSpace(stats)
            ? $"Buffering {pct}%..."
            : $"Buffering {pct}% ({stats})...";
    }

    private void OnEncounteredError()
    {
        if (_disposed || _exiting || _ended) return;
        P2PDiagnostics.Log("[linux] VLC encountered an error");
        ShowPlaybackError("Playback failed. Trying the next source...");
        _ = ExitToStreamsAsync(fallback: true, save: false);
    }

    private void OnP2PFirstByteTimeout(object sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || _exiting || _ended || _mediaPlayer == null) return;
            if (_mediaPlayer.IsPlaying || _mediaPlayer.Time > 500) return;
            P2PDiagnostics.Log("[linux] P2P first-byte timeout -> auto-fallback");
            _ = ExitToStreamsAsync(fallback: true, save: false);
        });
    }

    private void ShowPlaybackError(string message)
    {
        _errorText.Text = message ?? "Playback failed";
        _errorPanel.IsVisible = true;
        _bufferingPanel.IsVisible = false;
        _osd.IsVisible = false;
        _skipIntroButton.IsVisible = false;
        _upNextPanel.IsVisible = false;
        try { _errorBackButton.Focus(); } catch { }
    }

    // =====================================================================
    // VLC options / language / subtitle styling
    // =====================================================================

    private List<string> BuildVlcOptions()
    {
        var s = SettingsService.Instance.Settings;
        string langArg = string.Join(",", _preferredLanguageOrdered);
        if (string.IsNullOrWhiteSpace(langArg)) langArg = "en,eng,english";
        int bufferMs = Math.Max(1000, Math.Min(30000, s.NetworkBufferSeconds * 1000));
        bool localP2P = TorrentStreamingService.IsLocalTorrentUrl(_args.StreamUrl);
        int cacheMs = localP2P ? Math.Min(bufferMs, 2500) : bufferMs;

        var options = new List<string>
        {
            "--no-video-title-show",
            "--audio-language=" + langArg,
            "--sub-language=" + langArg,
            $"--network-caching={cacheMs}",
            "--file-caching=3000",
            "--live-caching=3000",
            "--no-spdif",
            "--no-audio-time-stretch",
            "--clock-jitter=0",
            "--quiet"
        };
        AppendVlcSubtitleStyleOptions(options);
        if (s.HardwareDecoding)
        {
            options.Add("--avcodec-hw=any");
        }
        else
        {
            options.Add("--avcodec-hw=none");
            options.Add("--avcodec-fast");
            options.Add("--avcodec-skiploopfilter=1");
        }
        return options;
    }

    private static void AppendVlcSubtitleStyleOptions(List<string> options)
    {
        try
        {
            var s = SettingsService.Instance.Settings;
            string font = string.IsNullOrWhiteSpace(s.SubtitleFontFamily) ? "sans-serif" : s.SubtitleFontFamily.Trim();
            if (string.Equals(font, "Segoe UI", StringComparison.OrdinalIgnoreCase)) font = "sans-serif";
            int size = Math.Max(12, Math.Min(48, s.SubtitleFontSize));
            int thickness = Math.Max(0, Math.Min(3, s.SubtitleOutlineThickness * 2));
            int shadowOpacity = string.Equals(s.SubtitleShadowStrength, "Strong", StringComparison.OrdinalIgnoreCase) ? 220
                : (string.Equals(s.SubtitleShadowStrength, "Off", StringComparison.OrdinalIgnoreCase) ? 0 : 150);
            var text = ParseArgb(s.SubtitleTextColor, Color.FromArgb(255, 255, 255, 255));
            var bg = ParseArgb(s.SubtitleBackgroundColor, Color.FromArgb(179, 0, 0, 0));
            var outline = ParseArgb(s.SubtitleOutlineColor, Color.FromArgb(255, 0, 0, 0));

            options.Add($"--freetype-font={font}");
            options.Add("--freetype-fontsize=" + size.ToString(CultureInfo.InvariantCulture));
            options.Add("--freetype-color=" + RgbInt(text).ToString(CultureInfo.InvariantCulture));
            options.Add("--freetype-background-color=" + RgbInt(bg).ToString(CultureInfo.InvariantCulture));
            options.Add("--freetype-background-opacity=" + bg.A.ToString(CultureInfo.InvariantCulture));
            options.Add("--freetype-outline-color=" + RgbInt(outline).ToString(CultureInfo.InvariantCulture));
            options.Add("--freetype-outline-opacity=" + (thickness > 0 ? "255" : "0"));
            options.Add("--freetype-outline-thickness=" + thickness.ToString(CultureInfo.InvariantCulture));
            options.Add("--freetype-shadow-opacity=" + shadowOpacity.ToString(CultureInfo.InvariantCulture));
            options.Add("--freetype-shadow-angle=135");
            options.Add("--freetype-shadow-distance=" + (shadowOpacity > 0 ? "0.1" : "0"));
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] VLC subtitle style options failed", ex);
        }
    }

    private static Color ParseArgb(string hex, Color fallback)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            return Color.Parse(hex.Trim());
        }
        catch
        {
            return fallback;
        }
    }

    private static int RgbInt(Color c) => (c.R << 16) | (c.G << 8) | c.B;

    private void ApplyProxyHeaderOptions(Media media)
    {
        var headers = _args.Stream?.BehaviorHints?.ProxyHeaders?.Request;
        if (headers == null) return;
        foreach (var kv in headers)
        {
            string safeVal = SanitizeAsciiHeaderValue(kv.Value);
            if (string.IsNullOrWhiteSpace(safeVal)) continue;
            if (string.Equals(kv.Key, "User-Agent", StringComparison.OrdinalIgnoreCase))
                media.AddOption($":http-user-agent={safeVal}");
            else if (string.Equals(kv.Key, "Referer", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(kv.Key, "Referrer", StringComparison.OrdinalIgnoreCase))
                media.AddOption($":http-referrer={safeVal}");
        }
    }

    private static string SanitizeAsciiHeaderValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
            if (c >= 32 && c <= 126) sb.Append(c);
        return sb.ToString().Trim();
    }

    private void DetectSystemLanguagePreference()
    {
        _preferredLanguageTokens.Clear();
        _preferredLanguageOrdered.Clear();

        void AddToken(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return;
            string cleaned = val.Trim().ToLowerInvariant();
            if (_preferredLanguageTokens.Add(cleaned)) _preferredLanguageOrdered.Add(cleaned);
        }

        try
        {
            string prefLang = SettingsService.Instance.Settings.PreferredSubtitleLanguage;
            string normalized = prefLang?.Trim().ToLowerInvariant() ?? string.Empty;
            bool isExplicitCode = normalized.Length == 2 && normalized.All(ch => ch >= 'a' && ch <= 'z');
            string tag = isExplicitCode ? normalized : CultureInfo.CurrentUICulture?.Name;

            if (string.IsNullOrWhiteSpace(tag) || tag == "iv" || tag.StartsWith("iv-", StringComparison.OrdinalIgnoreCase))
                tag = Environment.GetEnvironmentVariable("LANG") ?? "en_US.UTF-8";

            if (!string.IsNullOrWhiteSpace(tag))
            {
                string cleanTag = tag.Split('.')[0].Replace('_', '-');
                CultureInfo ci = null;
                try { ci = CultureInfo.GetCultureInfo(cleanTag); } catch { }
                if (ci == null)
                {
                    string two = cleanTag.Length >= 2 ? cleanTag.Substring(0, 2).ToLowerInvariant() : "en";
                    try { ci = CultureInfo.GetCultureInfo(two); } catch { }
                }
                if (ci != null)
                {
                    AddToken(ci.TwoLetterISOLanguageName);
                    try { AddToken(ci.ThreeLetterISOLanguageName); } catch { }
                    try
                    {
                        string english = ci.EnglishName ?? string.Empty;
                        int paren = english.IndexOf('(');
                        if (paren > 0) english = english.Substring(0, paren);
                        AddToken(english);
                    }
                    catch
                    {
                    }
                    var bibAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["fr"] = "fre", ["de"] = "ger", ["nl"] = "dut", ["zh"] = "chi",
                        ["cs"] = "cze", ["el"] = "gre", ["ro"] = "rum", ["sk"] = "slo",
                        ["is"] = "ice", ["ms"] = "may", ["fa"] = "per", ["mk"] = "mac",
                        ["sq"] = "alb", ["hy"] = "arm", ["eu"] = "baq", ["ka"] = "geo",
                        ["cy"] = "wel"
                    };
                    if (bibAliases.TryGetValue(ci.TwoLetterISOLanguageName, out var bib)) AddToken(bib);
                }
            }
        }
        catch
        {
        }

        if (_preferredLanguageTokens.Count == 0)
        {
            AddToken("en");
            AddToken("eng");
            AddToken("english");
        }

        P2PDiagnostics.Log(
            $"[linux] player language pref={SettingsService.Instance.Settings.PreferredSubtitleLanguage} tokens={string.Join(",", _preferredLanguageOrdered)}");
    }

    private bool IsPreferredLanguageTrack(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var parts = Regex.Split(value.ToLowerInvariant(), @"[\s\[\]\(\)\-_:,/\.]+");
        foreach (var part in parts)
            if (!string.IsNullOrEmpty(part) && _preferredLanguageTokens.Contains(part)) return true;
        return false;
    }

    private static string NormalizeSubtitleLanguageKey(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var match = Regex.Match(raw.ToLowerInvariant(), @"[a-z]+");
        return match.Success ? match.Value : string.Empty;
    }

    // =====================================================================
    // Tracks, subtitles and audio
    // =====================================================================

    private async Task ApplyDefaultTracksAsync()
    {
        try
        {
            for (int attempt = 0; attempt < 12 && !_disposed; attempt++)
            {
                if (attempt > 0) await Task.Delay(500);
                if (_disposed || _mediaPlayer == null) return;

                bool audioDone = TryApplyPreferredAudio();
                bool subDone = TryApplyPreferredSubtitle();
                if (audioDone && subDone) break;
            }
            if (!_disposed) ApplyVlcAudioDelay();
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] apply default tracks failed", ex);
        }
    }

    private bool TryApplyPreferredAudio()
    {
        if (_audioPreferenceApplied) return true;
        var mp = _mediaPlayer;
        if (mp == null) return false;
        try
        {
            var tracks = mp.AudioTrackDescription;
            if (tracks == null || tracks.Length == 0) return false;

            if (_userAudioTrackId.HasValue)
            {
                int wanted = _userAudioTrackId.Value;
                if (tracks.Any(t => t.Id == wanted))
                {
                    if (mp.AudioTrack != wanted) mp.SetAudioTrack(wanted);
                    _audioPreferenceApplied = true;
                    return true;
                }
            }

            var pref = tracks.FirstOrDefault(t => t.Id != -1 && IsPreferredLanguageTrack(t.Name));
            if (!string.IsNullOrWhiteSpace(pref.Name))
            {
                if (mp.AudioTrack != pref.Id)
                {
                    if (!mp.SetAudioTrack(pref.Id)) return false;
                    P2PDiagnostics.Log($"[linux] VLC preferred audio id={pref.Id} name={pref.Name}");
                }
                _audioPreferenceApplied = true;
                return true;
            }

            // Track list is populated and no preferred language exists: keep
            // VLC's default choice rather than switching audio unexpectedly.
            _audioPreferenceApplied = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool TryApplyPreferredSubtitle()
    {
        if (_subtitlePreferenceApplied) return true;
        if (_userSubtitlesOff) return true;
        var mp = _mediaPlayer;
        if (mp == null || !_firstPlayingHandled) return false;
        try
        {
            var spuTracks = mp.SpuDescription;
            if (spuTracks != null && spuTracks.Length > 0)
            {
                var pref = spuTracks.FirstOrDefault(t => t.Id != -1 && IsPreferredLanguageTrack(t.Name));
                if (!string.IsNullOrWhiteSpace(pref.Name))
                {
                    if (mp.Spu != pref.Id) mp.SetSpu(pref.Id);
                    _currentSubtitleLanguageKey = NormalizeSubtitleLanguageKey(pref.Name);
                    _subDelayMs = SettingsService.Instance.Settings.SubtitleDelayMs;
                    ApplyVlcSubtitleDelay();
                    UpdateSyncLabels();
                    _subtitlePreferenceApplied = true;
                    P2PDiagnostics.Log($"[linux] VLC preferred embedded subtitle id={pref.Id} name={pref.Name}");
                    return true;
                }
            }
            else if (_subtitleProbeAttempts < 6)
            {
                // Give VLC a moment to populate embedded tracks before
                // falling back to an add-on subtitle: embedded tracks are
                // already timed to this exact release.
                _subtitleProbeAttempts++;
                return false;
            }

            if (!_externalSubtitlesLoaded) return false;

            var prefExt = _externalSubtitles.FirstOrDefault(s =>
                s != null && !string.IsNullOrWhiteSpace(s.Url) && IsPreferredLanguageTrack(s.Lang));
            if (prefExt != null)
            {
                _ = SelectExternalSubtitleAsync(prefExt, closePanel: false, automatic: true);
                _subtitlePreferenceApplied = true;
                return true;
            }

            // Nothing matched the preferred language. Keep subtitles off if
            // VLC auto-selected an unrelated track.
            _subtitlePreferenceApplied = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task LoadExternalSubtitlesAsync()
    {
        try
        {
            var subs = new List<SubtitleTrack>();
            if (_args.Stream?.InlineSubtitles != null)
            {
                foreach (var s in _args.Stream.InlineSubtitles)
                    if (s != null && !string.IsNullOrWhiteSpace(s.Url)) subs.Add(s);
            }
            if (!string.IsNullOrWhiteSpace(_args.VideoId))
            {
                try
                {
                    var addonSubs = await AddonService.Instance.GetSubtitlesAsync(_args.ContentType, _args.VideoId);
                    if (addonSubs != null) subs.AddRange(addonSubs);
                }
                catch
                {
                }
            }

            if (_disposed) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed) return;
                _externalSubtitles = dedupeSubtitles(subs);
                _externalSubtitlesLoaded = true;
                P2PDiagnostics.Log($"[linux] external subtitles loaded count={_externalSubtitles.Count}");
                if (!_subtitlePreferenceApplied) TryApplyPreferredSubtitle();
                if (_panelOpen && _panelKind == "subtitles") PopulateSubtitlesPanel(keepOpen: true);
            });
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] external subtitles load failed", ex);
            if (!_disposed)
                Dispatcher.UIThread.Post(() => { _externalSubtitlesLoaded = true; });
        }

        static List<SubtitleTrack> dedupeSubtitles(List<SubtitleTrack> list)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<SubtitleTrack>();
            foreach (var s in list)
            {
                if (s == null || string.IsNullOrWhiteSpace(s.Url)) continue;
                if (!Uri.TryCreate(s.Url, UriKind.Absolute, out var uri)) continue;
                if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) continue;
                if (seen.Add(s.Url)) result.Add(s);
            }
            return result;
        }
    }

    private static bool IsAssOrSsaUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        string clean = url.Split('?')[0];
        return clean.EndsWith(".ass", StringComparison.OrdinalIgnoreCase)
            || clean.EndsWith(".ssa", StringComparison.OrdinalIgnoreCase);
    }

    private static string SanitizeSubtitleText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string text = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        text = Regex.Replace(text, @"\\[Nn]", "\n");
        text = text.Replace(@"\h", " ");
        text = Regex.Replace(text, @"\{\\[^}]*\}", string.Empty);
        text = Regex.Replace(text, @"</?[a-zA-Z][^>]*>", string.Empty);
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

    private async Task<string> DownloadAndSanitizeExternalSubtitleAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        try
        {
            using var resp = await _subHttp.GetAsync(url);
            resp.EnsureSuccessStatusCode();
            string content = await resp.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(content)) return url;

            bool isAss = IsAssOrSsaUrl(url) ||
                         content.TrimStart().StartsWith("[Script Info]", StringComparison.OrdinalIgnoreCase) ||
                         Regex.IsMatch(content, @"(?m)^\s*Dialogue\s*:");
            string cleaned = isAss ? content : SanitizeSubtitleFileContent(content);
            string ext = isAss ? ".ass"
                : (content.TrimStart().StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase) ? ".vtt" : ".srt");
            string dir = Path.Combine(Path.GetTempPath(), "nuvio-subtitles");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"nuvio_sub_{Guid.NewGuid():N}{ext}");
            await File.WriteAllTextAsync(file, cleaned, new UTF8Encoding(false));
            _downloadedSubtitleFiles.Add(file);
            return new Uri(file).AbsoluteUri;
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] subtitle download failed, using remote URL", ex);
            return url;
        }
    }

    private async Task<bool> ApplyExternalSubtitleAsync(string url, string languageKey)
    {
        var mp = _mediaPlayer;
        if (_disposed || mp == null || string.IsNullOrWhiteSpace(url)) return false;
        string subUri = await DownloadAndSanitizeExternalSubtitleAsync(url);
        if (_disposed || _mediaPlayer == null || _mediaPlayer != mp) return false;
        try
        {
            int beforeCount = 0;
            try { beforeCount = mp.SpuDescription?.Length ?? 0; } catch { }
            bool ok = mp.AddSlave(MediaSlaveType.Subtitle, subUri, true);
            if (!ok)
            {
                P2PDiagnostics.Log($"[linux] AddSlave returned false for {url}");
                return false;
            }
            CancelAutoSync();
            _subtitleEditGeneration++;
            _activeExternalSubUrl = url;
            _activeExternalFilePath = null;
            _activeExternalCues = new List<SubtitleAutoSync.Cue>();
            try
            {
                if (Uri.TryCreate(subUri, UriKind.Absolute, out var subUriValue) && subUriValue.IsFile)
                {
                    string localPath = subUriValue.LocalPath;
                    if (File.Exists(localPath))
                    {
                        _activeExternalFilePath = localPath;
                        _activeExternalCues = SubtitleAutoSync.ParseSubtitleFile(localPath);
                    }
                }
            }
            catch
            {
            }
            _userSubtitlesOff = false;
            _subtitlePreferenceApplied = true;
            _currentSubtitleLanguageKey = NormalizeSubtitleLanguageKey(languageKey);
            _subDelayMs = SettingsService.Instance.Settings.SubtitleDelayMs;
            ApplyVlcSubtitleDelay();
            UpdateSyncLabels();
            P2PDiagnostics.Log($"[linux] external subtitle added lang={languageKey} cues={_activeExternalCues.Count}");
            await Task.Delay(400);
            if (!_disposed && _mediaPlayer == mp)
            {
                try
                {
                    var spu = mp.SpuDescription;
                    if (spu != null && spu.Length > beforeCount)
                    {
                        // Some libvlc builds require explicitly selecting the
                        // newly added slave after it has been parsed.
                        var chosen = spu[spu.Length - 1];
                        if (chosen.Id != -1 && mp.Spu != chosen.Id) mp.SetSpu(chosen.Id);
                    }
                }
                catch
                {
                }
                UpdateSyncLabels();
            }
            if (!_disposed && _activeExternalCues.Count > 0)
                StartAutoSync(automatic: true);
            return true;
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] apply external subtitle failed", ex);
            return false;
        }
    }

    private async Task SelectExternalSubtitleAsync(SubtitleTrack sub, bool closePanel, bool automatic = false)
    {
        if (sub == null || string.IsNullOrWhiteSpace(sub.Url)) return;
        bool ok = await ApplyExternalSubtitleAsync(sub.Url, sub.Lang);
        if (_disposed) return;
        if (!ok)
        {
            if (!automatic) ShowSeekToast("Subtitle download failed");
            return;
        }
        if (closePanel && _panelOpen) ClosePanel();
        if (!automatic) ShowSeekToast("Subtitles: " + sub.DisplayLabel);
    }

    private void SelectEmbeddedSubtitle(int id, string name, string language)
    {
        var mp = _mediaPlayer;
        if (mp == null) return;
        try
        {
            bool ok = mp.SetSpu(id);
            if (!ok) return;
            CancelAutoSync();
            _subtitleEditGeneration++;
            _activeExternalSubUrl = null;
            _activeExternalFilePath = null;
            _activeExternalCues = new List<SubtitleAutoSync.Cue>();
            _userSubtitlesOff = false;
            _subtitlePreferenceApplied = true;
            _currentSubtitleLanguageKey = NormalizeSubtitleLanguageKey(language ?? name);
            _subDelayMs = SettingsService.Instance.Settings.SubtitleDelayMs;
            ApplyVlcSubtitleDelay();
            UpdateSyncLabels();
            ClosePanel();
            ShowSeekToast("Subtitles: " + (string.IsNullOrWhiteSpace(name) ? id.ToString() : name));
        }
        catch
        {
        }
    }

    private void DisableSubtitles()
    {
        CancelAutoSync();
        _subtitleEditGeneration++;
        try { _mediaPlayer?.SetSpu(-1); } catch { }
        _userSubtitlesOff = true;
        _subtitlePreferenceApplied = true;
        _activeExternalSubUrl = null;
        _activeExternalFilePath = null;
        _activeExternalCues = new List<SubtitleAutoSync.Cue>();
        _currentSubtitleLanguageKey = string.Empty;
        ClosePanel();
        ShowSeekToast("Subtitles off");
    }

    private void SelectAudioTrack(int id, string name)
    {
        var mp = _mediaPlayer;
        if (mp == null) return;
        try
        {
            if (!mp.SetAudioTrack(id)) return;
            _userAudioTrackId = id;
            _audioPreferenceApplied = true;
            ApplyVlcAudioDelay();
            ClosePanel();
            ShowSeekToast("Audio: " + (string.IsNullOrWhiteSpace(name) ? id.ToString() : name));
        }
        catch
        {
        }
    }

    private void CycleSubtitleTrack()
    {
        var mp = _mediaPlayer;
        if (mp == null) return;
        try
        {
            var tracks = (mp.SpuDescription ?? Array.Empty<TrackDescription>())
                .Where(t => t.Id != -1).ToList();
            if (tracks.Count == 0)
            {
                ShowSeekToast("No embedded subtitles");
                return;
            }
            int current = mp.Spu;
            int idx = tracks.FindIndex(t => t.Id == current);
            if (current == -1) idx = 0;
            else if (idx < 0) idx = 0;
            else idx = (idx + 1) % (tracks.Count + 1);
            if (idx >= tracks.Count) DisableSubtitles();
            else SelectEmbeddedSubtitle(tracks[idx].Id, tracks[idx].Name, tracks[idx].Name);
        }
        catch
        {
        }
    }

    private void CycleAudioTrack()
    {
        var mp = _mediaPlayer;
        if (mp == null) return;
        try
        {
            var tracks = (mp.AudioTrackDescription ?? Array.Empty<TrackDescription>())
                .Where(t => t.Id != -1).ToList();
            if (tracks.Count == 0) return;
            int current = mp.AudioTrack;
            int idx = tracks.FindIndex(t => t.Id == current);
            idx = (idx + 1) % tracks.Count;
            SelectAudioTrack(tracks[idx].Id, tracks[idx].Name);
        }
        catch
        {
        }
    }

    private void AdjustSubtitleDelay(int delta, bool reset = false)
    {
        CancelAutoSync();
        _subtitleEditGeneration++;
        _subDelayMs = reset ? 0 : Math.Max(-300000, Math.Min(300000, _subDelayMs + delta));
        SettingsService.Instance.Settings.SubtitleDelayMs = _subDelayMs;
        _ = SettingsService.Instance.SaveSettingsAsync();
        ApplyVlcSubtitleDelay();
        UpdateSyncLabels();
        ShowSeekToast($"Subtitle Sync: {_subDelayMs / 1000.0:+0.0;-0.0;0.0}s");
    }

    private void AdjustAudioDelay(int delta, bool reset = false)
    {
        _audioDelayMs = reset ? 0 : Math.Max(-5000, Math.Min(5000, _audioDelayMs + delta));
        SettingsService.Instance.Settings.AudioDelayMs = _audioDelayMs;
        _ = SettingsService.Instance.SaveSettingsAsync();
        ApplyVlcAudioDelay();
        UpdateSyncLabels();
        ShowSeekToast($"Audio Delay: {_audioDelayMs / 1000.0:+0.0;-0.0;0.0}s");
    }

    private void ApplyVlcSubtitleDelay()
    {
        try { _mediaPlayer?.SetSpuDelay(_subDelayMs * 1000L); } catch { }
    }

    private void CancelAutoSync()
    {
        try { _autoSyncCts?.Cancel(); } catch { }
        _autoSyncCts = null;
    }

    private void StartAutoSync(bool automatic)
    {
        if (_disposed || _ended) return;
        if (string.IsNullOrWhiteSpace(_activeExternalSubUrl) ||
            _activeExternalCues == null || _activeExternalCues.Count == 0)
        {
            if (!automatic) ShowSeekToast("Auto Sync needs a downloaded add-on subtitle");
            return;
        }

        CancelAutoSync();
        if (TorrentStreamingService.IsLocalTorrentUrl(_args.StreamUrl))
        {
            P2PDiagnostics.Log("[sub-autosync] skipped for P2P stream");
            if (!automatic) ShowSeekToast("Auto Sync is unavailable on P2P streams; use -0.5s / +0.5s");
            return;
        }
        int generation = _subtitleEditGeneration;
        string targetUrl = _activeExternalSubUrl;
        var cues = new List<SubtitleAutoSync.Cue>(_activeExternalCues);
        var cts = new CancellationTokenSource();
        _autoSyncCts = cts;
        if (!automatic) ShowSeekToast("Auto-syncing subtitles to video...");
        P2PDiagnostics.Log($"[sub-autosync] start automatic={automatic} cues={cues.Count} url={SafeUrlForLog(targetUrl)}");

        _ = Task.Run(async () =>
        {
            try
            {
                for (int i = 0; i < 40 && !_firstPlayingHandled && !cts.IsCancellationRequested && !_disposed; i++)
                    await Task.Delay(250, cts.Token);
                if (!_firstPlayingHandled || cts.IsCancellationRequested || _disposed) return;

                long duration = _durationMs;
                var headers = _args?.Stream?.BehaviorHints?.ProxyHeaders?.Request;
                var result = await SubtitleAutoSync.TryComputeAsync(
                    _args.StreamUrl,
                    cues,
                    duration,
                    headers,
                    cts.Token);
                Dispatcher.UIThread.Post(() => _ = OnAutoSyncCompletedAsync(result, generation, targetUrl, automatic));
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
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_autoSyncCts, cts)) _autoSyncCts = null;
                });
                try { cts.Dispose(); } catch { }
            }
        }, cts.Token);
    }

    private Task RunManualAutoSyncAsync()
    {
        if (_disposed || _ended) return Task.CompletedTask;
        if (string.IsNullOrWhiteSpace(_activeExternalSubUrl) ||
            _activeExternalCues == null || _activeExternalCues.Count == 0)
        {
            ShowSeekToast("Select a downloaded add-on subtitle to auto-sync");
            return Task.CompletedTask;
        }
        StartAutoSync(automatic: false);
        return Task.CompletedTask;
    }

    private Task OnAutoSyncCompletedAsync(SubtitleAutoSync.Result result, int generation, string targetUrl, bool automatic)
    {
        if (_disposed || _ended) return Task.CompletedTask;
        if (generation != _subtitleEditGeneration ||
            !string.Equals(_activeExternalSubUrl, targetUrl, StringComparison.OrdinalIgnoreCase))
        {
            P2PDiagnostics.Log("[sub-autosync] result discarded (subtitle changed)");
            return Task.CompletedTask;
        }
        if (result == null || !result.Success)
        {
            P2PDiagnostics.Log($"[sub-autosync] no reliable match: {result?.Detail}");
            ShowSeekToast("Auto-sync couldn't match this subtitle; adjust manually");
            return Task.CompletedTask;
        }

        if (result.NeedsRetime)
        {
            if (string.IsNullOrWhiteSpace(_activeExternalFilePath) || !File.Exists(_activeExternalFilePath))
            {
                P2PDiagnostics.Log("[sub-autosync] scale sync needs local subtitle file");
                ShowSeekToast("Auto-sync couldn't rescale this subtitle");
                return Task.CompletedTask;
            }
            string retimed = SubtitleAutoSync.WriteRetimedSubtitleFile(
                _activeExternalFilePath, result.Scale, result.InterceptMs);
            if (string.IsNullOrWhiteSpace(retimed) || !File.Exists(retimed))
            {
                ShowSeekToast("Auto-sync couldn't rescale this subtitle");
                return Task.CompletedTask;
            }
            _downloadedSubtitleFiles.Add(retimed);
            _subDelayMs = 0;
            ApplyVlcSubtitleDelay();
            _ = ReloadRetimedSubtitleAsync(retimed, generation);
            _activeExternalFilePath = retimed;
            try
            {
                var cues = SubtitleAutoSync.ParseSubtitleFile(retimed);
                if (cues.Count > 0) _activeExternalCues = cues;
            }
            catch
            {
            }
            double pct = Math.Abs(result.Scale - 1.0) * 100.0;
            ShowSeekToast($"Subtitles auto-synced to video ({(result.Scale > 1 ? "+" : "-")}{pct:0.0}% stretch)");
            P2PDiagnostics.Log($"[sub-autosync] applied timeremap scale={result.Scale:F5} automatic={automatic} {result.Detail}");
            return Task.CompletedTask;
        }

        _subDelayMs = (int)Math.Max(-300000, Math.Min(300000, result.InterceptMs));
        ApplyVlcSubtitleDelay();
        UpdateSyncLabels();
        string sign = _subDelayMs >= 0 ? "+" : string.Empty;
        ShowSeekToast($"Subtitles auto-synced to video ({sign}{_subDelayMs / 1000.0:0.0}s)");
        P2PDiagnostics.Log($"[sub-autosync] applied offset={_subDelayMs}ms automatic={automatic} {result.Detail}");
        return Task.CompletedTask;
    }

    private async Task ReloadRetimedSubtitleAsync(string localPath, int generation)
    {
        var mp = _mediaPlayer;
        if (_disposed || _ended || mp == null || string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath)) return;
        try
        {
            int beforeCount = 0;
            try { beforeCount = mp.SpuDescription?.Length ?? 0; } catch { }
            if (!mp.AddSlave(MediaSlaveType.Subtitle, new Uri(localPath).AbsoluteUri, true))
            {
                P2PDiagnostics.Log("[sub-autosync] retimed AddSlave failed");
                return;
            }
            await Task.Delay(450);
            if (_disposed || _ended || _mediaPlayer != mp || generation != _subtitleEditGeneration) return;
            try
            {
                var spu = mp.SpuDescription;
                if (spu != null && spu.Length > beforeCount)
                {
                    var chosen = spu[spu.Length - 1];
                    if (chosen.Id != -1 && mp.Spu != chosen.Id) mp.SetSpu(chosen.Id);
                }
            }
            catch
            {
            }
            UpdateSyncLabels();
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[sub-autosync] reload retimed subtitle failed", ex);
        }
    }

    private static string SafeUrlForLog(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        try
        {
            var uri = new Uri(url);
            return uri.Scheme + "://" + uri.Host + uri.AbsolutePath.Split('?')[0];
        }
        catch
        {
            return "invalid-url";
        }
    }

    private void ApplyVlcAudioDelay()
    {
        try { _mediaPlayer?.SetAudioDelay(_audioDelayMs * 1000L); } catch { }
    }

    private void UpdateSyncLabels()
    {
        if (_subtitleSyncLabel != null)
            _subtitleSyncLabel.Text = $"Subtitle Sync: {_subDelayMs / 1000.0:+0.0;-0.0;0.0}s";
        if (_audioSyncLabel != null)
            _audioSyncLabel.Text = $"Audio Delay: {_audioDelayMs / 1000.0:+0.0;-0.0;0.0}s";
    }

    private void OnElementaryStreamAdded()
    {
        if (_disposed) return;
        if (!_subtitlePreferenceApplied) TryApplyPreferredSubtitle();
        UpdateTrackBadge();
    }

    private void UpdateTrackBadge()
    {
        try
        {
            var stream = _args.Stream;
            if (stream == null)
            {
                _trackBadgeText.IsVisible = false;
                return;
            }
            var tokens = new List<string>();
            if (stream.ResolutionHeight > 0) tokens.Add(stream.ResolutionHeight + "p");
            if (!string.IsNullOrWhiteSpace(stream.DynamicRangeBadge)) tokens.Add(stream.DynamicRangeBadge);
            string meta = $"{stream.Name} {stream.Title} {stream.Description} {stream.BehaviorHints?.Filename}";
            string video = DetectVideoCodecLabel(meta);
            string audio = DetectAudioCodecLabel(meta);
            if (!string.IsNullOrWhiteSpace(video)) tokens.Add(video);
            if (!string.IsNullOrWhiteSpace(audio)) tokens.Add(audio);
            var unique = tokens.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
            if (unique.Count == 0)
            {
                _trackBadgeText.IsVisible = false;
            }
            else
            {
                _trackBadgeText.Text = string.Join("  •  ", unique);
                _trackBadgeText.IsVisible = true;
            }
        }
        catch
        {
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

    // =====================================================================
    // Panels (subtitles, audio, chapters, episodes)
    // =====================================================================

    private void OpenAudioPanel()
    {
        if (_mediaPlayer == null) return;
        var choices = new List<PanelChoice>();
        try
        {
            var tracks = _mediaPlayer.AudioTrackDescription ?? Array.Empty<TrackDescription>();
            int current = _mediaPlayer.AudioTrack;
            foreach (var t in tracks.Where(x => x.Id != -1))
            {
                var captured = t;
                choices.Add(new PanelChoice
                {
                    Label = string.IsNullOrWhiteSpace(captured.Name) ? $"Audio {captured.Id}" : captured.Name,
                    LanguageKey = captured.Name,
                    Selected = captured.Id == current,
                    OnSelect = () => SelectAudioTrack(captured.Id, captured.Name)
                });
            }
        }
        catch
        {
        }
        if (choices.Count == 0)
        {
            choices.Add(new PanelChoice { Label = "No audio tracks reported yet", Disabled = true });
        }
        OpenPanel("Audio Tracks", choices, showSubtitleSync: false, showAudioSync: true, showSearch: false);
    }

    private void OpenSubtitlesPanel()
    {
        PopulateSubtitlesPanel(keepOpen: false);
    }

    private void PopulateSubtitlesPanel(bool keepOpen)
    {
        if (_mediaPlayer == null) return;
        var choices = new List<PanelChoice>
        {
            new()
            {
                Label = "Off (Disable Subtitles)",
                Selected = _mediaPlayer.Spu == -1 && string.IsNullOrWhiteSpace(_activeExternalSubUrl),
                OnSelect = DisableSubtitles
            }
        };

        try
        {
            var embedded = _mediaPlayer.SpuDescription ?? Array.Empty<TrackDescription>();
            foreach (var t in embedded.Where(x => x.Id != -1))
            {
                var captured = t;
                choices.Add(new PanelChoice
                {
                    Label = "Embedded: " + (string.IsNullOrWhiteSpace(captured.Name) ? $"Track {captured.Id}" : captured.Name),
                    LanguageKey = captured.Name ?? string.Empty,
                    Selected = captured.Id == _mediaPlayer.Spu && string.IsNullOrWhiteSpace(_activeExternalSubUrl),
                    OnSelect = () => SelectEmbeddedSubtitle(captured.Id, captured.Name, captured.Name)
                });
            }
        }
        catch
        {
        }

        foreach (var ext in _externalSubtitles)
        {
            var captured = ext;
            choices.Add(new PanelChoice
            {
                Label = "Addon: " + captured.DisplayLabel,
                LanguageKey = captured.Lang ?? string.Empty,
                Selected = !string.IsNullOrWhiteSpace(_activeExternalSubUrl) &&
                           string.Equals(_activeExternalSubUrl, captured.Url, StringComparison.OrdinalIgnoreCase),
                OnSelect = () => _ = SelectExternalSubtitleAsync(captured, closePanel: true)
            });
        }
        if (!_externalSubtitlesLoaded)
        {
            choices.Add(new PanelChoice { Label = "Loading add-on subtitles...", Disabled = true });
        }

        if (choices.Count > 1)
        {
            var tail = choices.Skip(1)
                .OrderByDescending(c => c.Disabled ? 0 : 1)
                .ThenByDescending(c => IsPreferredLanguageTrack(c.LanguageKey) || IsPreferredLanguageTrack(c.Label))
                .ThenBy(c => c.LanguageKey ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Label ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToList();
            choices = new List<PanelChoice> { choices[0] };
            choices.AddRange(tail);
        }

        if (keepOpen && _panelOpen)
        {
            _panelTitle.Text = "Subtitles";
            _subtitleSyncBar.IsVisible = true;
            _audioSyncBar.IsVisible = false;
            _episodeSearchBox.IsVisible = false;
            _panelKind = "subtitles";
            _panelChoices = choices;
            RenderPanelChoices(choices);
            return;
        }
        OpenPanel("Subtitles", choices, showSubtitleSync: true, showAudioSync: false, showSearch: false, kind: "subtitles");
    }

    private void OpenChaptersPanel()
    {
        if (_vlcChapters.Count == 0) RefreshChapters();
        if (_vlcChapters.Count == 0)
        {
            ShowSeekToast("No chapters found in this stream");
            return;
        }
        var ordered = _vlcChapters.Where(c => c.TimeOffset >= 0).OrderBy(c => c.TimeOffset).ToList();
        var choices = new List<PanelChoice>();
        for (int i = 0; i < ordered.Count; i++)
        {
            var chapter = ordered[i];
            string name = string.IsNullOrWhiteSpace(chapter.Name) ? $"Chapter {i + 1}" : chapter.Name.Trim();
            long start = Math.Max(0, chapter.TimeOffset);
            choices.Add(new PanelChoice
            {
                Label = $"{Ui.FormatTime(start)}  •  {name}",
                OnSelect = () =>
                {
                    SeekTo(start);
                    ClosePanel();
                    ShowSeekToast("Chapter: " + name);
                }
            });
        }
        OpenPanel("Chapters", choices, showSubtitleSync: false, showAudioSync: false, showSearch: false);
    }

    private void OpenEpisodesPanel()
    {
        var videos = _args?.Meta?.Videos;
        if (videos == null || videos.Count == 0) return;
        var ordered = videos
            .Where(v => v != null)
            .OrderBy(v => v.Season ?? 0)
            .ThenBy(v => v.Episode ?? 0)
            .ToList();
        _episodeChoices = new List<PanelChoice>();
        foreach (var ep in ordered)
        {
            var captured = ep;
            bool current = string.Equals(captured.Id, _args.VideoId, StringComparison.OrdinalIgnoreCase) ||
                           (captured.Season == _args.Season && captured.Episode == _args.EpisodeNumber);
            string label = $"{captured.CodeLabel}  •  {captured.Title}";
            if (!string.IsNullOrWhiteSpace(captured.AirDateCompactLabel))
                label += $"  •  {captured.AirDateCompactLabel}";
            _episodeChoices.Add(new PanelChoice
            {
                Label = label,
                Selected = current,
                OnSelect = () => _ = GoToEpisodeAsync(captured)
            });
        }
        OpenPanel("Episodes", _episodeChoices, showSubtitleSync: false, showAudioSync: false, showSearch: true, kind: "episodes");
    }

    private void OpenPanel(string title, List<PanelChoice> choices, bool showSubtitleSync, bool showAudioSync, bool showSearch, string kind = "")
    {
        _panelTitle.Text = title;
        _panelKind = kind;
        _panelChoices = choices ?? new List<PanelChoice>();
        _subtitleSyncBar.IsVisible = showSubtitleSync;
        _audioSyncBar.IsVisible = showAudioSync;
        _episodeSearchBox.IsVisible = showSearch;
        if (showSearch && !string.IsNullOrEmpty(_episodeSearchBox.Text)) _episodeSearchBox.Text = string.Empty;
        RenderPanelChoices(_panelChoices);
        _trackPanel.IsVisible = true;
        _panelOpen = true;
        _osd.IsHitTestVisible = false;
        _osdHideTimer.Stop();
        UpdateSyncLabels();
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var first = _panelList.Children.OfType<Button>().FirstOrDefault(b => b.IsEnabled);
                if (first != null) first.Focus();
                else _panelCloseButton.Focus();
            }
            catch
            {
            }
        }, DispatcherPriority.Background);
    }

    private void RenderPanelChoices(List<PanelChoice> choices)
    {
        Ui.Clear(_panelList);
        if (choices == null || choices.Count == 0)
        {
            _panelList.Children.Add(Ui.Label("No options available.", 14, false, Ui.Muted));
            return;
        }
        foreach (var choice in choices)
        {
            var captured = choice;
            var label = Ui.Label((captured.Selected ? "●  " : string.Empty) + captured.Label, 14, captured.Selected, Brushes.White);
            var btn = new Button
            {
                Content = label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Color.Parse(captured.Selected ? "#2A2A2A" : "#1E1E1E")),
                BorderBrush = captured.Selected ? Ui.Accent : Ui.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 11),
                IsEnabled = !captured.Disabled,
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            btn.Click += (_, _) => captured.OnSelect?.Invoke();
            _panelList.Children.Add(btn);
        }
    }

    private void ClosePanel()
    {
        if (!_panelOpen) return;
        _trackPanel.IsVisible = false;
        _panelOpen = false;
        _panelKind = string.Empty;
        _episodeSearchBox.IsVisible = false;
        _osd.IsHitTestVisible = true;
        if (!_osd.IsVisible) ShowOsd(focusPlayPause: false);
        ResetOsdTimer();
        Dispatcher.UIThread.Post(() =>
        {
            try { _playPauseButton.Focus(); } catch { }
        }, DispatcherPriority.Background);
    }

    // =====================================================================
    // Chapters / intro & credits skip
    // =====================================================================

    private void RefreshChapters()
    {
        var mp = _mediaPlayer;
        if (_disposed || mp == null || _ended) return;
        try
        {
            var descriptions = mp.FullChapterDescriptions(-1);
            if (descriptions == null || descriptions.Length == 0)
            {
                UpdateChaptersButton();
                return;
            }
            var ordered = descriptions.Where(c => c.TimeOffset >= 0).OrderBy(c => c.TimeOffset).ToList();
            if (ordered.Count == 0)
            {
                UpdateChaptersButton();
                return;
            }
            _vlcChapters.Clear();
            _vlcChapters.AddRange(ordered);
            long mediaLength = 0;
            try { mediaLength = Math.Max(0, mp.Length); } catch { }
            ComputeChapterMarkers(ordered, mediaLength);
            UpdateChaptersButton();
        }
        catch
        {
        }
    }

    private void UpdateChaptersButton()
    {
        try
        {
            _chaptersButton.IsVisible = _vlcChapters.Count > 0;
        }
        catch
        {
        }
    }

    private void ComputeChapterMarkers(List<ChapterDescription> ordered, long mediaLength)
    {
        _introStartMs = -1;
        _introEndMs = -1;
        _creditsStartMs = -1;
        _creditsEndMs = -1;
        _postCreditsEndMs = -1;

        int n = ordered.Count;
        var kinds = new int[n];
        var starts = new long[n];
        var ends = new long[n];
        bool hasExplicitOpening = false;

        for (int i = 0; i < n; i++)
        {
            string name = ordered[i].Name ?? string.Empty;
            long start = Math.Max(0, ordered[i].TimeOffset);
            long end = ordered[i].TimeOffset + Math.Max(0, ordered[i].Duration);
            if (end <= start && i + 1 < n) end = Math.Max(start, ordered[i + 1].TimeOffset);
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

        for (int i = 0; i < n; i++)
        {
            int kind = kinds[i];
            if (kind == 4 && !hasExplicitOpening) kind = 1;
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
                if (duration > 900000) continue;
                _creditsStartMs = start;
                _creditsEndMs = end;
            }
        }

        if (_creditsStartMs >= 0 && _introStartMs >= 0 && _creditsStartMs <= _introEndMs)
        {
            _creditsStartMs = -1;
            _creditsEndMs = -1;
        }
    }

    private void UpdateSkipIntro(long timeMs)
    {
        if (_disposed || _ended) return;
        var settings = SettingsService.Instance.Settings;

        if (settings.AutoSkipIntro && !_autoSkippedIntro && _introStartMs >= 0 && _introEndMs > _introStartMs &&
            timeMs >= _introStartMs - 500 && timeMs < _introEndMs - 1200)
        {
            _autoSkippedIntro = true;
            try { if (_mediaPlayer != null && _mediaPlayer.IsSeekable) _mediaPlayer.Time = _introEndMs; } catch { }
            _skipIntroButton.IsVisible = false;
            ShowSeekToast("Skipped intro");
            P2PDiagnostics.Log("[linux] auto-skip intro");
            return;
        }

        if (settings.AutoSkipOutro && !_autoSkippedOutro && _creditsStartMs >= 0 && timeMs >= _creditsStartMs - 500)
        {
            long target = _creditsEndMs;
            try
            {
                long len = Math.Max(0, _mediaPlayer?.Length ?? 0);
                if (len > _creditsStartMs) target = Math.Max(_creditsStartMs, len - 1500);
            }
            catch
            {
            }
            if (target > _creditsStartMs)
            {
                _autoSkippedOutro = true;
                try { if (_mediaPlayer != null && _mediaPlayer.IsSeekable) _mediaPlayer.Time = target; } catch { }
                _skipIntroButton.IsVisible = false;
                ShowSeekToast("Skipped credits");
                P2PDiagnostics.Log("[linux] auto-skip outro/credits");
                return;
            }
        }

        bool show = _introStartMs >= 0 && _introEndMs > _introStartMs &&
                    timeMs >= _introStartMs - 500 && timeMs < _introEndMs - 1200;
        _skipIntroButton.IsVisible = show && !_autoSkippedIntro;
    }

    private void SkipIntro()
    {
        var mp = _mediaPlayer;
        if (_disposed || _ended || mp == null) return;
        long now = Math.Max(0, mp.Time);
        if (_introStartMs >= 0 && _introEndMs > _introStartMs &&
            now >= _introStartMs - 500 && now < _introEndMs - 1200)
        {
            _autoSkippedIntro = true;
            try { if (mp.IsSeekable) mp.Time = _introEndMs; } catch { }
            _skipIntroButton.IsVisible = false;
            ShowSeekToast("Skipped intro");
            P2PDiagnostics.Log("[linux] skipped intro");
            return;
        }
        if (_creditsStartMs >= 0 && now >= _creditsStartMs - 500)
        {
            long len = Math.Max(0, mp.Length);
            long target = len > _creditsStartMs ? Math.Max(_creditsStartMs, len - 1500) : _creditsEndMs;
            if (target > _creditsStartMs)
            {
                _autoSkippedOutro = true;
                try { if (mp.IsSeekable) mp.Time = target; } catch { }
                _skipIntroButton.IsVisible = false;
                ShowSeekToast("Skipped credits");
                return;
            }
        }
        ShowSeekToast("No intro or credits skip available");
    }

    // =====================================================================
    // Up Next and episode navigation
    // =====================================================================

    private void UpdateNextEpisodeAndEpisodesButtons()
    {
        bool hasNext = TryGetNextEpisode(out _);
        _nextEpisodeButton.IsVisible = hasNext;
        bool hasEpisodes = _args?.Meta?.Videos != null && _args.Meta.Videos.Count > 0 &&
                           string.Equals(_args.ContentType, "series", StringComparison.OrdinalIgnoreCase);
        _episodesButton.IsVisible = hasEpisodes;
    }

    private bool TryGetNextEpisode(out VideoEpisode next)
    {
        next = null;
        var videos = _args?.Meta?.Videos;
        if (videos == null || videos.Count == 0) return false;

        var ordered = videos
            .Where(v => v != null && v.Season.HasValue && v.Episode.HasValue && v.Season.Value > 0)
            .OrderBy(v => v.Season.Value)
            .ThenBy(v => v.Episode.Value)
            .ToList();
        if (ordered.Count == 0)
        {
            ordered = videos.Where(v => v != null).OrderBy(v => v.Season ?? 0).ThenBy(v => v.Episode ?? 0).ToList();
        }
        int idx = ordered.FindIndex(v => !string.IsNullOrWhiteSpace(_args.VideoId) &&
                                        string.Equals(v.Id, _args.VideoId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 && _args.Season.HasValue && _args.EpisodeNumber.HasValue)
        {
            idx = ordered.FindIndex(v => v.Season == _args.Season && v.Episode == _args.EpisodeNumber);
        }
        if (idx < 0 || idx + 1 >= ordered.Count) return false;
        var candidate = ordered[idx + 1];
        // Never auto-play or preload an episode whose air date is still in the
        // future. It remains selectable from the Episodes panel.
        if (!candidate.HasAired) return false;
        next = candidate;
        return true;
    }

    private bool ShouldShowUpNextCard(long timeMs, long lenMs)
    {
        const long thresholdMs = 30000;
        if (lenMs < 60000) return false;
        long earliestMs = Math.Max(0, lenMs - thresholdMs);

        if (_postCreditsEndMs > 0 && _postCreditsEndMs <= lenMs)
        {
            earliestMs = Math.Max(earliestMs, _postCreditsEndMs);
        }
        else if (_creditsEndMs > 0 && _creditsEndMs < lenMs - 5000)
        {
            long tailMs = lenMs - _creditsEndMs;
            if (tailMs < thresholdMs) earliestMs = Math.Max(earliestMs, _creditsEndMs);
        }
        return timeMs >= earliestMs && (lenMs - timeMs) > 2000;
    }

    private void UpdateUpNext(long timeMs, long lenMs)
    {
        if (_disposed || _ended || _upNextDismissed) return;
        if (!SettingsService.Instance.Settings.AutoPlayNextEpisode) return;
        if (lenMs < 60000) return;

        if (!_upNextShown)
        {
            if (ShouldShowUpNextCard(timeMs, lenMs) &&
                IsCurrentlyPlaying() &&
                TryGetNextEpisode(out var nextEp))
            {
                _upNextShown = true;
                _upNextCountdownSeconds = 10;
                _upNextEpisode = nextEp;
                _upNextTitle.Text = $"S{nextEp.Season:D2}E{nextEp.Episode:D2}  •  {nextEp.Title}";
                _upNextCountdown.Text = $"UP NEXT IN {_upNextCountdownSeconds}s";
                _upNextPanel.IsVisible = true;
                if (!_osd.IsVisible && !_panelOpen)
                {
                    try { _upNextPlay.Focus(); } catch { }
                }
            }
        }
        else if (_upNextPanel.IsVisible && IsCurrentlyPlaying())
        {
            _upNextCountdownSeconds--;
            if (_upNextCountdownSeconds <= 0)
            {
                if (TryGetNextEpisode(out var next)) _ = GoToEpisodeAsync(next);
            }
            else
            {
                _upNextCountdown.Text = $"UP NEXT IN {_upNextCountdownSeconds}s";
            }
        }
    }

    private void StartNextEpisode()
    {
        if (TryGetNextEpisode(out var next)) _ = GoToEpisodeAsync(next);
        else if (_ended) _ = ExitToStreamsAsync(fallback: false, save: false);
    }

    private void DismissUpNext()
    {
        _upNextDismissed = true;
        _upNextPanel.IsVisible = false;
        _upNextEpisode = null;
        if (_ended)
        {
            _ = ExitToStreamsAsync(fallback: false, save: false);
            return;
        }
        if (!_osd.IsVisible && !_panelOpen)
        {
            try { _inputCatcher.Focus(); } catch { }
        }
    }

    private async Task GoToEpisodeAsync(VideoEpisode nextEp)
    {
        if (nextEp == null || _disposed || _exiting) return;
        _exiting = true;
        StopTimers();
        if (!_ended) await SaveAndScrobbleAsync(ended: false);
        await TeardownVlcAsync();

        var streamArgs = new StreamArgs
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
            PreferredBingeGroup = _args.Stream?.BehaviorHints?.BingeGroup,
            AutoPlayBest = true
        };
        _shell.ActivePlayer = null;
        _shell.ShowStreamsAutoPlay(streamArgs);
    }

    // =====================================================================
    // End / exit
    // =====================================================================

    private async Task HandleEndReachedAsync()
    {
        if (_disposed || _ended || _exiting) return;
        _ended = true;
        _bufferingPanel.IsVisible = false;
        _errorPanel.IsVisible = false;
        _skipIntroButton.IsVisible = false;
        _osd.IsVisible = false;
        StopTimers();

        long endedDurationMs = 0;
        try { endedDurationMs = Math.Max(0, _mediaPlayer?.Length ?? 0); } catch { }
        if (endedDurationMs <= 0) endedDurationMs = _durationMs;
        bool plausiblePlayback = endedDurationMs >= 60000;

        await SaveAndScrobbleAsync(ended: true);

        if (plausiblePlayback && TryGetNextEpisode(out var nextEp))
        {
            if (SettingsService.Instance.Settings.AutoPlayNextEpisode)
            {
                _exiting = true;
                await TeardownVlcAsync();
                var streamArgs = new StreamArgs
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
                    PreferredBingeGroup = _args.Stream?.BehaviorHints?.BingeGroup,
                    AutoPlayBest = true
                };
                _shell.ActivePlayer = null;
                _shell.ShowStreamsAutoPlay(streamArgs);
                return;
            }

            // Auto-play is disabled: let the viewer choose the next episode or
            // dismiss the finished player.
            _upNextEpisode = nextEp;
            _upNextTitle.Text = $"S{nextEp.Season:D2}E{nextEp.Episode:D2}  •  {nextEp.Title}";
            _upNextCountdown.Text = "NEXT EPISODE READY";
            _upNextPanel.IsVisible = true;
            try { _upNextPlay.Focus(); } catch { }
            return;
        }

        await ExitToStreamsAsync(fallback: false, save: false);
    }

    private async Task ExitToStreamsAsync(bool fallback, bool save = true)
    {
        if (_exiting || _disposed) return;
        _exiting = true;
        StopTimers();
        if (save && !_ended) await SaveAndScrobbleAsync(ended: false);
        await TeardownVlcAsync();
        _shell.ActivePlayer = null;
        if (fallback)
            _shell.ReturnToStreamsAndFallback(_args.Stream);
        else
            _shell.GoBack();
    }

    private async Task SaveAndScrobbleAsync(bool ended)
    {
        long pos = 0;
        long dur = 0;
        try
        {
            var mp = _mediaPlayer;
            if (mp != null)
            {
                dur = Math.Max(0, mp.Length);
                pos = ended ? dur : Math.Max(0, mp.Time);
            }
        }
        catch
        {
        }
        if (dur <= 0) dur = _durationMs;
        if (ended && dur > 0) pos = dur;

        if (dur > 0 && pos > 0)
        {
            await SaveProgressAsync(ended, explicitPosMs: pos, explicitDurMs: dur);
            try { await SettingsService.Instance.FlushPendingProgressPushAsync(); } catch { }
            double pct = Math.Min(100.0, Math.Max(0.0, (double)pos / dur * 100.0));
            int threshold = SettingsService.Instance.Settings.TraktCompletionThresholdPercent;
            if (threshold < 50 || threshold > 99) threshold = 85;
            bool completed = ended || pct >= threshold;
            if (_scrobbledStart)
            {
                try
                {
                    await TraktService.Instance.ScrobbleAsync(
                        completed ? "stop" : "pause",
                        _args.ContentType,
                        _args.Meta?.ImdbId ?? _args.Meta?.Id,
                        _args.Season,
                        _args.EpisodeNumber,
                        pct);
                }
                catch
                {
                }
            }
        }
    }

    private async Task SaveProgressAsync(bool ended, long? explicitPosMs = null, long? explicitDurMs = null)
    {
        await _saveLock.WaitAsync();
        try
        {
            long dur = explicitDurMs ?? 0;
            long pos = explicitPosMs ?? 0;
            if (explicitPosMs == null || explicitDurMs == null)
            {
                var mp = _mediaPlayer;
                if (mp != null)
                {
                    dur = Math.Max(0, mp.Length);
                    pos = ended ? dur : Math.Max(0, mp.Time);
                }
            }
            if (dur <= 0) dur = _durationMs;
            if (ended && dur > 0) pos = dur;
            if (dur <= 0 || pos <= 0) return;

            if (!ended)
            {
                string contentKey = _args.Meta?.Id ?? _args.VideoId;
                var existing = SettingsService.Instance.GetProgressForEpisode(contentKey, _args.VideoId);
                if (existing != null && existing.DurationMs > 0 &&
                    existing.PositionMs >= (long)(existing.DurationMs * 0.9) &&
                    pos < existing.DurationMs / 2)
                {
                    // Never regress a completed entry back to the start.
                    return;
                }
            }

            var item = new WatchProgressItem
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
                DurationMs = dur,
                LastWatchedUtc = DateTimeOffset.UtcNow
            };
            await SettingsService.Instance.UpsertWatchProgressAsync(item);
            P2PDiagnostics.Log($"[linux] progress saved {pos}/{dur} ended={ended}");
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] save progress failed", ex);
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private async Task ScrobbleStartAsync()
    {
        if (_scrobbledStart || _args == null) return;
        _scrobbledStart = true;
        try
        {
            await TraktService.Instance.ScrobbleAsync(
                "start",
                _args.ContentType,
                _args.Meta?.ImdbId ?? _args.Meta?.Id,
                _args.Season,
                _args.EpisodeNumber,
                0);
        }
        catch
        {
        }
    }

    private async Task TeardownVlcAsync()
    {
        if (_teardownStarted) return;
        _teardownStarted = true;
        _disposed = true;
        CancelAutoSync();
        StopTimers();
        try { TorrentStreamingService.Instance.FirstByteTimeout -= OnP2PFirstByteTimeout; } catch { }

        try { _videoView.MediaPlayer = null; } catch { }
        var mp = _mediaPlayer;
        var media = _currentMedia;
        var lib = _libVlc;
        _mediaPlayer = null;
        _currentMedia = null;
        _libVlc = null;

        await Task.Run(() =>
        {
            try { mp?.Stop(); } catch { }
            try { mp?.Dispose(); } catch { }
            try { media?.Dispose(); } catch { }
            try { lib?.Dispose(); } catch { }
        });

        if (TorrentStreamingService.IsLocalTorrentUrl(_args.StreamUrl))
        {
            try { await TorrentStreamingService.Instance.StopAsync(); } catch { }
        }
        try
        {
            foreach (var file in _downloadedSubtitleFiles)
            {
                try { if (File.Exists(file)) File.Delete(file); } catch { }
            }
            _downloadedSubtitleFiles.Clear();
        }
        catch
        {
        }
    }

    // =====================================================================
    // Progress timer / playback controls
    // =====================================================================

    private bool IsCurrentlyPlaying()
    {
        try { return _mediaPlayer != null && _mediaPlayer.IsPlaying; } catch { return false; }
    }

    private void OnProgressTick()
    {
        if (_disposed || _ended) return;
        var mp = _mediaPlayer;
        if (mp == null) return;
        try
        {
            long pos = Math.Max(0, mp.Time);
            long len = Math.Max(0, mp.Length);
            if (len > 0) _durationMs = len;

            if (len > 0)
            {
                long posSecond = pos / 1000;
                if (posSecond != _lastDisplayedSecond)
                {
                    _lastDisplayedSecond = posSecond;
                    _seekSlider.IsEnabled = true;
                    _seekSlider.Maximum = len;
                    if (!_seeking)
                    {
                        _updatingSlider = true;
                        _seekSlider.Value = Math.Min(len, pos);
                        _updatingSlider = false;
                    }
                    _positionText.Text = Ui.FormatTime(pos);
                    _durationText.Text = Ui.FormatTime(len);
                }

                UpdateUpNext(pos, len);
                UpdateSkipIntro(pos);

                long now = Environment.TickCount64;
                if (now - _lastSaveTickMs >= 30000)
                {
                    _lastSaveTickMs = now;
                    _ = SaveProgressAsync(ended: false, explicitPosMs: pos, explicitDurMs: len);
                }
            }

            if (_vlcChapters.Count == 0 && _chapterProbeAttempts > 0 && _chapterProbeAttempts < 8)
            {
                _chapterProbeAttempts++;
                RefreshChapters();
            }
        }
        catch
        {
        }
    }

    private void TogglePlayPause()
    {
        if (_disposed || _ended) return;
        var mp = _mediaPlayer;
        if (mp == null) return;
        long nowTick = Environment.TickCount64;
        if (nowTick - _lastToggleTickMs < 180) return;
        _lastToggleTickMs = nowTick;
        try
        {
            if (mp.IsPlaying)
            {
                _pausedAtMs = nowTick;
                mp.Pause();
            }
            else
            {
                long pausedMs = _pausedAtMs > 0 ? Math.Max(0, nowTick - _pausedAtMs) : 0;
                _pausedAtMs = 0;
                mp.Play();
                if (pausedMs >= 30000) _ = ResyncAfterLongPauseAsync();
            }
            UpdatePlayPauseIcon();
            ResetOsdTimer();
        }
        catch
        {
        }
    }

    private async Task ResyncAfterLongPauseAsync()
    {
        try
        {
            await Task.Delay(150);
            if (_disposed || _mediaPlayer == null) return;
            var mp = _mediaPlayer;
            if (!mp.IsPlaying) return;
            long now = Math.Max(0, mp.Time);
            long len = Math.Max(0, mp.Length);
            if (mp.IsSeekable && now > 0)
            {
                long target = now + 250;
                if (len > 0 && target >= len) target = Math.Max(0, len - 500);
                mp.Time = target;
                P2PDiagnostics.Log($"[linux] VLC long-pause resync seek {now} -> {target}");
            }
            else
            {
                int trackId = mp.AudioTrack;
                if (trackId >= 0) mp.SetAudioTrack(trackId);
            }
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] VLC long-pause resync failed", ex);
        }
    }

    private void UpdatePlayPauseIcon()
    {
        try
        {
            bool playing = IsCurrentlyPlaying();
            if (_playPauseButton != null) _playPauseButton.Content = playing ? "⏸" : "▶";
        }
        catch
        {
        }
    }

    private void SeekBy(long deltaMs)
    {
        var mp = _mediaPlayer;
        if (_disposed || _ended || mp == null) return;
        long cur = Math.Max(0, mp.Time);
        long len = Math.Max(0, mp.Length);
        long target = cur + deltaMs;
        if (target < 0) target = 0;
        if (len > 0 && target > len) target = len;
        string label = deltaMs < 0 ? $"⏪ -{Math.Abs(deltaMs) / 1000}s" : $"+{deltaMs / 1000}s ⏩";
        SeekTo(target, label);
    }

    private void SeekTo(long targetMs, string label = null)
    {
        var mp = _mediaPlayer;
        if (_disposed || _ended || mp == null) return;
        try
        {
            if (!mp.IsSeekable)
            {
                ShowSeekToast("Stream is not seekable");
                return;
            }
            long len = Math.Max(0, mp.Length);
            if (targetMs < 0) targetMs = 0;
            if (len > 0 && targetMs > len) targetMs = len;
            mp.Time = targetMs;
            if (!_updatingSlider)
            {
                _updatingSlider = true;
                _seekSlider.Value = targetMs;
                _updatingSlider = false;
            }
            _positionText.Text = Ui.FormatTime(targetMs);
            ShowSeekToast(label != null ? $"{label}  •  {Ui.FormatTime(targetMs)}" : $"Seek {Ui.FormatTime(targetMs)}");
            ResetOsdTimer();
        }
        catch
        {
        }
    }

    private void AdjustVolume(int delta)
    {
        var mp = _mediaPlayer;
        if (mp == null) return;
        try
        {
            int vol = mp.Volume;
            if (vol < 0) vol = 100;
            vol = Math.Max(0, Math.Min(100, vol + delta));
            mp.Volume = vol;
            if (vol > 0) mp.Mute = false;
            ShowSeekToast($"Volume {vol}%");
            ResetOsdTimer();
        }
        catch
        {
        }
    }

    private void ToggleMute()
    {
        var mp = _mediaPlayer;
        if (mp == null) return;
        try
        {
            mp.Mute = !mp.Mute;
            ShowSeekToast(mp.Mute ? "Muted" : "Unmuted");
            ResetOsdTimer();
        }
        catch
        {
        }
    }

    private void CycleAspectRatio()
    {
        _aspectModeIndex = (_aspectModeIndex + 1) % AspectRatios.Length;
        string ratio = AspectRatios[_aspectModeIndex];
        try { if (_mediaPlayer != null) _mediaPlayer.AspectRatio = ratio; } catch { }
        _aspectButton.Content = AspectLabels[_aspectModeIndex];
        ShowSeekToast("Aspect: " + AspectLabels[_aspectModeIndex]);
        ResetOsdTimer();
    }

    private void ToggleFullscreen()
    {
        bool full = _shell.TogglePlayerFullscreen();
        _fullscreenButton.Content = full ? "⛶" : "⛶";
        ToolTip.SetTip(_fullscreenButton, full ? "Exit fullscreen" : "Fullscreen");
        ShowSeekToast(full ? "Fullscreen" : "Windowed");
        ResetOsdTimer();
    }

    // =====================================================================
    // OSD visibility, input and focus
    // =====================================================================

    private void ShowOsd(bool focusPlayPause = true)
    {
        if (_disposed) return;
        if (!_osd.IsVisible) _osd.IsVisible = true;
        _osd.IsHitTestVisible = !_panelOpen;
        if (focusPlayPause && !_panelOpen)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || !_osd.IsVisible || _panelOpen) return;
                try { _playPauseButton.Focus(); } catch { }
            }, DispatcherPriority.Background);
        }
        ResetOsdTimer();
    }

    private void HideOsd()
    {
        if (_panelOpen) return;
        _osd.IsVisible = false;
        _skipIntroButton.IsVisible = false;
        try { _inputCatcher.Focus(); } catch { }
    }

    private void ResetOsdTimer()
    {
        try
        {
            _osdHideTimer.Stop();
            _osdHideTimer.Start();
        }
        catch
        {
        }
    }

    private void OnOsdHideTimerTick()
    {
        _osdHideTimer.Stop();
        if (_disposed || _panelOpen) return;
        if (IsCurrentlyPlaying() && !_ended)
        {
            HideOsd();
        }
        else if (!_firstPlayingHandled || _bufferingPanel.IsVisible)
        {
            _osdHideTimer.Start();
        }
    }

    private void OnOverlayPointerMoved(object sender, PointerEventArgs e)
    {
        if (_disposed || _panelOpen) return;
        if (!_osd.IsVisible)
        {
            ShowOsd(focusPlayPause: false);
        }
        ResetOsdTimer();
    }

    private void OnInputCatcherPressed(object sender, PointerPressedEventArgs e)
    {
        if (_disposed) return;
        var point = e.GetCurrentPoint(_inputCatcher);
        if (!point.Properties.IsLeftButtonPressed) return;
        if (e.ClickCount >= 2)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }
        if (_panelOpen) return;
        if (_osd.IsVisible) HideOsd();
        else ShowOsd(focusPlayPause: false);
        e.Handled = true;
    }

    private void OnOverlayKeyDown(object sender, KeyEventArgs e)
    {
        if (_disposed) return;
        var top = TopLevel.GetTopLevel(_overlayRoot);
        var focused = top?.FocusManager?.GetFocusedElement();
        if (focused is TextBox && e.Key != Key.Escape) return;
        if (HandleKey(e)) e.Handled = true;
    }

    public bool HandleKey(KeyEventArgs e)
    {
        if (_disposed || e == null) return false;

        if (e.Key == Key.Escape)
        {
            // Esc always leaves playback and returns to the stream list.
            _ = ExitToStreamsAsync(fallback: false);
            return true;
        }
        if (e.Key == Key.F11 || e.Key == Key.F)
        {
            ToggleFullscreen();
            return true;
        }
        if (_panelOpen) return false;

        if (e.Key == Key.Space)
        {
            TogglePlayPause();
            return true;
        }
        if (e.Key == Key.Left || e.Key == Key.Right)
        {
            int stepMs = Math.Max(5, SettingsService.Instance.Settings.SeekStepSeconds) * 1000;
            if ((e.KeyModifiers & KeyModifiers.Shift) != 0) stepMs = 30000;
            SeekBy(e.Key == Key.Left ? -stepMs : stepMs);
            return true;
        }
        if (e.Key == Key.Up || e.Key == Key.Down)
        {
            AdjustVolume(e.Key == Key.Up ? 5 : -5);
            return true;
        }
        if (e.Key == Key.M)
        {
            ToggleMute();
            return true;
        }
        if (e.Key == Key.S)
        {
            CycleSubtitleTrack();
            return true;
        }
        if (e.Key == Key.A)
        {
            CycleAudioTrack();
            return true;
        }
        if (e.Key == Key.C)
        {
            OpenChaptersPanel();
            return true;
        }
        if (e.Key == Key.N)
        {
            if (TryGetNextEpisode(out var next)) _ = GoToEpisodeAsync(next);
            return true;
        }
        if (e.Key == Key.Tab && !_osd.IsVisible)
        {
            ShowOsd();
            return true;
        }

        if (!_osd.IsVisible && e.Key != Key.LeftShift && e.Key != Key.RightShift &&
            e.Key != Key.LeftCtrl && e.Key != Key.RightCtrl && e.Key != Key.LeftAlt && e.Key != Key.RightAlt)
        {
            ShowOsd(focusPlayPause: false);
        }
        ResetOsdTimer();
        return false;
    }

    public bool HandleGamepad(GamepadAction action)
    {
        if (_disposed) return true;

        if (_panelOpen)
        {
            switch (action)
            {
                case GamepadAction.Back:
                    ClosePanel();
                    return true;
                case GamepadAction.Up:
                case GamepadAction.Down:
                case GamepadAction.Left:
                case GamepadAction.Right:
                    MovePanelFocus(action);
                    return true;
                case GamepadAction.Accept:
                    ActivatePanelFocus();
                    return true;
                case GamepadAction.LeftShoulder:
                    SeekBy(-30000);
                    return true;
                case GamepadAction.RightShoulder:
                    SeekBy(30000);
                    return true;
                case GamepadAction.Menu:
                    ClosePanel();
                    return true;
                default:
                    return true;
            }
        }

        if (action == GamepadAction.Menu)
        {
            if (_osd.IsVisible) HideOsd();
            else ShowOsd();
            return true;
        }
        if (action == GamepadAction.Back)
        {
            HandleBack();
            return true;
        }

        if (_osd.IsVisible)
        {
            switch (action)
            {
                case GamepadAction.Accept:
                    ActivatePanelFocus();
                    ResetOsdTimer();
                    return true;
                case GamepadAction.Up:
                case GamepadAction.Down:
                case GamepadAction.Left:
                case GamepadAction.Right:
                    MovePanelFocus(action);
                    ResetOsdTimer();
                    return true;
                case GamepadAction.LeftShoulder:
                    SeekBy(-30000);
                    return true;
                case GamepadAction.RightShoulder:
                    SeekBy(30000);
                    return true;
                case GamepadAction.Context:
                    TogglePlayPause();
                    return true;
                default:
                    return true;
            }
        }

        switch (action)
        {
            case GamepadAction.Accept:
                ShowOsd();
                return true;
            case GamepadAction.Left:
            case GamepadAction.Right:
            {
                int stepMs = Math.Max(5, SettingsService.Instance.Settings.SeekStepSeconds) * 1000;
                SeekBy(action == GamepadAction.Left ? -stepMs : stepMs);
                return true;
            }
            case GamepadAction.Up:
                AdjustVolume(5);
                return true;
            case GamepadAction.Down:
                AdjustVolume(-5);
                return true;
            case GamepadAction.LeftShoulder:
                SeekBy(-30000);
                return true;
            case GamepadAction.RightShoulder:
                SeekBy(30000);
                return true;
            case GamepadAction.Context:
                if (_skipIntroButton.IsVisible) SkipIntro();
                else TogglePlayPause();
                return true;
        }
        return true;
    }

    private void HandleBack()
    {
        if (_disposed) return;
        if (_panelOpen)
        {
            ClosePanel();
            return;
        }
        if (_upNextPanel.IsVisible && !_ended)
        {
            DismissUpNext();
            return;
        }
        if (_upNextPanel.IsVisible && _ended)
        {
            DismissUpNext();
            return;
        }
        if (_osd.IsVisible && !_ended)
        {
            HideOsd();
            return;
        }
        if (_ended)
        {
            _ = ExitToStreamsAsync(fallback: false, save: false);
            return;
        }
        _ = ExitToStreamsAsync(fallback: false);
    }

    private Window OverlayWindow() => TopLevel.GetTopLevel(_overlayRoot) as Window;

    private void MovePanelFocus(GamepadAction action)
    {
        var win = OverlayWindow();
        if (win != null) FocusNavigator.MoveFocus(win, action);
    }

    private void ActivatePanelFocus()
    {
        var win = OverlayWindow();
        if (win != null && FocusNavigator.ActivateFocused(win)) return;
        if (_panelOpen)
        {
            var first = _panelList.Children.OfType<Button>().FirstOrDefault(b => b.IsEnabled);
            if (first != null) first.Focus();
        }
        else if (_osd.IsVisible)
        {
            try { _playPauseButton.Focus(); } catch { }
        }
    }

    private void ShowSeekToast(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        _seekToastText.Text = message;
        _seekToast.IsVisible = true;
        try
        {
            _seekToastTimer.Stop();
            _seekToastTimer.Start();
        }
        catch
        {
        }
    }

    private void StopTimers()
    {
        try { _progressTimer?.Stop(); } catch { }
        try { _osdHideTimer?.Stop(); } catch { }
        try { _seekToastTimer?.Stop(); } catch { }
        _osdHideTimer?.Stop();
    }
}
