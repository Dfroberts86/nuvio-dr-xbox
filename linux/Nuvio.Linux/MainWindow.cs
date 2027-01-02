using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class MainWindow : Window
{
    public static MainWindow Instance { get; private set; }

    private readonly ContentControl _content = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private readonly List<Control> _backStack = new();
    private Control _current;
    private bool _initialized;

    private readonly Border _railBorder;
    private readonly List<TextBlock> _railLabels = new();
    private readonly Dictionary<string, Button> _navButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly AvatarBadge _profileAvatar;
    private TextBlock _profileLabel;
    private Image _brandImage;
    private readonly TextBlock _hintText;
    private readonly Border _hintBorder;
    private readonly Border _toastBorder;
    private readonly TextBlock _toastText;
    private int _toastGeneration;
    private bool _sidebarExpanded;
    private bool _minimizedForPlayer;
    private WindowState _stateBeforePlayer = WindowState.Maximized;
    private bool _playerMode;
    private WindowState _prePlayerWindowState = WindowState.Maximized;
    private bool _fullscreen;
    private bool _initializedChrome;
    private string _activeSection = "Home";
    private bool _updatePromptShown;
    private bool _updateCheckInFlight;
    private bool _updateDialogOpen;
    private Grid _rootGrid;
    private Border _updateDialogOverlay;
    private TaskCompletionSource<bool> _updateDialogTcs;

    public PlayerView ActivePlayer { get; set; }

    public MainWindow()
    {
        Instance = this;
        Title = "Nuvio";
        Width = 1366;
        Height = 820;
        MinWidth = 960;
        MinHeight = 600;
        Background = Ui.Bg;
        WindowState = WindowState.Maximized;
        Icon = AppAssets.LoadWindowIcon();

        _railBorder = BuildRail(out _profileAvatar);
        Grid.SetColumn(_railBorder, 0);
        _railBorder.HorizontalAlignment = HorizontalAlignment.Left;
        _railBorder.VerticalAlignment = VerticalAlignment.Center;
        _railBorder.Margin = new Thickness(16, 0, 0, 0);

        _hintText = Ui.Label("", 12, false, Ui.Subtle, wrap: false);
        _hintBorder = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#101010")),
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(24, 7, 24, 7),
            Child = _hintText
        };

        _toastText = Ui.Label("", 13, true, Brushes.White);
        _toastBorder = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#F0222222")),
            BorderBrush = Ui.Accent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(18, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 20),
            IsVisible = false,
            ZIndex = 50,
            Child = _toastText
        };

        var mainGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Background = Ui.Bg
        };
        var contentLayer = new Grid();
        contentLayer.Children.Add(_content);
        contentLayer.Children.Add(_toastBorder);
        Grid.SetRow(_hintBorder, 1);
        mainGrid.Children.Add(contentLayer);
        mainGrid.Children.Add(_hintBorder);
        Grid.SetColumn(mainGrid, 1);

        var root = new Grid { Background = Ui.Bg };
        // Overlay layout: content spans the full window width (so the Home
        // hero art bleeds under the sidebar rail), and the floating rail is
        // drawn on top. SidebarColumn reserves the rail's width so views can
        // inset top/hero content past it when needed.
        root.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        root.Children.Add(mainGrid);
        _railBorder.ZIndex = 40;
        root.Children.Add(_railBorder);
        _rootGrid = root;
        Content = root;

        _content.Content = new Border
        {
            Child = Ui.Label("Starting Nuvio...", 22, true, Ui.Muted),
            Padding = new Thickness(48)
        };
        UpdateHintBar();

        KeyDown += OnKeyDown;
        GamepadService.Action += OnGamepadAction;
        GamepadService.Initialize();
        NuvioAccountService.Instance.AccountChanged += (_, _) =>
            Dispatcher.UIThread.Post(UpdateProfileChrome);
        Closing += (_, _) => SaveWindowState();

        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            try
            {
                DiagFlags.Load();
                await SettingsService.Instance.InitializeAsync();
                NuvioAccountService.Instance.Initialize();
                var s = SettingsService.Instance.Settings;
                Ui.ApplyTheme(s.Theme, s.AmoledMode);
                ApplySavedWindowState(s);
                UpdateProfileChrome();
                ApplyFullscreenChrome();
                _initializedChrome = true;
            }
            catch (Exception ex)
            {
                P2PDiagnostics.LogException("[linux] startup init failed", ex);
            }
            var account = NuvioAccountService.Instance;
            bool showPicker = account.IsSignedIn
                && account.Profiles.Count > 1
                && !account.ProfilePickedThisRun
                && SettingsService.Instance.Settings.AskProfileAtLaunch;
            if (showPicker)
            {
                ShowProfilePicker();
            }
            else
            {
                ShowHome();
                if (account.IsSignedIn)
                    _ = SyncAccountAtStartupAsync();
            }
        };
    }

    private async Task SyncAccountAtStartupAsync()
    {
        try
        {
            var account = NuvioAccountService.Instance;
            await account.PullProfilesAsync();
            try { await account.PullProfileAddonsAsync(); } catch { }
            try { await account.PullAndMergeWatchProgressAsync(); } catch { }
            try { await CollectionService.Instance.ReloadForActiveProfileAsync(); } catch { }
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] startup account sync failed", ex);
        }
    }

    private Border BuildRail(out AvatarBadge profileAvatar)
    {
        var avatar = new AvatarBadge(24, 12, Ui.Accent);
        profileAvatar = avatar;

        var stack = new StackPanel { Spacing = 3 };
        _brandImage = new Image
        {
            Height = 24,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            Source = AppAssets.Mark
        };
        stack.Children.Add(_brandImage);
        stack.Children.Add(RailButton("👤", "Profile", () => _ = OnProfileButtonAsync(), avatar, out _profileLabel));
        stack.Children.Add(new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(6, 4, 6, 4) });
        stack.Children.Add(RegisterNav("Home", "⌂", ShowHome));
        stack.Children.Add(RegisterNav("Search", "⌕", () => ShowSearch()));
        stack.Children.Add(RegisterNav("Discover", "◎", () => ShowDiscover()));
        stack.Children.Add(RegisterNav("Library", "▤", () => ShowLibrary()));
        stack.Children.Add(RegisterNav("Addons", "＋", () => ShowAddons()));
        stack.Children.Add(RegisterNav("Settings", "⚙", () => ShowSettings()));

        var border = new Border
        {
            Width = 58,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(16, 0, 0, 0),
            CornerRadius = new CornerRadius(14),
            Background = Ui.Elevated,
            BorderBrush = new SolidColorBrush(Color.Parse("#22FFFFFF")),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 10),
            Child = stack
        };
        border.PointerEntered += (_, _) => SetSidebarExpanded(true);
        border.PointerExited += (_, _) => ScheduleSidebarCollapse();
        border.GotFocus += (_, _) => SetSidebarExpanded(true);
        border.LostFocus += (_, _) => ScheduleSidebarCollapse();
        return border;
    }

    private Button RegisterNav(string section, string icon, Action onClick)
    {
        var btn = RailButton(icon, section, onClick, null, out _);
        _navButtons[section] = btn;
        return btn;
    }

    private Button RailButton(string icon, string label, Action onClick, Control customIcon, out TextBlock labelBlock)
    {
        var iconBlock = Ui.Label(icon, 15, true, Brushes.White, wrap: false);
        iconBlock.Width = 24;
        iconBlock.TextAlignment = TextAlignment.Center;
        iconBlock.HorizontalAlignment = HorizontalAlignment.Center;
        var iconControl = customIcon ?? (Control)iconBlock;
        var text = Ui.Label(label, 13, true, Ui.Muted, wrap: false, maxLines: 1, trim: true);
        text.IsVisible = _sidebarExpanded;
        _railLabels.Add(text);
        labelBlock = text;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(iconControl);
        row.Children.Add(text);
        var btn = new Button
        {
            Content = row,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 7),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            MinWidth = 0,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        btn.Click += (_, _) =>
        {
            SetSidebarExpanded(false);
            onClick?.Invoke();
        };
        btn.GotFocus += (_, _) => SetSidebarExpanded(true);
        return btn;
    }

    private void ScheduleSidebarCollapse()
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var focused = FocusManager?.GetFocusedElement();
                if (focused is Visual v && IsDescendant(v, _railBorder)) return;
                if (_railBorder.IsPointerOver) return;
                SetSidebarExpanded(false);
            }
            catch { }
        }, DispatcherPriority.Background);
    }

    private static bool IsDescendant(Visual child, Visual ancestor)
    {
        try { return ancestor.IsVisualAncestorOf(child); } catch { return false; }
    }

    private void SetSidebarExpanded(bool expanded)
    {
        if (_fullscreen || _playerMode) return;
        if (_sidebarExpanded == expanded)
        {
            ApplySidebarMetrics();
            return;
        }
        _sidebarExpanded = expanded;
        foreach (var label in _railLabels) label.IsVisible = expanded;
        ApplySidebarMetrics();
    }

    private void ApplySidebarMetrics()
    {
        if (_fullscreen || _playerMode)
        {
            _railBorder.IsVisible = false;
            return;
        }
        _railBorder.IsVisible = true;
        _railBorder.Width = _sidebarExpanded ? 196 : 58;
        if (_brandImage != null)
        {
            _brandImage.Source = _sidebarExpanded ? AppAssets.Wordmark : AppAssets.Mark;
            _brandImage.Height = _sidebarExpanded ? 26 : 24;
            _brandImage.HorizontalAlignment = _sidebarExpanded ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            _brandImage.Margin = _sidebarExpanded ? new Thickness(8, 2, 0, 2) : new Thickness(0, 2, 0, 2);
        }
    }

    private Task OnProfileButtonAsync()
    {
        var account = NuvioAccountService.Instance;
        if (account.IsSignedIn && account.Profiles.Count > 1)
        {
            ShowProfilePicker();
            return Task.CompletedTask;
        }
        ShowSettings("Account");
        return Task.CompletedTask;
    }

    private void UpdateProfileChrome()
    {
        try
        {
            var account = NuvioAccountService.Instance;
            var profile = account.ActiveProfile;
            string initial = profile != null && !string.IsNullOrWhiteSpace(profile.Initial)
                ? profile.Initial
                : (account.IsSignedIn ? "U" : "?");
            _profileAvatar.Set(initial, profile?.AvatarColorHex, profile?.AvatarUrl, Ui.Accent);
            if (_profileLabel != null)
            {
                _profileLabel.Text = profile != null && !string.IsNullOrWhiteSpace(profile.DisplayName)
                    ? profile.DisplayName
                    : "Profile";
            }
        }
        catch { }
    }

    private void ApplySavedWindowState(AppSettings s)
    {
        double w = Math.Max(MinWidth, s.LinuxWindowWidth > 0 ? s.LinuxWindowWidth : 1366);
        double h = Math.Max(MinHeight, s.LinuxWindowHeight > 0 ? s.LinuxWindowHeight : 820);
        Width = w;
        Height = h;
        WindowState state = WindowState.Maximized;
        if (Enum.TryParse<WindowState>(s.LinuxWindowState ?? "", true, out var parsed))
            state = parsed == WindowState.Minimized ? WindowState.Maximized : parsed;
        WindowState = state;
    }

    private void SaveWindowState()
    {
        try
        {
            var s = SettingsService.Instance.Settings;
            if (Width >= MinWidth) s.LinuxWindowWidth = Width;
            if (Height >= MinHeight) s.LinuxWindowHeight = Height;
            var state = _playerMode
                ? _prePlayerWindowState
                : (_minimizedForPlayer ? _stateBeforePlayer : WindowState);
            if (state == WindowState.Minimized) state = _stateBeforePlayer == WindowState.Minimized ? WindowState.Maximized : _stateBeforePlayer;
            s.LinuxWindowState = state.ToString();
            _ = SettingsService.Instance.SaveSettingsAsync();
        }
        catch { }
    }

    private void ApplyFullscreenChrome()
    {
        if (_playerMode)
        {
            _fullscreen = false;
            _railBorder.IsVisible = false;
            if (_hintBorder != null) _hintBorder.IsVisible = false;
            return;
        }
        if (_hintBorder != null) _hintBorder.IsVisible = true;
        if (WindowState == WindowState.FullScreen)
        {
            _fullscreen = true;
            _railBorder.IsVisible = false;
        }
        else
        {
            _fullscreen = false;
            ApplySidebarMetrics();
        }
    }

    /// <summary>Hide desktop chrome and enter an immersive fullscreen player window.</summary>
    public void EnterPlayerMode()
    {
        try
        {
            if (_playerMode) return;
            _playerMode = true;
            _prePlayerWindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            SetSidebarExpanded(false);
            _railBorder.IsVisible = false;
            if (_hintBorder != null) _hintBorder.IsVisible = false;
            WindowState = WindowState.FullScreen;
            ApplyFullscreenChrome();
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] enter player mode failed", ex);
        }
    }

    /// <summary>Restore the desktop sidebar/hint bar and the pre-playback window state.</summary>
    public void ExitPlayerMode()
    {
        try
        {
            if (!_playerMode) return;
            _playerMode = false;
            _fullscreen = false;
            var restore = _prePlayerWindowState == WindowState.Minimized
                ? WindowState.Normal
                : _prePlayerWindowState;
            WindowState = restore;
            if (_hintBorder != null) _hintBorder.IsVisible = true;
            ApplyFullscreenChrome();
            ApplySidebarMetrics();
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] exit player mode failed", ex);
        }
    }

    /// <summary>Toggle fullscreen for the embedded player while keeping chrome hidden.</summary>
    public bool TogglePlayerFullscreen()
    {
        try
        {
            if (!_playerMode) return WindowState == WindowState.FullScreen;
            if (WindowState == WindowState.FullScreen)
                WindowState = _prePlayerWindowState == WindowState.Normal ? WindowState.Normal : WindowState.Maximized;
            else
                WindowState = WindowState.FullScreen;
            ApplyFullscreenChrome();
            return WindowState == WindowState.FullScreen;
        }
        catch
        {
            return false;
        }
    }

    public void MinimizeForPlayer()
    {
        try
        {
            if (_minimizedForPlayer) return;
            _stateBeforePlayer = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            _minimizedForPlayer = true;
            WindowState = WindowState.Minimized;
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] minimize for mpv failed", ex);
        }
    }

    public void RestoreAfterPlayer()
    {
        try
        {
            if (!_minimizedForPlayer) return;
            _minimizedForPlayer = false;
            if (WindowState == WindowState.Minimized)
            {
                WindowState = _stateBeforePlayer == WindowState.Minimized
                    ? WindowState.Normal
                    : _stateBeforePlayer;
            }
            Activate();
            ApplyFullscreenChrome();
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] restore after mpv failed", ex);
        }
    }

    public async void ShowToast(string message)
    {
        try
        {
            int gen = ++_toastGeneration;
            _toastText.Text = message ?? string.Empty;
            _toastBorder.IsVisible = true;
            await Task.Delay(2200);
            if (gen == _toastGeneration)
                _toastBorder.IsVisible = false;
        }
        catch { }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (!_updateDialogOpen && ActivePlayer != null && ActivePlayer.HandleKey(e))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F11)
        {
            WindowState = WindowState == WindowState.FullScreen ? WindowState.Maximized : WindowState.FullScreen;
            ApplyFullscreenChrome();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (_updateDialogOpen)
            {
                DismissUpdateDialog();
                e.Handled = true;
                return;
            }
            if (ActivePlayer != null)
            {
                ActivePlayer.HandleGamepad(GamepadAction.Back);
                e.Handled = true;
            }
            else if (_current != null && _current is not HomeView)
            {
                GoBack();
                e.Handled = true;
            }
        }
    }

    private void OnGamepadAction(GamepadAction action)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (_updateDialogOpen)
                {
                    if (action == GamepadAction.Back) DismissUpdateDialog();
                    return;
                }
                if (ActivePlayer != null && ActivePlayer.HandleGamepad(action)) return;
                if (TitleContextMenus.HandleGamepad(action)) return;
                switch (action)
                {
                    case GamepadAction.Back:
                        GoBack();
                        break;
                    case GamepadAction.Accept:
                        FocusNavigator.ActivateFocused(this);
                        break;
                    case GamepadAction.Up:
                    case GamepadAction.Down:
                    case GamepadAction.Left:
                    case GamepadAction.Right:
                        FocusNavigator.MoveFocus(this, action);
                        break;
                    case GamepadAction.Menu:
                        if (TitleContextMenus.TryOpenForFocused(FocusManager?.GetFocusedElement() as Control))
                            break;
                        WindowState = WindowState == WindowState.FullScreen ? WindowState.Maximized : WindowState.FullScreen;
                        ApplyFullscreenChrome();
                        break;
                    case GamepadAction.Search:
                        if (_current is not PlayerView) ShowSearch();
                        break;
                }
            }
            catch (Exception ex)
            {
                P2PDiagnostics.LogException("[linux] gamepad action failed", ex);
            }
        });
    }

    private void UpdateHintBar()
    {
        string hints;
        if (_current is PlayerView)
            hints = "Immersive player  ·  Space / X Pause  ·  ←/→ Seek  ·  ↑/↓ Volume  ·  F11 Fullscreen  ·  Esc Back";
        else if (_current is SearchView)
            hints = "Type to search  ·  Enter Search  ·  B Back  ·  F11 Fullscreen";
        else if (_current is AddonsView)
            hints = "A Select  ·  B Back  ·  Refresh reloads manifests  ·  F11 Fullscreen";
        else
            hints = "A Select  ·  B Back  ·  Y Search  ·  X/Start Context Menu  ·  F11 Desktop fullscreen";
        _hintText.Text = hints;
    }

    public void ShowHome()
    {
        NavigateRoot(new HomeView(this));
        _ = MaybePromptForUpdateAsync();
    }

    public void ShowProfilePicker() => NavigateRoot(new ProfilePickerView(this));
    public void ShowStreamsAutoPlay(StreamArgs args) => NavigateRoot(new StreamSelectionView(this, args));
    public void ShowSearch() => NavigateRoot(new SearchView(this));
    public void ShowDiscover() => NavigateRoot(new DiscoverView(this));
    public void ShowLibrary() => NavigateRoot(new LibraryView(this));
    public void ShowAddons() => NavigateRoot(new AddonsView(this));
    public void ShowSettings(string category = "Account") => NavigateRoot(new SettingsView(this, category));
    public void ShowDiscoverFor(string addonBaseUrl, string catalogId) =>
        NavigateRoot(new DiscoverView(this, addonBaseUrl, catalogId));

    public void NavigateRoot(Control view)
    {
        _backStack.Clear();
        SetContent(view);
    }

    public void Navigate(Control view)
    {
        if (_current != null) _backStack.Add(_current);
        SetContent(view);
    }

    public void GoBack()
    {
        if (_backStack.Count > 0)
        {
            var prev = _backStack[^1];
            _backStack.RemoveAt(_backStack.Count - 1);
            SetContent(prev);
        }
        else if (_current is not HomeView)
        {
            ShowHome();
        }
    }

    private void SetContent(Control view)
    {
        _current = view;
        _activeSection = view switch
        {
            HomeView => "Home",
            SearchView => "Search",
            DiscoverView => "Discover",
            LibraryView => "Library",
            AddonsView => "Addons",
            SettingsView => "Settings",
            _ => _activeSection
        };
        if (_initializedChrome)
        {
            foreach (var pair in _navButtons)
            {
                bool active = string.Equals(pair.Key, _activeSection, StringComparison.OrdinalIgnoreCase);
                var row = pair.Value.Content as StackPanel;
                if (row != null && row.Children.Count > 1 && row.Children[1] is TextBlock label)
                {
                    label.Foreground = active ? Brushes.White : Ui.Muted;
                }
                pair.Value.Background = active ? new SolidColorBrush(Color.Parse("#33E53935")) : Brushes.Transparent;
            }
        }
        _content.Content = view;
        UpdateHintBar();
        Dispatcher.UIThread.Post(() => FocusNavigator.FocusFirst(view), DispatcherPriority.Background);
    }

    public void ShowDetail(DetailArgs args) => Navigate(new DetailView(this, args));
    public void ShowCollections() => Navigate(new CollectionsView(this));
    public void ShowFolder(string collectionId, string folderId, string folderTitle = null) =>
        Navigate(new FolderDetailView(this, collectionId, folderId, folderTitle));
    public void ShowStreams(StreamArgs args) => Navigate(new StreamSelectionView(this, args));

    public void ShowPlayer(PlayerArgs args)
    {
        var player = new PlayerView(this, args);
        ActivePlayer = player;
        Navigate(player);
    }

    private async Task MaybePromptForUpdateAsync()
    {
        if (_updatePromptShown || _updateCheckInFlight) return;
        var settings = SettingsService.Instance.Settings;
        if (settings.LastUpdateCheckUtc != DateTimeOffset.MinValue &&
            DateTimeOffset.UtcNow - settings.LastUpdateCheckUtc < TimeSpan.FromHours(24))
            return;

        _updateCheckInFlight = true;
        P2PDiagnostics.Log("[update] check start");
        try
        {
            var info = await UpdateService.CheckAsync();
            P2PDiagnostics.Log(
                $"[update] check done available={info?.IsUpdateAvailable} latest={info?.LatestVersionText} current={UpdateService.CurrentVersionText}");

            settings.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
            await SettingsService.Instance.SaveSettingsAsync();

            if (info == null || !info.IsUpdateAvailable) return;
            if (string.Equals(settings.DismissedUpdateVersion, info.LatestVersionText, StringComparison.OrdinalIgnoreCase))
            {
                P2PDiagnostics.Log("[update] prompt skipped (dismissed version)");
                return;
            }
            if (!(_current is HomeView) || ActivePlayer != null || _updateDialogOpen)
            {
                P2PDiagnostics.Log("[update] prompt skipped (not on Home or dialog open)");
                return;
            }

            _updatePromptShown = true;
            P2PDiagnostics.Log("[update] showing prompt");
            bool opened = await ShowUpdateDialogAsync(info);
            P2PDiagnostics.Log($"[update] prompt closed opened={opened}");
            if (!opened)
            {
                settings.DismissedUpdateVersion = info.LatestVersionText;
                await SettingsService.Instance.SaveSettingsAsync();
            }
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[update] check/prompt failed", ex);
        }
        finally
        {
            _updateCheckInFlight = false;
        }
    }

    public async Task<bool> ShowUpdateDialogAsync(UpdateInfo info)
    {
        if (info == null || _updateDialogOpen || _rootGrid == null) return false;
        _updateDialogOpen = true;
        var tcs = new TaskCompletionSource<bool>();
        _updateDialogTcs = tcs;

        string notes = UpdateService.SanitizeReleaseNotes(info.ReleaseBody);
        string releaseName = string.IsNullOrWhiteSpace(info.ReleaseName) ? "Nuvio DR" : info.ReleaseName;
        bool canOpen = !string.IsNullOrWhiteSpace(info.ReleaseUrl);

        var card = new StackPanel { Spacing = 14 };
        card.Children.Add(Ui.Label("Update available", 26, true));
        card.Children.Add(Ui.Label($"{releaseName} ({info.LatestVersionText}) is available.\nYou have {UpdateService.CurrentVersionText}.",
            15, false, Ui.TextBrush));
        if (!string.IsNullOrWhiteSpace(notes))
        {
            card.Children.Add(Ui.Label("What's new", 17, true, Ui.Accent));
            var notesView = new ScrollViewer
            {
                Content = Ui.Label(notes, 13, false, Ui.Muted),
                MaxHeight = 320,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            };
            card.Children.Add(notesView);
        }
        card.Children.Add(Ui.Label(canOpen
            ? (info.HasLinuxAsset
                ? "Update Now downloads the Linux build, verifies it, installs it and restarts Nuvio. You can also open the GitHub release page."
                : "Open the GitHub release page to download the newest version.")
            : "This release has no release page URL.", 13, false, Ui.Subtle));

        var status = Ui.Label("", 13, false, Ui.Muted);
        status.IsVisible = false;
        card.Children.Add(status);

        var later = Ui.Btn("Later", () => DismissUpdateDialog(), width: 110);
        var releaseBtn = Ui.Btn(canOpen ? "Open Release Page" : "Close", () =>
        {
            if (canOpen) CompleteUpdateDialog(true);
            else DismissUpdateDialog();
        }, width: 180);
        Button updateBtn = null;
        if (info.HasLinuxAsset)
        {
            updateBtn = Ui.Btn("Update Now", () => _ = RunUpdateAsync(), primary: true, width: 150);
        }
        var buttons = Ui.HRow(6);
        if (updateBtn != null) buttons.Children.Add(updateBtn);
        buttons.Children.Add(releaseBtn);
        buttons.Children.Add(later);
        card.Children.Add(buttons);

        async Task RunUpdateAsync()
        {
            if (updateBtn == null) return;
            updateBtn.IsEnabled = false;
            releaseBtn.IsEnabled = false;
            later.IsEnabled = false;
            status.IsVisible = true;
            status.Foreground = Ui.Muted;
            status.Text = "Preparing update...";
            try
            {
                bool ok = await UpdateService.DownloadAndInstallAsync(info,
                    msg => Dispatcher.UIThread.Post(() =>
                    {
                        if (!tcs.Task.IsCompleted) status.Text = msg ?? string.Empty;
                    }));
                if (tcs.Task.IsCompleted) return;
                if (ok)
                {
                    status.Text = "Update installed. Restarting Nuvio...";
                    updateBtn.Content = "Restarting...";
                    await Task.Delay(800);
                    UpdateService.RestartApp();
                    return;
                }
                status.Foreground = Ui.Accent;
                status.Text = "No Linux update package was available for this release.";
            }
            catch (Exception ex)
            {
                P2PDiagnostics.LogException("[update] install failed", ex);
                if (!tcs.Task.IsCompleted)
                {
                    status.Foreground = Ui.Accent;
                    status.Text = "Update failed: " + ex.Message;
                }
            }
            if (!tcs.Task.IsCompleted)
            {
                updateBtn.IsEnabled = true;
                releaseBtn.IsEnabled = true;
                later.IsEnabled = true;
            }
        }

        var cardBorder = new Border
        {
            Background = Ui.Panel,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(28),
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = card
        };
        var overlay = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#CC000000")),
            Child = cardBorder,
            ZIndex = 100
        };
        Grid.SetColumn(overlay, 0);
        Grid.SetColumnSpan(overlay, Math.Max(1, _rootGrid.ColumnDefinitions.Count));
        _updateDialogOverlay = overlay;
        _content.IsEnabled = false;
        _railBorder.IsEnabled = false;
        _rootGrid.Children.Add(overlay);
        Dispatcher.UIThread.Post(() =>
        {
            try { (updateBtn ?? (canOpen ? releaseBtn : later)).Focus(); } catch { }
        }, DispatcherPriority.Background);

        bool result = await tcs.Task;
        _updateDialogOpen = false;
        if (ReferenceEquals(_updateDialogTcs, tcs)) _updateDialogTcs = null;
        _content.IsEnabled = true;
        _railBorder.IsEnabled = true;
        if (result && canOpen)
            await UpdateService.OpenReleasePageAsync(info.ReleaseUrl);
        if (_content.Content is Control current) FocusNavigator.FocusFirst(current);
        return result;
    }

    private void CompleteUpdateDialog(bool openRelease)
    {
        if (_updateDialogOverlay != null)
        {
            _rootGrid.Children.Remove(_updateDialogOverlay);
            _updateDialogOverlay = null;
        }
        if (_updateDialogTcs != null && !_updateDialogTcs.Task.IsCompleted)
            _updateDialogTcs.TrySetResult(openRelease);
    }

    private void DismissUpdateDialog()
    {
        if (_updateDialogOverlay != null)
        {
            _rootGrid.Children.Remove(_updateDialogOverlay);
            _updateDialogOverlay = null;
        }
        if (_updateDialogTcs != null && !_updateDialogTcs.Task.IsCompleted)
            _updateDialogTcs.TrySetResult(false);
    }

    public void ReturnToStreamsAndFallback(StreamItem failed)
    {
        if (ActivePlayer != null)
        {
            ActivePlayer = null;
        }
        GoBack();
        if (_current is StreamSelectionView streams && failed != null)
        {
            _ = streams.TryFallbackAsync(failed);
        }
    }
}
