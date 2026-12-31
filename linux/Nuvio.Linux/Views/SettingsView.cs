using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class SettingsView : UserControl
{
    private readonly MainWindow _shell;
    private readonly StackPanel _rail = new() { Spacing = 2 };
    private readonly StackPanel _content = new() { Spacing = 18 };
    private readonly TextBlock _categoryTitle = Ui.Label("Account", 30, true);
    private readonly TextBlock _categorySubtitle = Ui.Label("", 14, false, Ui.Muted);

    private readonly StackPanel _toggles = new() { Spacing = 6 };
    private readonly StackPanel _accountPanel = new() { Spacing = 10 };
    private readonly StackPanel _appearancePanel = new() { Spacing = 12 };
    private readonly StackPanel _playbackPanel = new() { Spacing = 12 };
    private readonly StackPanel _integrationPanel = new() { Spacing = 10 };
    private readonly StackPanel _aboutPanel = new() { Spacing = 8 };

    private readonly TextBlock _accountStatus = Ui.Label("", 14, false, Ui.Muted);
    private readonly TextBlock _accountDetail = Ui.Label("", 13, false, Ui.Subtle);
    private readonly StackPanel _profilesPanel = new() { Spacing = 6 };
    private readonly ComboBox _themeCombo = new() { MinWidth = 220 };
    private readonly ComboBox _streamAddonLimitCombo = new() { MinWidth = 220 };
    private readonly ComboBox _homeCatalogLimitCombo = new() { MinWidth = 220 };
    private readonly TextBox _tmdbKeyBox = new() { Watermark = "TMDB API key (v3) or Read Access Token (v4)", PasswordChar = '*' };
    private readonly TextBox _traktClientIdBox = new() { Watermark = "Trakt Client ID" };
    private readonly TextBox _traktSecretBox = new() { Watermark = "Trakt Client Secret", PasswordChar = '*' };
    private readonly TextBox _traktTokenBox = new() { Watermark = "Trakt access token (optional, private lists)", PasswordChar = '*' };
    private readonly TextBlock _integrationStatus = Ui.Label("", 13, false, Ui.Subtle);
    private readonly TextBlock _traktStatus = Ui.Label("", 13, false, Ui.Muted);
    private readonly Dictionary<string, StackPanel> _panels = new();
    private string _activeCategory = "Account";
    private bool _signingIn;
    private string _pendingTraktDeviceCode;
    private bool _suppressThemeEvent;

    private sealed record CategoryInfo(string Group, string Label, string Title, string Subtitle);

    private static readonly (string Key, CategoryInfo Info)[] Categories =
    {
        ("Account", new CategoryInfo("YOU", "Account", "Account", "Nuvio account, profiles and cloud sync.")),
        ("Appearance", new CategoryInfo("LOOK", "Appearance", "Appearance", "Accent colour and AMOLED background.")),
        ("Playback", new CategoryInfo("WATCH", "Playback", "Playback", "Player, stream selection, subtitles and P2P options.")),
        ("Integration", new CategoryInfo("SERVICES", "Integration", "Integration", "TMDB and Trakt collection sources.")),
        ("About", new CategoryInfo("SYSTEM", "About", "About", "Version and attributions."))
    };

    public SettingsView(MainWindow shell, string initialCategory = "Account")
    {
        _shell = shell;

        BuildAccountPanel();
        BuildAppearancePanel();
        BuildPlaybackPanel();
        BuildIntegrationPanel();
        BuildAboutPanel();

        _panels["Account"] = _accountPanel;
        _panels["Appearance"] = _appearancePanel;
        _panels["Playback"] = _playbackPanel;
        _panels["Integration"] = _integrationPanel;
        _panels["About"] = _aboutPanel;

        _rail.Margin = new Thickness(10, 14, 10, 18);
        _rail.Children.Add(Ui.Label("Settings", 26, true));
        string lastGroup = null;
        foreach (var (key, info) in Categories)
        {
            if (info.Group != lastGroup)
            {
                var groupLabel = Ui.Label(info.Group, 12, true, Ui.Accent);
                groupLabel.Margin = new Thickness(10, 12, 10, 4);
                _rail.Children.Add(groupLabel);
                lastGroup = info.Group;
            }
            _rail.Children.Add(RailButton(info.Label, key));
        }

        var railBorder = new Border
        {
            Background = Ui.Panel,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Child = new ScrollViewer
            {
                Content = _rail,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            }
        };
        Grid.SetColumn(railBorder, 0);

        var header = new StackPanel { Spacing = 4, Margin = new Thickness(0, 2, 0, 12) };
        header.Children.Add(_categoryTitle);
        header.Children.Add(_categorySubtitle);

        var contentScroll = new ScrollViewer
        {
            Content = _content,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        Grid.SetRow(contentScroll, 1);
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(0) };
        right.Children.Add(header);
        right.Children.Add(contentScroll);
        Grid.SetColumn(right, 1);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("224,*"),
            ColumnSpacing = 24,
            Margin = new Thickness(40, 26, 36, 26)
        };
        grid.Children.Add(railBorder);
        grid.Children.Add(right);
        Content = grid;

        SelectCategory(Categories.Any(c => c.Key == initialCategory) ? initialCategory : "Account");
        Loaded += (_, _) =>
        {
            BuildToggles();
            RefreshAccount();
            LoadIntegrationKeys();
            SelectCategory(_activeCategory);
        };
    }

    private Button RailButton(string label, string key)
    {
        var btn = new Button
        {
            Content = label,
            Tag = key,
            Background = Brushes.Transparent,
            Foreground = Ui.Muted,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            MinHeight = 38,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
        };
        btn.Click += (_, _) => SelectCategory(key);
        btn.GotFocus += (_, _) => { if (_activeCategory != key) SelectCategory(key); };
        return btn;
    }

    private void SelectCategory(string key)
    {
        var entry = Categories.FirstOrDefault(c => c.Key == key);
        if (entry.Info == null) entry = Categories[0];
        _activeCategory = entry.Key;
        _categoryTitle.Text = entry.Info.Title;
        _categorySubtitle.Text = entry.Info.Subtitle;

        foreach (var panel in _panels.Values) panel.IsVisible = false;
        if (_panels.TryGetValue(entry.Key, out var active)) active.IsVisible = true;

        foreach (var child in _rail.Children)
        {
            if (child is Button btn && btn.Tag is string tag)
            {
                bool selected = tag == _activeCategory;
                btn.Background = selected ? Ui.Accent : Brushes.Transparent;
                btn.Foreground = selected ? Brushes.White : Ui.Muted;
            }
        }

        Ui.Clear(_content);
        if (_panels.TryGetValue(_activeCategory, out var panelToAdd)) _content.Children.Add(panelToAdd);
    }

    private void BuildAccountPanel()
    {
        _accountPanel.Children.Add(Ui.Label("Nuvio Account", 18, true));
        _accountPanel.Children.Add(_accountStatus);
        _accountPanel.Children.Add(_accountDetail);
        var buttons = Ui.HRow();
        buttons.Children.Add(Ui.Btn("Sign in with Nuvio (device code)", () => _ = StartSignInAsync(), primary: true));
        buttons.Children.Add(Ui.Btn("Sign out", () => _ = SignOutAsync()));
        buttons.Children.Add(Ui.Btn("Sync now", () => _ = SyncAsync()));
        _accountPanel.Children.Add(buttons);
        _accountPanel.Children.Add(Ui.Label("Profiles", 16, true));
        _accountPanel.Children.Add(_profilesPanel);
        _accountPanel.Children.Add(Ui.Label("Profiles, addons, collections and watch progress sync through your Nuvio account.", 13, false, Ui.Subtle));
    }

    private void BuildAppearancePanel()
    {
        _appearancePanel.Children.Add(Ui.Label("Accent Colour Theme", 18, true));
        _themeCombo.ItemsSource = Enum.GetValues<AppThemeName>().ToList();
        _themeCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressThemeEvent || _themeCombo.SelectedItem is not AppThemeName theme) return;
            var s = SettingsService.Instance.Settings;
            s.Theme = theme;
            Ui.ApplyTheme(theme, s.AmoledMode);
            await SettingsService.Instance.SaveSettingsAsync();
            _shell.ShowToast($"Theme: {theme}");
        };
        _appearancePanel.Children.Add(_themeCombo);
        _appearancePanel.Children.Add(Ui.Label("Changes apply immediately to buttons, links, focus highlights and the mpv accent palette.", 13, false, Ui.Subtle));
    }

    private void BuildPlaybackPanel()
    {
        _playbackPanel.Children.Add(Ui.Label("Playback Options", 18, true));
        _playbackPanel.Children.Add(_toggles);
        _playbackPanel.Children.Add(Ui.Label("Stream Selection", 16, true));
        var s = SettingsService.Instance.Settings;
        var limitOptions = new List<string>
        {
            "10", "15", "20 (Default)", "30", "40", "50", "75", "100", "All Streams"
        };
        int currentLimit = Math.Max(0, s.StreamResultLimit);
        string currentLabel = currentLimit == 0 ? "All Streams"
            : (currentLimit == 20 ? "20 (Default)" : currentLimit.ToString());
        if (!limitOptions.Contains(currentLabel)) limitOptions.Add(currentLabel);
        _streamAddonLimitCombo.ItemsSource = limitOptions;
        _streamAddonLimitCombo.SelectedItem = currentLabel;
        _streamAddonLimitCombo.SelectionChanged += async (_, _) =>
        {
            if (_streamAddonLimitCombo.SelectedItem is not string label) return;
            int value = label.StartsWith("All", StringComparison.OrdinalIgnoreCase)
                ? 0
                : (int.TryParse(label.Split(' ')[0], out var parsed) ? parsed : 20);
            if (value == SettingsService.Instance.Settings.StreamResultLimit) return;
            SettingsService.Instance.Settings.StreamResultLimit = value;
            await SettingsService.Instance.SaveSettingsAsync();
            _shell.ShowToast($"Max streams shown: {(value == 0 ? "All" : value.ToString())}");
        };
        _playbackPanel.Children.Add(Ui.Label("Max Streams to Show", 14, true));
        _playbackPanel.Children.Add(_streamAddonLimitCombo);
        _playbackPanel.Children.Add(Ui.Label(
            "Only the top N best-matching streams are shown after searching all enabled addons. Lower keeps the stream list fast to browse; All shows every result.",
            13, false, Ui.Subtle));

        var homeLimitOptions = new List<string>
        {
            "10", "20", "30 (Default)", "40", "50", "75", "100", "All Catalog Rows"
        };
        int currentHomeLimit = Math.Max(0, s.HomeCatalogLimit);
        string currentHomeLabel = currentHomeLimit == 0 ? "All Catalog Rows"
            : (currentHomeLimit == 30 ? "30 (Default)" : currentHomeLimit.ToString());
        if (!homeLimitOptions.Contains(currentHomeLabel)) homeLimitOptions.Add(currentHomeLabel);
        _homeCatalogLimitCombo.ItemsSource = homeLimitOptions;
        _homeCatalogLimitCombo.SelectedItem = currentHomeLabel;
        _homeCatalogLimitCombo.SelectionChanged += async (_, _) =>
        {
            if (_homeCatalogLimitCombo.SelectedItem is not string label) return;
            int value = label.StartsWith("All", StringComparison.OrdinalIgnoreCase)
                ? 0
                : (int.TryParse(label.Split(' ')[0], out var parsed) ? parsed : 30);
            if (value == SettingsService.Instance.Settings.HomeCatalogLimit) return;
            SettingsService.Instance.Settings.HomeCatalogLimit = value;
            await SettingsService.Instance.SaveSettingsAsync();
            _shell.ShowToast($"Home catalog limit: {(value == 0 ? "All" : value.ToString())}");
        };
        _playbackPanel.Children.Add(Ui.Label("Max Home Catalog Rows", 14, true));
        _playbackPanel.Children.Add(_homeCatalogLimitCombo);
        _playbackPanel.Children.Add(Ui.Label(
            "Limits how many Home catalog rows are fetched and rendered. Lower is faster with large addon collections.",
            13, false, Ui.Subtle));

        _playbackPanel.Children.Add(Ui.Label("Linux Player", 18, true));
        _playbackPanel.Children.Add(Ui.Label(
            "Playback uses the external mpv window; Nuvio minimizes while mpv is active and restores when it closes.\n" +
            "mpv keyboard: Space pause · ←/→ seek · ↑/↓ volume · f fullscreen · s subtitles · j audio · q quit.\n" +
            "Controller: A pause · D-pad seek/volume · B exit · Start fullscreen.",
            13, false, Ui.Muted));
    }

    private void BuildIntegrationPanel()
    {
        _integrationPanel.Children.Add(Ui.Label("TMDB", 18, true));
        _integrationPanel.Children.Add(Ui.Label(
            "Required to load TMDB-backed Nuvio collection folders. Enter a TMDB API Key (v3) or Read Access Token (v4).",
            13, false, Ui.Muted));
        _integrationPanel.Children.Add(_tmdbKeyBox);

        _integrationPanel.Children.Add(Ui.Label("Trakt", 18, true));
        _integrationPanel.Children.Add(Ui.Label(
            "A Trakt Client ID enables public Trakt list folders. Sign in with a Client ID/Secret to enable private lists and scrobbling.",
            13, false, Ui.Muted));
        _integrationPanel.Children.Add(_traktClientIdBox);
        _integrationPanel.Children.Add(_traktSecretBox);
        _integrationPanel.Children.Add(_traktTokenBox);

        var buttons = Ui.HRow();
        buttons.Children.Add(Ui.Btn("Save integration keys", () => _ = SaveIntegrationKeysAsync(), primary: true));
        buttons.Children.Add(Ui.Btn("Connect Trakt", () => _ = StartTraktSignInAsync()));
        buttons.Children.Add(Ui.Btn("Complete Trakt sign-in", () => _ = CompleteTraktSignInAsync()));
        _integrationPanel.Children.Add(buttons);
        _integrationPanel.Children.Add(_traktStatus);
        _integrationPanel.Children.Add(_integrationStatus);
    }

    private void BuildAboutPanel()
    {
        _aboutPanel.Children.Add(Ui.Label("About", 18, true));
        _aboutPanel.Children.Add(Ui.Label(
            $"Nuvio DR for Linux {AppInfo.Version}\n" +
            "Unofficial UWP/Linux port of NuvioTV by NuvioMedia (Android TV). GPL-3.0 — see LICENSE in the repository.",
            13, false, Ui.Subtle));
    }

    private void LoadIntegrationKeys()
    {
        var s = SettingsService.Instance.Settings;
        _tmdbKeyBox.Text = s.TmdbApiKey ?? string.Empty;
        _traktClientIdBox.Text = s.TraktClientId ?? string.Empty;
        _traktSecretBox.Text = s.TraktClientSecret ?? string.Empty;
        _traktTokenBox.Text = s.TraktAccessToken ?? string.Empty;
        _suppressThemeEvent = true;
        _themeCombo.SelectedItem = s.Theme;
        _suppressThemeEvent = false;
        _traktStatus.Text = string.IsNullOrWhiteSpace(s.TraktAccessToken) ? "Trakt: not connected" : "Trakt: connected";
    }

    private async Task SaveIntegrationKeysAsync()
    {
        try
        {
            var s = SettingsService.Instance.Settings;
            s.TmdbApiKey = _tmdbKeyBox.Text?.Trim() ?? string.Empty;
            s.TraktClientId = _traktClientIdBox.Text?.Trim() ?? string.Empty;
            s.TraktClientSecret = _traktSecretBox.Text?.Trim() ?? string.Empty;
            string token = _traktTokenBox.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(token) && !string.Equals(s.TraktAccessToken, token, StringComparison.Ordinal))
                s.TraktAccessToken = token;
            await SettingsService.Instance.SaveSettingsAsync();
            _integrationStatus.Text = "Integration keys saved.";
            _shell.ShowToast("Integration keys saved");
        }
        catch (Exception ex)
        {
            _integrationStatus.Text = "Could not save keys: " + ex.Message;
        }
    }

    private async Task StartTraktSignInAsync()
    {
        string clientId = _traktClientIdBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(clientId))
        {
            _traktStatus.Text = "Enter a Trakt Client ID first.";
            return;
        }
        try
        {
            var info = await TraktService.Instance.RequestDeviceCodeAsync(clientId);
            if (info == null)
            {
                _traktStatus.Text = "Could not request a Trakt device code.";
                return;
            }
            _pendingTraktDeviceCode = info.DeviceCode;
            _traktStatus.Text = $"Open {info.VerificationUrl} and enter code {info.UserCode}, then press Complete Trakt sign-in.";
        }
        catch (Exception ex)
        {
            _traktStatus.Text = "Trakt sign-in failed: " + ex.Message;
        }
    }

    private async Task CompleteTraktSignInAsync()
    {
        if (string.IsNullOrWhiteSpace(_pendingTraktDeviceCode))
        {
            _traktStatus.Text = "Start Connect Trakt first.";
            return;
        }
        string clientId = _traktClientIdBox.Text?.Trim() ?? string.Empty;
        string secret = _traktSecretBox.Text?.Trim() ?? string.Empty;
        bool ok = await TraktService.Instance.PollDeviceTokenAsync(clientId, secret, _pendingTraktDeviceCode);
        _traktStatus.Text = ok ? "Trakt: connected" : "Authorization not completed yet. Approve the code and try again.";
        if (ok) _shell.ShowToast("Trakt connected");
    }

    private void BuildToggles()
    {
        Ui.Clear(_toggles);
        var s = SettingsService.Instance.Settings;
        AddToggle("Auto-Play Best Stream", s.AutoPlayBestStream, v => s.AutoPlayBestStream = v);
        AddToggle("Auto-Fallback to Next Stream on Failure", s.AutoFallbackNextStream, v => s.AutoFallbackNextStream = v);
        AddToggle("Built-In P2P Torrent Streaming", s.EnableP2PTorrentStreaming, v => s.EnableP2PTorrentStreaming = v);
        AddToggle("Auto-Play Next Episode", s.AutoPlayNextEpisode, v => s.AutoPlayNextEpisode = v);
        AddToggle("Prefer HDR / Dolby Vision Streams", s.AutoSwitchHdmiHdr, v => s.AutoSwitchHdmiHdr = v);
        AddToggle("Hardware Decoding (mpv hwdec=auto-safe)", s.HardwareDecoding, v => s.HardwareDecoding = v);
        AddToggle("Start mpv Fullscreen", s.LinuxStartMpvFullscreen, v => s.LinuxStartMpvFullscreen = v);
        AddToggle("Blur Unwatched Episode Thumbnails", s.BlurUnwatchedEpisodes, v => s.BlurUnwatchedEpisodes = v);
        var clear = Ui.Btn("Clear Continue Watching", async () =>
        {
            await SettingsService.Instance.ClearAllWatchProgressAsync();
            _shell.ShowToast("Continue Watching cleared");
        });
        clear.HorizontalAlignment = HorizontalAlignment.Left;
        _toggles.Children.Add(clear);
    }

    private void AddToggle(string label, bool value, Action<bool> setter)
    {
        Button button = null;
        button = Ui.Btn($"{label}: {(value ? "On" : "Off")}", () =>
        {
            bool next = !(button.Content?.ToString()?.EndsWith("On") ?? false);
            setter(next);
            button.Content = $"{label}: {(next ? "On" : "Off")}";
            _ = SettingsService.Instance.SaveSettingsAsync();
        });
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        _toggles.Children.Add(button);
    }

    private void RefreshAccount()
    {
        var account = NuvioAccountService.Instance;
        if (account.IsSignedIn)
        {
            _accountStatus.Text = $"Signed in{(string.IsNullOrWhiteSpace(account.Email) ? "" : " as " + account.Email)}";
            _accountDetail.Text = $"{account.Profiles.Count} profile(s); active profile {account.ActiveProfileIndex}.";
        }
        else
        {
            _accountStatus.Text = "Not signed in";
            _accountDetail.Text = "Sign in to sync profiles, addons, collections and watch progress across devices.";
        }
        Ui.Clear(_profilesPanel);
        if (account.IsSignedIn && account.Profiles.Count > 0)
        {
            var row = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var profile in account.Profiles)
            {
                var captured = profile;
                bool active = profile.ProfileIndex == account.ActiveProfileIndex;
                row.Children.Add(Ui.Btn((active ? "● " : "") + profile.DisplayName, async () =>
                {
                    try
                    {
                        await account.SetActiveProfileAsync(captured.ProfileIndex);
                        RefreshAccount();
                        _shell.ShowToast($"Profile: {captured.DisplayName}");
                    }
                    catch (Exception ex)
                    {
                        _shell.ShowToast("Profile switch failed: " + ex.Message);
                    }
                }, primary: active));
            }
            _profilesPanel.Children.Add(row);
        }
    }

    private async Task StartSignInAsync()
    {
        if (_signingIn) return;
        _signingIn = true;
        try
        {
            var info = await NuvioAccountService.Instance.StartDeviceLoginAsync();
            _accountStatus.Text = $"Go to {info.VerificationUrl} and enter code {info.UserCode}";
            _accountDetail.Text = $"Or open {info.LinkUrl}";
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await NuvioAccountService.Instance.WaitForDeviceLoginAsync(cts.Token);
            _accountStatus.Text = "Signed in.";
            RefreshAccount();
        }
        catch (Exception ex)
        {
            _accountStatus.Text = "Sign-in failed: " + ex.Message;
        }
        finally
        {
            _signingIn = false;
        }
    }

    private async Task SignOutAsync()
    {
        try { await NuvioAccountService.Instance.SignOutAsync(); } catch { }
        RefreshAccount();
    }

    private async Task SyncAsync()
    {
        try
        {
            await NuvioAccountService.Instance.PullProfilesAsync();
            await NuvioAccountService.Instance.PullProfileAddonsAsync();
            await NuvioAccountService.Instance.PullAndMergeWatchProgressAsync();
            try { await CollectionService.Instance.ReloadForActiveProfileAsync(); } catch { }
            _accountDetail.Text = "Sync complete.";
            _shell.ShowToast("Sync complete");
        }
        catch (Exception ex)
        {
            _accountDetail.Text = "Sync failed: " + ex.Message;
        }
    }
}
