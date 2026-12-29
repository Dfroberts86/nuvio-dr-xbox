using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class MainWindow : Window
{
    private readonly ContentControl _content = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private readonly List<Control> _backStack = new();
    private Control _current;
    private bool _initialized;

    public PlayerView ActivePlayer { get; set; }

    public MainWindow()
    {
        Title = "Nuvio";
        Width = 1366;
        Height = 820;
        MinWidth = 960;
        MinHeight = 600;
        Background = Ui.Bg;
        WindowState = WindowState.Maximized;

        var sidebar = BuildSidebar();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("210,*"), Background = Ui.Bg };
        Grid.SetColumn(sidebar, 0);
        Grid.SetColumn(_content, 1);
        grid.Children.Add(sidebar);
        grid.Children.Add(_content);
        Content = grid;

        _content.Content = new Border
        {
            Child = Ui.Label("Starting Nuvio...", 22, true, Ui.Muted),
            Padding = new Thickness(48)
        };

        KeyDown += OnKeyDown;
        GamepadService.Action += OnGamepadAction;
        GamepadService.Initialize();

        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            try
            {
                DiagFlags.Load();
                await SettingsService.Instance.InitializeAsync();
                NuvioAccountService.Instance.Initialize();
            }
            catch (Exception ex)
            {
                P2PDiagnostics.LogException("[linux] startup init failed", ex);
            }
            ShowHome();
        };
    }

    private Control BuildSidebar()
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 24, 0, 16) };
        panel.Children.Add(new Border
        {
            Child = Ui.Label("Nuvio", 28, true, Ui.TextBrush),
            Margin = new Thickness(20, 0, 12, 2)
        });
        panel.Children.Add(new Border
        {
            Child = Ui.Label("Linux desktop / CachyOS", 11, false, Ui.Subtle),
            Margin = new Thickness(20, 0, 12, 18)
        });

        void AddNav(string label, Action onClick)
        {
            var b = new Button
            {
                Content = label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brushes.Transparent,
                Foreground = Ui.TextBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(20, 10),
                Margin = new Thickness(8, 0, 8, 2),
                FontSize = 15
            };
            b.Click += (_, _) => onClick();
            panel.Children.Add(b);
        }

        AddNav("Home", ShowHome);
        AddNav("Search", () => NavigateRoot(new SearchView(this)));
        AddNav("Discover", () => NavigateRoot(new DiscoverView(this)));
        AddNav("Library", () => NavigateRoot(new LibraryView(this)));
        AddNav("Addons", () => NavigateRoot(new AddonsView(this)));
        AddNav("Settings", () => NavigateRoot(new SettingsView(this)));

        panel.Children.Add(new Border { Height = 16 });
        panel.Children.Add(new Border
        {
            Child = Ui.Label("Player: mpv\nUI: Avalonia\nGPL-3.0 fork of NuvioTV", 11, false, Ui.Subtle),
            Margin = new Thickness(20, 0, 12, 0)
        });

        return new Border
        {
            Background = Ui.Panel,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = panel
        };
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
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
                }
            }
            catch (Exception ex)
            {
                P2PDiagnostics.LogException("[linux] gamepad action failed", ex);
            }
        });
    }

    public void ShowHome() => NavigateRoot(new HomeView(this));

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
        _content.Content = view;
        Dispatcher.UIThread.Post(() => FocusNavigator.FocusFirst(view), DispatcherPriority.Background);
    }

    public void ShowDetail(DetailArgs args)
    {
        Navigate(new DetailView(this, args));
    }

    public void ShowFolder(string collectionId, string folderId, string folderTitle = null)
    {
        Navigate(new FolderDetailView(this, collectionId, folderId, folderTitle));
    }

    public void ShowStreams(StreamArgs args)
    {
        Navigate(new StreamSelectionView(this, args));
    }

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
