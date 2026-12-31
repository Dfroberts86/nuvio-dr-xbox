using System;
using System.Collections.Generic;
using System.Linq;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.ApplicationModel;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed partial class SettingsPage : Page
    {
        private sealed class SubtitleOption
        {
            public string Label { get; set; }
            public string Value { get; set; }
            public override string ToString() => Label;
        }

        private sealed class AddonLimitOption
        {
            public string Label { get; set; }
            public int Value { get; set; }
            public override string ToString() => Label;
        }

        private bool _loading;
        private TraktDeviceCodeInfo _pendingDeviceCode;
        private static string _lastCategory = "Account";
        private string _activeCategory = "Account";

        public SettingsPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _loading = true;
            try
            {
                var s = SettingsService.Instance.Settings;
                ThemeCombo.ItemsSource = Enum.GetValues(typeof(AppThemeName)).Cast<AppThemeName>().ToList();
                ThemeCombo.SelectedItem = s.Theme;
                AmoledToggle.IsOn = s.AmoledMode;

                var engines = new[] { "Auto (VLC + Native Fallback)", "VLC", "Native" };
                PlayerEngineCombo.ItemsSource = engines;
                if (string.Equals(s.PlayerEnginePreference, "VLC", StringComparison.OrdinalIgnoreCase))
                    PlayerEngineCombo.SelectedIndex = 1;
                else if (string.Equals(s.PlayerEnginePreference, "Native", StringComparison.OrdinalIgnoreCase))
                    PlayerEngineCombo.SelectedIndex = 2;
                else
                    PlayerEngineCombo.SelectedIndex = 0;

                HardwareDecodeToggle.IsOn = s.HardwareDecoding;
                AutoPlayBestStreamToggle.IsOn = s.AutoPlayBestStream;
                AutoSwitchHdmiHdrToggle.IsOn = s.AutoSwitchHdmiHdr;
                AutoPlayNextToggle.IsOn = s.AutoPlayNextEpisode;
                AutoFallbackToggle.IsOn = s.AutoFallbackNextStream;
                InitStreamAddonLimitCombo(s);
                InitHomeCatalogLimitCombo(s);
                BlurUnwatchedToggle.IsOn = s.BlurUnwatchedEpisodes;
                EnableP2PToggle.IsOn = s.EnableP2PTorrentStreaming;
                SeekSecondsBox.Text = s.SeekStepSeconds.ToString();
                NetworkBufferBox.Text = s.NetworkBufferSeconds.ToString();
                AutoSkipIntroToggle.IsOn = s.AutoSkipIntro;
                AutoSkipOutroToggle.IsOn = s.AutoSkipOutro;
                InitPreferredSubtitleCombo(s);
                try
                {
                    var v = Package.Current.Id.Version;
                    VersionText.Text = $"Version {v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
                }
                catch { }
                if (s.LastUpdateCheckUtc != DateTimeOffset.MinValue)
                    UpdateStatusText.Text = $"Last checked for updates: {s.LastUpdateCheckUtc.ToLocalTime():g}.";
                InitSubtitleStyleControls(s);

                RealDebridBox.Password = s.RealDebridApiKey ?? string.Empty;
                TorboxBox.Password = s.TorboxApiKey ?? string.Empty;
                PremiumizeBox.Password = s.PremiumizeApiKey ?? string.Empty;

                TraktClientIdBox.Text = s.TraktClientId ?? string.Empty;
                TraktClientSecretBox.Password = s.TraktClientSecret ?? string.Empty;
                TmdbApiKeyBox.Password = s.TmdbApiKey ?? string.Empty;
                TraktScrobbleToggle.IsOn = s.TraktScrobblingEnabled;
                TraktThresholdBox.Text = s.TraktCompletionThresholdPercent.ToString();
                AskProfileToggle.IsOn = s.AskProfileAtLaunch;
                RefreshTraktUi();
                RefreshAccountUi();
            }
            finally
            {
                _loading = false;
            }
            SelectCategory(_lastCategory, focusContent: false);
            FocusRailButton(_activeCategory);
        }

        // ---------- Category rail (matches NuvioTV settings structure) ----------

        private void SettingsCategory_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string key)
                SelectCategory(key, focusContent: true);
        }

        private void SettingsCategory_GotFocus(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string key && key != _activeCategory)
                SelectCategory(key, focusContent: false);
        }

        private void SettingsRail_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Right
                || e.Key == Windows.System.VirtualKey.GamepadDPadRight
                || e.Key == Windows.System.VirtualKey.GamepadLeftThumbstickRight)
            {
                if (FocusFirstContentControl(_activeCategory))
                    e.Handled = true;
            }
        }

        private void SelectCategory(string key, bool focusContent)
        {
            StackPanel panel = null;
            string title = "Account";
            string subtitle = "Nuvio account, profiles and cloud sync.";
            switch (key)
            {
                case "Account":
                    panel = AccountPanel; title = "Account"; subtitle = "Nuvio account, profiles and cloud sync."; break;
                case "Profiles":
                    panel = ProfilesPanel; title = "Profiles"; subtitle = "Per-profile addons, library, progress and collections."; break;
                case "Appearance":
                    panel = AppearancePanel; title = "Appearance"; subtitle = "Theme, AMOLED and display options."; break;
                case "ContentDiscovery":
                    panel = ContentDiscoveryPanel; title = "Content Discovery"; subtitle = "Addons, collections and home content options."; break;
                case "Playback":
                    panel = PlaybackPanel; title = "Playback"; subtitle = "Player, stream selection, subtitles, P2P and up next."; break;
                case "Integration":
                    panel = IntegrationPanel; title = "Integration"; subtitle = "Debrid providers and TMDB collection sources."; break;
                case "Tracking":
                    panel = TrackingPanel; title = "Tracking"; subtitle = "Trakt connection, scrobbling and Trakt list collections."; break;
                case "Advanced":
                    panel = AdvancedPanel; title = "Advanced"; subtitle = "Diagnostics and maintenance tools."; break;
                case "About":
                    panel = AboutPanel; title = "About"; subtitle = "Version, updates and attributions."; break;
                default:
                    key = "Account"; panel = AccountPanel; break;
            }
            if (panel == null) return;

            _activeCategory = key;
            _lastCategory = key;

            var selectedBg = Application.Current.Resources["NuvioAccentBrush"] as Brush;
            var transparent = new SolidColorBrush(Colors.Transparent);
            var mutedFg = new SolidColorBrush(Color.FromArgb(0xFF, 0xB3, 0xB3, 0xB3));
            var selectedFg = new SolidColorBrush(Colors.White);
            foreach (var child in SettingsRail.Children)
            {
                var btn = child as Button;
                if (btn == null || !(btn.Tag is string tag)) continue;
                bool selected = string.Equals(tag, _activeCategory, StringComparison.Ordinal);
                btn.Background = selected ? selectedBg : transparent;
                btn.Foreground = selected ? selectedFg : mutedFg;
            }

            AccountPanel.Visibility = Visibility.Collapsed;
            ProfilesPanel.Visibility = Visibility.Collapsed;
            AppearancePanel.Visibility = Visibility.Collapsed;
            ContentDiscoveryPanel.Visibility = Visibility.Collapsed;
            PlaybackPanel.Visibility = Visibility.Collapsed;
            IntegrationPanel.Visibility = Visibility.Collapsed;
            TrackingPanel.Visibility = Visibility.Collapsed;
            AdvancedPanel.Visibility = Visibility.Collapsed;
            AboutPanel.Visibility = Visibility.Collapsed;

            panel.Visibility = Visibility.Visible;
            SettingsCategoryTitle.Text = title;
            SettingsCategorySubtitle.Text = subtitle;
            try { SettingsContentScroll.ChangeView(null, 0, null, true); } catch { }

            if (focusContent)
            {
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    try { FocusFirstContentControl(_activeCategory); } catch { }
                });
            }
        }

        private void FocusRailButton(string key)
        {
            foreach (var child in SettingsRail.Children)
            {
                var btn = child as Button;
                if (btn != null && btn.Tag is string tag && string.Equals(tag, key, StringComparison.Ordinal))
                {
                    btn.Focus(FocusState.Programmatic);
                    return;
                }
            }
        }

        private bool FocusFirstContentControl(string key)
        {
            StackPanel panel = null;
            switch (key)
            {
                case "Account": panel = AccountPanel; break;
                case "Profiles": panel = ProfilesPanel; break;
                case "Appearance": panel = AppearancePanel; break;
                case "ContentDiscovery": panel = ContentDiscoveryPanel; break;
                case "Playback": panel = PlaybackPanel; break;
                case "Integration": panel = IntegrationPanel; break;
                case "Tracking": panel = TrackingPanel; break;
                case "Advanced": panel = AdvancedPanel; break;
                case "About": panel = AboutPanel; break;
            }
            if (panel == null) return false;
            var target = FindFirstFocusable(panel);
            return target != null && target.Focus(FocusState.Programmatic);
        }

        private static Control FindFirstFocusable(DependencyObject root)
        {
            if (root == null) return null;
            if (root is UIElement element && element.Visibility != Visibility.Visible) return null;
            if (root is Control control
                && !(control is ScrollBar)
                && control.IsTabStop
                && control.IsEnabled
                && control.FocusState == FocusState.Unfocused)
            {
                // Prefer real input controls over containers.
                if (control is Button || control is ToggleSwitch || control is ComboBox
                    || control is TextBox || control is PasswordBox || control is Slider)
                    return control;
            }
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindFirstFocusable(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private async void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            if (ThemeCombo.SelectedItem is AppThemeName theme)
            {
                SettingsService.Instance.Settings.Theme = theme;
                ThemeService.ApplyTheme(theme, SettingsService.Instance.Settings.AmoledMode);
                await SettingsService.Instance.SaveSettingsAsync();
            }
        }

        private async void AmoledToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            SettingsService.Instance.Settings.AmoledMode = AmoledToggle.IsOn;
            ThemeService.ApplyTheme(SettingsService.Instance.Settings.Theme, AmoledToggle.IsOn);
            await SettingsService.Instance.SaveSettingsAsync();
        }

        private void FullscreenToggle_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var view = Windows.UI.ViewManagement.ApplicationView.GetForCurrentView();
                if (view.IsFullScreenMode)
                    view.ExitFullScreenMode();
                else
                    view.TryEnterFullScreenMode();
            }
            catch
            {
            }
        }

        private async void PlayerEngineCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            switch (PlayerEngineCombo.SelectedIndex)
            {
                case 1: SettingsService.Instance.Settings.PlayerEnginePreference = "VLC"; break;
                case 2: SettingsService.Instance.Settings.PlayerEnginePreference = "Native"; break;
                default: SettingsService.Instance.Settings.PlayerEnginePreference = "Auto"; break;
            }
            await SettingsService.Instance.SaveSettingsAsync();
        }

        private async void PlaybackOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            SettingsService.Instance.Settings.HardwareDecoding = HardwareDecodeToggle.IsOn;
            SettingsService.Instance.Settings.AutoPlayBestStream = AutoPlayBestStreamToggle.IsOn;
            SettingsService.Instance.Settings.AutoSwitchHdmiHdr = AutoSwitchHdmiHdrToggle.IsOn;
            SettingsService.Instance.Settings.AutoPlayNextEpisode = AutoPlayNextToggle.IsOn;
            SettingsService.Instance.Settings.AutoFallbackNextStream = AutoFallbackToggle.IsOn;
            SettingsService.Instance.Settings.BlurUnwatchedEpisodes = BlurUnwatchedToggle.IsOn;
            SettingsService.Instance.Settings.EnableP2PTorrentStreaming = EnableP2PToggle.IsOn;
            SettingsService.Instance.Settings.AutoSkipIntro = AutoSkipIntroToggle.IsOn;
            SettingsService.Instance.Settings.AutoSkipOutro = AutoSkipOutroToggle.IsOn;
            SettingsService.Instance.Settings.TraktScrobblingEnabled = TraktScrobbleToggle.IsOn;
            await SettingsService.Instance.SaveSettingsAsync();
        }

        private void InitStreamAddonLimitCombo(AppSettings s)
        {
            var values = new[] { 10, 15, 20, 30, 40, 50, 75, 100, 0 };
            var options = values.Select(v => new AddonLimitOption
            {
                Value = v,
                Label = v == 0 ? "All Enabled Addons" : (v == 20 ? "20 (Default)" : v.ToString())
            }).ToList();
            int current = Math.Max(0, s.StreamAddonLimit);
            if (!options.Any(o => o.Value == current))
                options.Add(new AddonLimitOption
                {
                    Value = current,
                    Label = current == 0 ? "All Enabled Addons" : current.ToString()
                });
            StreamAddonLimitCombo.ItemsSource = options;
            StreamAddonLimitCombo.SelectedItem = options.First(o => o.Value == current);
        }

        private async void StreamAddonLimitCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            if (StreamAddonLimitCombo.SelectedItem is AddonLimitOption option)
            {
                SettingsService.Instance.Settings.StreamAddonLimit = option.Value;
                await SettingsService.Instance.SaveSettingsAsync();
            }
        }

        private void InitHomeCatalogLimitCombo(AppSettings s)
        {
            var values = new[] { 10, 20, 30, 40, 50, 75, 100, 0 };
            var options = values.Select(v => new AddonLimitOption
            {
                Value = v,
                Label = v == 0 ? "All Catalog Rows" : (v == 30 ? "30 (Default)" : v.ToString())
            }).ToList();
            int current = Math.Max(0, s.HomeCatalogLimit);
            if (!options.Any(o => o.Value == current))
                options.Add(new AddonLimitOption
                {
                    Value = current,
                    Label = current == 0 ? "All Catalog Rows" : current.ToString()
                });
            HomeCatalogLimitCombo.ItemsSource = options;
            HomeCatalogLimitCombo.SelectedItem = options.First(o => o.Value == current);
        }

        private async void HomeCatalogLimitCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            if (HomeCatalogLimitCombo.SelectedItem is AddonLimitOption option)
            {
                SettingsService.Instance.Settings.HomeCatalogLimit = option.Value;
                await SettingsService.Instance.SaveSettingsAsync();
            }
        }

        private void InitPreferredSubtitleCombo(AppSettings s)
        {
            // Two-letter codes are written on selection. The legacy stored
            // default "eng" (from before this setting had UI) intentionally
            // does not match "en", so existing users keep following their
            // system language until they explicitly pick a language.
            var options = new List<SubtitleOption>
            {
                new SubtitleOption { Label = "System Device Language", Value = "system" },
                new SubtitleOption { Label = "English", Value = "en" },
                new SubtitleOption { Label = "Spanish", Value = "es" },
                new SubtitleOption { Label = "French", Value = "fr" },
                new SubtitleOption { Label = "German", Value = "de" },
                new SubtitleOption { Label = "Italian", Value = "it" },
                new SubtitleOption { Label = "Portuguese", Value = "pt" },
                new SubtitleOption { Label = "Dutch", Value = "nl" },
                new SubtitleOption { Label = "Polish", Value = "pl" },
                new SubtitleOption { Label = "Russian", Value = "ru" },
                new SubtitleOption { Label = "Turkish", Value = "tr" },
                new SubtitleOption { Label = "Swedish", Value = "sv" },
                new SubtitleOption { Label = "Danish", Value = "da" },
                new SubtitleOption { Label = "Norwegian", Value = "nb" },
                new SubtitleOption { Label = "Finnish", Value = "fi" },
                new SubtitleOption { Label = "Japanese", Value = "ja" },
                new SubtitleOption { Label = "Korean", Value = "ko" },
                new SubtitleOption { Label = "Chinese", Value = "zh" },
                new SubtitleOption { Label = "Arabic", Value = "ar" },
                new SubtitleOption { Label = "Hindi", Value = "hi" }
            };
            PreferredSubtitleCombo.ItemsSource = options;
            PreferredSubtitleCombo.SelectedItem =
                options.FirstOrDefault(o => string.Equals(o.Value, s.PreferredSubtitleLanguage, StringComparison.OrdinalIgnoreCase))
                ?? options[0];
        }

        private async void PreferredSubtitleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            if (PreferredSubtitleCombo.SelectedItem is SubtitleOption opt)
            {
                SettingsService.Instance.Settings.PreferredSubtitleLanguage = opt.Value;
                await SettingsService.Instance.SaveSettingsAsync();
            }
        }

        private void ManageAddons_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current.NavigateSection("Addons");
        }

        private async void ClearContinueWatching_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = "Clear Continue Watching?",
                Content = "This removes all in-progress items for the active profile. Your library is not affected.",
                PrimaryButtonText = "Clear",
                CloseButtonText = "Cancel"
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await SettingsService.Instance.ClearAllWatchProgressAsync();
            await new MessageDialog("Continue Watching cleared.", "Settings").ShowAsync();
        }

        private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            CheckUpdatesButton.IsEnabled = false;
            UpdateStatusText.Text = "Checking GitHub for the latest release…";
            try
            {
                var info = await UpdateService.CheckAsync();
                var settings = SettingsService.Instance.Settings;
                settings.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
                await SettingsService.Instance.SaveSettingsAsync();

                if (info.IsUpdateAvailable)
                {
                    UpdateStatusText.Text =
                        $"Update available: {info.LatestVersionText} (you have {UpdateService.CurrentVersionText}).";
                    await UpdateService.ShowUpdatePromptAsync(info);
                }
                else if (!string.IsNullOrEmpty(info.LatestVersionText))
                {
                    UpdateStatusText.Text =
                        $"You're up to date. Latest release: {info.LatestVersionText} · This build: {UpdateService.CurrentVersionText}.";
                }
                else
                {
                    UpdateStatusText.Text = "Couldn't check for updates. Check your connection and try again.";
                }
            }
            catch
            {
                UpdateStatusText.Text = "Couldn't check for updates. Check your connection and try again.";
            }
            finally
            {
                CheckUpdatesButton.IsEnabled = true;
            }
        }

        private void InitSubtitleStyleControls(AppSettings s)
        {
            var fonts = new[] { "Segoe UI", "Arial", "Verdana", "Georgia", "Consolas" };
            SubtitleFontCombo.ItemsSource = fonts;
            SubtitleFontCombo.SelectedItem = fonts.Contains(s.SubtitleFontFamily) ? s.SubtitleFontFamily : "Segoe UI";

            var sizes = new[] { 16, 18, 22, 26, 30, 34, 38, 42 };
            SubtitleSizeCombo.ItemsSource = sizes;
            SubtitleSizeCombo.SelectedItem = sizes.Contains(s.SubtitleFontSize) ? s.SubtitleFontSize : 22;

            var colors = new List<SubtitleOption>
            {
                new SubtitleOption { Label = "White", Value = "#FFFFFFFF" },
                new SubtitleOption { Label = "Warm White", Value = "#FFFFF1D0" },
                new SubtitleOption { Label = "Yellow", Value = "#FFFFFF00" },
                new SubtitleOption { Label = "Cyan", Value = "#FF00FFFF" },
                new SubtitleOption { Label = "Light Green", Value = "#FF80FF80" }
            };
            SubtitleColorCombo.ItemsSource = colors;
            SubtitleColorCombo.SelectedItem = colors.FirstOrDefault(o => string.Equals(o.Value, s.SubtitleTextColor, StringComparison.OrdinalIgnoreCase)) ?? colors[0];

            var backgrounds = new List<SubtitleOption>
            {
                new SubtitleOption { Label = "Dark", Value = "#B3000000" },
                new SubtitleOption { Label = "Black", Value = "#E6000000" },
                new SubtitleOption { Label = "Translucent", Value = "#66000000" },
                new SubtitleOption { Label = "None", Value = "#00000000" }
            };
            SubtitleBackgroundCombo.ItemsSource = backgrounds;
            SubtitleBackgroundCombo.SelectedItem = backgrounds.FirstOrDefault(o => string.Equals(o.Value, s.SubtitleBackgroundColor, StringComparison.OrdinalIgnoreCase)) ?? backgrounds[0];

            var outlines = new[] { 0, 1, 2, 3 };
            SubtitleOutlineCombo.ItemsSource = outlines;
            SubtitleOutlineCombo.SelectedItem = outlines.Contains(s.SubtitleOutlineThickness) ? s.SubtitleOutlineThickness : 1;

            var shadows = new[] { "Off", "Soft", "Strong" };
            SubtitleShadowCombo.ItemsSource = shadows;
            SubtitleShadowCombo.SelectedItem = shadows.Contains(s.SubtitleShadowStrength) ? s.SubtitleShadowStrength : "Soft";
            UpdateSubtitleStylePreview(s);
        }

        private static Color ParseColor(string hex, Color fallback)
        {
            try
            {
                string value = (hex ?? string.Empty).Trim().TrimStart('#');
                if (value.Length == 6) value = "FF" + value;
                if (value.Length != 8) return fallback;
                uint argb = Convert.ToUInt32(value, 16);
                return Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
            }
            catch
            {
                return fallback;
            }
        }

        private void UpdateSubtitleStylePreview(AppSettings s)
        {
            if (SubtitleStylePreview == null) return;
            SubtitleStylePreview.Foreground = new SolidColorBrush(ParseColor(s.SubtitleTextColor, Colors.White));
            SubtitleStylePreview.FontSize = Math.Max(12, Math.Min(48, s.SubtitleFontSize));
            try { SubtitleStylePreview.FontFamily = new FontFamily(string.IsNullOrWhiteSpace(s.SubtitleFontFamily) ? "Segoe UI" : s.SubtitleFontFamily); } catch { }
            SubtitleStylePreviewBorder.Background = new SolidColorBrush(ParseColor(s.SubtitleBackgroundColor, Color.FromArgb(0xB3, 0, 0, 0)));
        }

        private async void SubtitleStyleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            var s = SettingsService.Instance.Settings;
            if (SubtitleFontCombo.SelectedItem is string font) s.SubtitleFontFamily = font;
            if (SubtitleSizeCombo.SelectedItem is int size) s.SubtitleFontSize = size;
            if (SubtitleColorCombo.SelectedItem is SubtitleOption color) s.SubtitleTextColor = color.Value;
            if (SubtitleBackgroundCombo.SelectedItem is SubtitleOption bg) s.SubtitleBackgroundColor = bg.Value;
            if (SubtitleOutlineCombo.SelectedItem is int outline) s.SubtitleOutlineThickness = outline;
            if (SubtitleShadowCombo.SelectedItem is string shadow) s.SubtitleShadowStrength = shadow;
            UpdateSubtitleStylePreview(s);
            await SettingsService.Instance.SaveSettingsAsync();
        }

        private async void SeekSecondsBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            if (int.TryParse(SeekSecondsBox.Text, out int sec) && sec >= 5 && sec <= 120)
            {
                SettingsService.Instance.Settings.SeekStepSeconds = sec;
                await SettingsService.Instance.SaveSettingsAsync();
            }
            else
            {
                SeekSecondsBox.Text = SettingsService.Instance.Settings.SeekStepSeconds.ToString();
            }
        }

        private async void NetworkBufferBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            if (int.TryParse(NetworkBufferBox.Text, out int sec) && sec >= 1 && sec <= 30)
            {
                SettingsService.Instance.Settings.NetworkBufferSeconds = sec;
                await SettingsService.Instance.SaveSettingsAsync();
            }
            else
            {
                NetworkBufferBox.Text = SettingsService.Instance.Settings.NetworkBufferSeconds.ToString();
            }
        }

        private async void TraktThresholdBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            if (int.TryParse(TraktThresholdBox.Text, out int pct) && pct >= 50 && pct <= 99)
            {
                SettingsService.Instance.Settings.TraktCompletionThresholdPercent = pct;
                await SettingsService.Instance.SaveSettingsAsync();
            }
            else
            {
                TraktThresholdBox.Text = SettingsService.Instance.Settings.TraktCompletionThresholdPercent.ToString();
            }
        }

        private async void SaveDebrid_Click(object sender, RoutedEventArgs e)
        {
            SettingsService.Instance.Settings.RealDebridApiKey = RealDebridBox.Password?.Trim() ?? string.Empty;
            SettingsService.Instance.Settings.TorboxApiKey = TorboxBox.Password?.Trim() ?? string.Empty;
            SettingsService.Instance.Settings.PremiumizeApiKey = PremiumizeBox.Password?.Trim() ?? string.Empty;
            await SettingsService.Instance.SaveSettingsAsync();
            await new MessageDialog("Debrid API keys saved.", "Saved").ShowAsync();
        }

        private async void TestRealDebrid_Click(object sender, RoutedEventArgs e)
        {
            bool ok = await DebridService.Instance.TestRealDebridAsync(RealDebridBox.Password ?? string.Empty);
            await new MessageDialog(ok ? "Real-Debrid connection succeeded." : "Real-Debrid authentication failed.", "Real-Debrid").ShowAsync();
        }

        private async void TestTorbox_Click(object sender, RoutedEventArgs e)
        {
            bool ok = await DebridService.Instance.TestTorboxAsync(TorboxBox.Password ?? string.Empty);
            await new MessageDialog(ok ? "TorBox connection succeeded." : "TorBox authentication failed.", "TorBox").ShowAsync();
        }

        private async void TestPremiumize_Click(object sender, RoutedEventArgs e)
        {
            bool ok = await DebridService.Instance.TestPremiumizeAsync(PremiumizeBox.Password ?? string.Empty);
            await new MessageDialog(ok ? "Premiumize connection succeeded." : "Premiumize authentication failed.", "Premiumize").ShowAsync();
        }

        private async void SaveCollectionKeys_Click(object sender, RoutedEventArgs e)
        {
            var settings = SettingsService.Instance.Settings;
            settings.TraktClientId = TraktClientIdBox.Text?.Trim() ?? string.Empty;
            settings.TmdbApiKey = TmdbApiKeyBox.Password?.Trim() ?? string.Empty;
            await SettingsService.Instance.SaveSettingsAsync();
            await new MessageDialog("TMDB key and Trakt Client ID saved.", "Integration").ShowAsync();
        }

        private async void TraktClientIdBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            string value = TraktClientIdBox.Text?.Trim() ?? string.Empty;
            if (string.Equals(SettingsService.Instance.Settings.TraktClientId ?? string.Empty, value, StringComparison.Ordinal))
                return;
            SettingsService.Instance.Settings.TraktClientId = value;
            await SettingsService.Instance.SaveSettingsAsync();
        }

        private async void TmdbApiKeyBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            string value = TmdbApiKeyBox.Password?.Trim() ?? string.Empty;
            if (string.Equals(SettingsService.Instance.Settings.TmdbApiKey ?? string.Empty, value, StringComparison.Ordinal))
                return;
            SettingsService.Instance.Settings.TmdbApiKey = value;
            await SettingsService.Instance.SaveSettingsAsync();
        }

        private async void TraktStart_Click(object sender, RoutedEventArgs e)
        {
            string clientId = TraktClientIdBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(clientId))
            {
                await new MessageDialog("Enter your Trakt Client ID first.", "Trakt").ShowAsync();
                return;
            }

            _pendingDeviceCode = await TraktService.Instance.RequestDeviceCodeAsync(clientId);
            if (_pendingDeviceCode == null)
            {
                await new MessageDialog("Failed to request a Trakt device code.", "Trakt").ShowAsync();
                return;
            }

            TraktCodePrompt.Text = $"Open {_pendingDeviceCode.VerificationUrl} and enter code: {_pendingDeviceCode.UserCode}";
            TraktCodePrompt.Visibility = Visibility.Visible;
            TraktVerifyButton.Visibility = Visibility.Visible;
        }

        private async void TraktVerify_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingDeviceCode == null) return;
            bool ok = await TraktService.Instance.PollDeviceTokenAsync(
                TraktClientIdBox.Text?.Trim() ?? string.Empty,
                TraktClientSecretBox.Password?.Trim() ?? string.Empty,
                _pendingDeviceCode.DeviceCode);

            if (ok)
            {
                TraktCodePrompt.Visibility = Visibility.Collapsed;
                TraktVerifyButton.Visibility = Visibility.Collapsed;
                RefreshTraktUi();
                await new MessageDialog("Trakt account linked!", "Trakt").ShowAsync();
            }
            else
            {
                await new MessageDialog("Authorization not yet completed. Authorize the code on trakt.tv/activate and try again.", "Trakt").ShowAsync();
            }
        }

        private async void TraktDisconnect_Click(object sender, RoutedEventArgs e)
        {
            SettingsService.Instance.Settings.TraktAccessToken = string.Empty;
            SettingsService.Instance.Settings.TraktRefreshToken = string.Empty;
            await SettingsService.Instance.SaveSettingsAsync();
            RefreshTraktUi();
        }

        private void RefreshAccountUi()
        {
            var account = NuvioAccountService.Instance;
            bool signedIn = account.IsSignedIn;
            if (signedIn)
            {
                var profile = account.ActiveProfile;
                AccountStatusText.Text =
                    (string.IsNullOrEmpty(account.Email) ? "Signed in" : $"Signed in as {account.Email}") +
                    (profile != null ? $" - profile: {profile.DisplayName}" : string.Empty) +
                    ". Addons sync per profile.";
            }
            else
            {
                AccountStatusText.Text = "Not signed in. Sign in to sync your profiles and each profile's addons.";
            }
            AccountSignInButton.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
            AccountSwitchProfileButton.Visibility = signedIn && account.Profiles.Count > 1
                ? Visibility.Visible : Visibility.Collapsed;
            AccountSignOutButton.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AccountSignIn_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current.NavigateToAccount();
        }

        private void AccountSwitchProfile_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current.NavigateToProfilePicker();
        }

        private async void AccountSignOut_Click(object sender, RoutedEventArgs e)
        {
            await NuvioAccountService.Instance.SignOutAsync();
            RefreshAccountUi();
        }

        private async void AskProfileToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            SettingsService.Instance.Settings.AskProfileAtLaunch = AskProfileToggle.IsOn;
            await SettingsService.Instance.SaveSettingsAsync();
        }

        private void RefreshTraktUi()
        {
            bool linked = TraktService.Instance.IsConfiguredAndSignedIn;
            TraktStatusText.Text = linked ? "Connected to Trakt" : "Not connected";
            TraktDisconnectButton.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
