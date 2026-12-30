using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.UI;
using Windows.System;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Xaml.Shapes;

namespace NuvioXbox.Views
{
    public sealed partial class ProfilePickerPage : Page
    {
        private bool _busy;
        private readonly List<Button> _profileButtons = new List<Button>();
        private string _lastProfileSignature;
        private static readonly ConcurrentDictionary<string, BitmapImage> AvatarCache =
            new ConcurrentDictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);
        private static readonly HttpClient AvatarHttp = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(10));

        public ProfilePickerPage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            var account = NuvioAccountService.Instance;
            // Decode cached avatars before the first paint so the fallback
            // initials/colour circles don't flash before the real pictures.
            await PreloadAvatarsAsync(account.Profiles);
            RenderProfiles();
            try
            {
                await account.PullProfilesAsync();
                await PreloadAvatarsAsync(account.Profiles);
                RenderProfiles();
            }
            catch
            {
                // Cached profiles are already on screen.
            }
        }

        private static string ProfileSignature(IEnumerable<NuvioProfile> profiles)
        {
            return string.Join("|", (profiles ?? Enumerable.Empty<NuvioProfile>()).Select(p =>
                $"{p.ProfileIndex}:{p.DisplayName}:{p.AvatarUrl}:{p.AvatarColorHex}:{p.PinEnabled}"));
        }

        private static async Task PreloadAvatarsAsync(IEnumerable<NuvioProfile> profiles)
        {
            if (profiles == null) return;
            var urls = profiles
                .Select(p => p?.AvatarUrl)
                .Where(u => !string.IsNullOrWhiteSpace(u) && !AvatarCache.ContainsKey(u))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (urls.Count == 0) return;
            var tasks = urls.Select(LoadAvatarAsync).ToArray();
            try { await Task.WhenAll(tasks); } catch { }
        }

        private static async Task LoadAvatarAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || AvatarCache.ContainsKey(url)) return;
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
                byte[] bytes = await AvatarHttp.GetByteArrayAsync(uri);
                if (bytes == null || bytes.Length == 0) return;
                var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                {
                    writer.WriteBytes(bytes);
                    await writer.StoreAsync();
                    writer.DetachStream();
                }
                stream.Seek(0);
                var bitmap = new BitmapImage
                {
                    DecodePixelType = DecodePixelType.Logical,
                    DecodePixelWidth = 256
                };
                await bitmap.SetSourceAsync(stream);
                AvatarCache[url] = bitmap;
            }
            catch
            {
                // Failed avatar falls back to the coloured initial circle.
            }
        }

        private void TargetProfileButton_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is Button b && _profileButtons.Contains(b))
                    b.Focus(FocusState.Keyboard);
            }
            catch { }
        }

        private void ProfilePickerPage_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (_busy || _profileButtons.Count == 0) return;
            int delta = 0;
            if (e.Key == VirtualKey.GamepadDPadLeft || e.Key == VirtualKey.Left) delta = -1;
            else if (e.Key == VirtualKey.GamepadDPadRight || e.Key == VirtualKey.Right) delta = 1;
            if (delta != 0)
            {
                var focused = FocusManager.GetFocusedElement() as Button;
                int idx = _profileButtons.IndexOf(focused);
                int next = idx < 0
                    ? (delta > 0 ? 0 : _profileButtons.Count - 1)
                    : (idx + delta + _profileButtons.Count) % _profileButtons.Count;
                _profileButtons[next].Focus(FocusState.Keyboard);
                e.Handled = true;
            }
            else if ((e.Key == VirtualKey.GamepadA || e.Key == VirtualKey.Enter) &&
                     !(_profileButtons.Contains(FocusManager.GetFocusedElement() as Button)))
            {
                // If a background profile refresh stole focus, A still selects the
                // highlighted/first profile instead of silently doing nothing.
                _profileButtons[0].Focus(FocusState.Keyboard);
                e.Handled = true;
            }
        }

        private void RenderProfiles()
        {
            var account = NuvioAccountService.Instance;
            string signature = ProfileSignature(account.Profiles);
            if (_profileButtons.Count > 0 && string.Equals(signature, _lastProfileSignature, StringComparison.Ordinal))
                return;
            _lastProfileSignature = signature;
            ProfilesPanel.Children.Clear();
            _profileButtons.Clear();
            int count = account.Profiles.Count;
            double avatarSize = count >= 7 ? 76 : (count >= 5 ? 88 : 110);
            double initialFontSize = count >= 7 ? 34 : (count >= 5 ? 40 : 48);
            double nameFontSize = count >= 7 ? 15 : (count >= 5 ? 17 : 20);
            ProfilesPanel.Spacing = count >= 7 ? 12 : (count >= 5 ? 16 : 24);

            Button first = null;
            int focusIndex = 0;
            int buttonIndex = 0;

            foreach (var profile in account.Profiles)
            {
                var button = BuildProfileButton(profile, avatarSize, initialFontSize, nameFontSize);
                _profileButtons.Add(button);
                ProfilesPanel.Children.Add(button);
                if (first == null) first = button;
                if (profile.ProfileIndex == account.ActiveProfileIndex)
                {
                    first = button;
                    focusIndex = buttonIndex;
                }
                buttonIndex++;
            }

            StatusText.Text = account.Profiles.Count == 0
                ? "No profiles found on this account."
                : "Each profile has its own addons, library and watch progress.";
            if (_profileButtons.Count > 0)
            {
                int targetIndex = Math.Max(0, Math.Min(_profileButtons.Count - 1, focusIndex));
                var target = _profileButtons[targetIndex];
                // Profiles may refresh asynchronously after this method clears the panel.
                // Defer focus until the new buttons are laid out so controller focus is not lost.
                // Loaded-focus covers the case where the deferred dispatch ran before layout.
                target.Loaded -= TargetProfileButton_Loaded;
                target.Loaded += TargetProfileButton_Loaded;
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    try { target.Focus(FocusState.Keyboard); } catch { }
                });
            }
        }

        private Button BuildProfileButton(NuvioProfile profile, double avatarSize, double initialFontSize, double nameFontSize)
        {
            var avatarGrid = new Grid { Width = avatarSize, Height = avatarSize };
            BitmapImage cachedAvatar = null;
            if (!string.IsNullOrWhiteSpace(profile.AvatarUrl))
                AvatarCache.TryGetValue(profile.AvatarUrl, out cachedAvatar);

            if (cachedAvatar == null)
            {
                // Only build the fallback initials circle when the real avatar
                // isn't available yet; preloaded/profiles with avatars skip the
                // coloured-initial flash entirely.
                avatarGrid.Children.Add(new Ellipse
                {
                    Width = avatarSize,
                    Height = avatarSize,
                    Fill = new SolidColorBrush(ParseColor(profile.AvatarColorHex))
                });
                avatarGrid.Children.Add(new TextBlock
                {
                    Text = profile.Initial,
                    Foreground = new SolidColorBrush(Colors.White),
                    FontSize = initialFontSize,
                    FontWeight = Windows.UI.Text.FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            if (cachedAvatar != null)
            {
                avatarGrid.Children.Add(new Ellipse
                {
                    Width = avatarSize,
                    Height = avatarSize,
                    Fill = new ImageBrush
                    {
                        ImageSource = cachedAvatar,
                        Stretch = Stretch.UniformToFill
                    }
                });
            }

            var content = new StackPanel { Spacing = 8, Width = avatarSize + 20 };
            content.Children.Add(avatarGrid);
            content.Children.Add(new TextBlock
            {
                Text = profile.DisplayName,
                Foreground = new SolidColorBrush(Colors.White),
                FontSize = nameFontSize,
                FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            });
            if (profile.PinEnabled)
            {
                content.Children.Add(new TextBlock
                {
                    Text = "PIN locked",
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 0xB3, 0xB3, 0xB3)),
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
            }

            var button = new Button
            {
                Content = content,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8),
                Tag = profile
            };
            button.Click += ProfileButton_Click;
            return button;
        }

        private async void ProfileButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (!(sender is Button button) || !(button.Tag is NuvioProfile profile)) return;

            _busy = true;
            try
            {
                if (profile.PinEnabled && !await UnlockAsync(profile)) return;

                StatusText.Text = $"Loading {profile.DisplayName}'s addons...";
                await NuvioAccountService.Instance.SetActiveProfileAsync(profile.ProfileIndex);
                NuvioAccountService.Instance.ProfilePickedThisRun = true;
                MainShellPage.Current.NavigateSection("Home");
            }
            catch (Exception ex)
            {
                StatusText.Text = ex.Message;
            }
            finally
            {
                _busy = false;
            }
        }

        private async Task<bool> UnlockAsync(NuvioProfile profile)
        {
            var pinBox = new PasswordBox
            {
                Header = "PIN",
                MaxLength = 8
            };
            var dialog = new ContentDialog
            {
                Title = $"PIN for {profile.DisplayName}",
                Content = pinBox,
                PrimaryButtonText = "Unlock",
                CloseButtonText = "Cancel"
            };

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return false;

            try
            {
                var verify = await NuvioAccountService.Instance
                    .VerifyProfilePinAsync(profile.ProfileIndex, pinBox.Password);
                if (verify.Unlocked) return true;
                StatusText.Text = !string.IsNullOrEmpty(verify.Message)
                    ? verify.Message
                    : verify.RetryAfterSeconds > 0
                        ? $"Too many tries. Wait {verify.RetryAfterSeconds}s."
                        : "Wrong PIN.";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Could not check the PIN: " + ex.Message;
            }
            return false;
        }

        private static Color ParseColor(string hex)
        {
            if (!string.IsNullOrWhiteSpace(hex))
            {
                string value = hex.Trim().TrimStart('#');
                try
                {
                    if (value.Length == 6)
                    {
                        return Color.FromArgb(255,
                            Convert.ToByte(value.Substring(0, 2), 16),
                            Convert.ToByte(value.Substring(2, 2), 16),
                            Convert.ToByte(value.Substring(4, 2), 16));
                    }
                    if (value.Length == 3)
                    {
                        return Color.FromArgb(255,
                            Convert.ToByte(new string(value[0], 2), 16),
                            Convert.ToByte(new string(value[1], 2), 16),
                            Convert.ToByte(new string(value[2], 2), 16));
                    }
                }
                catch { }
            }
            return Color.FromArgb(255, 0x2F, 0x6F, 0xED);
        }
    }
}
