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

    private readonly ColumnDefinition _sidebarColumn = new(76, GridUnitType.Pixel);
    private readonly Border _railBorder;
    private readonly List<TextBlock> _railLabels = new();
    private readonly Dictionary<string, Button> _navButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBlock _profileInitial;
    private readonly TextBlock _hintText;
    private readonly Border _toastBorder;
    private readonly TextBlock _toastText;
    private int _toastGeneration;
    private bool _sidebarExpanded;
    private bool _minimizedForPlayer;
    private WindowState _stateBeforePlayer = WindowState.Maximized;
    private bool _fullscreen;
    private bool _initializedChrome;
    private string _activeSection = "Home";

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

        _railBorder = BuildRail(out _profileInitial);
        Grid.SetColumn(_railBorder, 0);

        _hintText = Ui.Label("", 12, false, Ui.Subtle, wrap: false);
        var hintBorder = new Border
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
        Grid.SetRow(hintBorder, 1);
        mainGrid.Children.Add(contentLayer);
        mainGrid.Children.Add(hintBorder);
        Grid.SetColumn(mainGrid, 1);

        var root = new Grid { Background = Ui.Bg };
        root.ColumnDefinitions.Add(_sidebarColumn);
        root.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        root.Children.Add(_railBorder);
        root.Children.Add(mainGrid);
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
            ShowHome();
        };
    }

    private Border BuildRail(out TextBlock profileInitial)
    {
        var profileText = Ui.Label("?", 12, true, Brushes.White, wrap: false);
        profileText.HorizontalAlignment = HorizontalAlignment.Center;
        profileText.VerticalAlignment = VerticalAlignment.Center;
        var avatar = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = Ui.Accent,
            Child = profileText
        };
        profileInitial = profileText;

        var stack = new StackPanel { Spacing = 3 };
        stack.Children.Add(RailButton("👤", "Profile", () => _ = OnProfileButtonAsync(), avatar, out _));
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
        if (_fullscreen) return;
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
        if (_fullscreen)
        {
            _railBorder.IsVisible = false;
            _sidebarColumn.Width = new GridLength(0);
            return;
        }
        _railBorder.IsVisible = true;
        _railBorder.Width = _sidebarExpanded ? 196 : 58;
        _sidebarColumn.Width = new GridLength(_sidebarExpanded ? 218 : 76);
    }

    private async Task OnProfileButtonAsync()
    {
        var account = NuvioAccountService.Instance;
        if (account.IsSignedIn && account.Profiles.Count > 1)
        {
            int idx = account.Profiles.FindIndex(p => p.ProfileIndex == account.ActiveProfileIndex);
            var next = account.Profiles[(idx + 1) % account.Profiles.Count];
            try
            {
                await account.SetActiveProfileAsync(next.ProfileIndex);
                UpdateProfileChrome();
                ShowToast($"Profile: {next.DisplayName}");
                if (_current is HomeView) ShowHome();
            }
            catch (Exception ex)
            {
                ShowToast("Profile switch failed: " + ex.Message);
            }
            return;
        }
        ShowSettings("Account");
    }

    private void UpdateProfileChrome()
    {
        try
        {
            var account = NuvioAccountService.Instance;
            var profile = account.ActiveProfile;
            _profileInitial.Text = profile != null && !string.IsNullOrWhiteSpace(profile.Initial)
                ? profile.Initial
                : (account.IsSignedIn ? "U" : "?");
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
            var state = _minimizedForPlayer ? _stateBeforePlayer : WindowState;
            if (state == WindowState.Minimized) state = _stateBeforePlayer;
            s.LinuxWindowState = state.ToString();
            _ = SettingsService.Instance.SaveSettingsAsync();
        }
        catch { }
    }

    private void ApplyFullscreenChrome()
    {
        if (WindowState == WindowState.FullScreen)
        {
            _fullscreen = true;
            _railBorder.IsVisible = false;
            _sidebarColumn.Width = new GridLength(0);
        }
        else
        {
            _fullscreen = false;
            ApplySidebarMetrics();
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
        if (e.Key == Key.F11)
        {
            WindowState = WindowState == WindowState.FullScreen ? WindowState.Maximized : WindowState.FullScreen;
            ApplyFullscreenChrome();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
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
                if (ActivePlayer != null && ActivePlayer.HandleGamepad(action)) return;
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
                        WindowState = WindowState == WindowState.FullScreen ? WindowState.Maximized : WindowState.FullScreen;
                        ApplyFullscreenChrome();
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
            hints = "A Pause  ·  D-Pad Seek / Volume  ·  LB / RB ±30s  ·  Start Fullscreen  ·  B Exit";
        else if (_current is SearchView)
            hints = "Type to search  ·  Enter Search  ·  B Back  ·  F11 Fullscreen";
        else if (_current is AddonsView)
            hints = "A Select  ·  B Back  ·  Refresh reloads manifests  ·  F11 Fullscreen";
        else
            hints = "A Select  ·  B Back  ·  Y Search  ·  Start Fullscreen  ·  F11 Desktop fullscreen";
        _hintText.Text = hints;
    }

    public void ShowHome() => NavigateRoot(new HomeView(this));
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
