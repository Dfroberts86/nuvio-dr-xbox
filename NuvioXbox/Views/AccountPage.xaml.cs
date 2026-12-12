using System;
using System.Threading;
using System.Threading.Tasks;
using NuvioXbox.Services;
using QRCoder;
using Windows.Storage.Streams;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed partial class AccountPage : Page
    {
        private CancellationTokenSource _pollCancellation;

        public AccountPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            RefreshUi();
            if (!NuvioAccountService.Instance.IsSignedIn)
            {
                var ignored = StartQrSignInAsync();
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _pollCancellation?.Cancel();
            base.OnNavigatedFrom(e);
        }

        private void RefreshUi()
        {
            var account = NuvioAccountService.Instance;
            bool signedIn = account.IsSignedIn;
            SignedInPanel.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
            SignInPanel.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
            EmailPanel.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;

            if (signedIn)
            {
                SignedInText.Text = string.IsNullOrEmpty(account.Email)
                    ? "Signed in to Nuvio"
                    : $"Signed in as {account.Email}";
                var profile = account.ActiveProfile;
                ActiveProfileText.Text = profile != null
                    ? $"Active profile: {profile.DisplayName}. Addons sync per profile."
                    : "Addons sync per profile.";
                SwitchProfileButton.Visibility = account.Profiles.Count > 1
                    ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private async Task StartQrSignInAsync()
        {
            _pollCancellation?.Cancel();
            _pollCancellation = new CancellationTokenSource();
            var token = _pollCancellation.Token;

            RetryButton.Visibility = Visibility.Collapsed;
            StatusText.Text = "Starting sign-in...";
            CodeText.Text = string.Empty;
            LinkText.Text = string.Empty;

            try
            {
                var info = await NuvioAccountService.Instance.StartDeviceLoginAsync();
                string qrTarget = !string.IsNullOrEmpty(info.VerificationUrl)
                    ? info.VerificationUrl
                    : info.LinkUrl;
                await ShowQrAsync(qrTarget);
                LinkText.Text = info.LinkUrl;
                CodeText.Text = info.UserCode;
                StatusText.Text = "Waiting for approval on your phone...";

                await NuvioAccountService.Instance.WaitForDeviceLoginAsync(token);
                await OnSignedInAsync();
            }
            catch (OperationCanceledException)
            {
                // Navigated away.
            }
            catch (Exception ex)
            {
                StatusText.Text = ex.Message;
                RetryButton.Visibility = Visibility.Visible;
            }
        }

        private async Task ShowQrAsync(string url)
        {
            byte[] pngBytes = PngByteQRCodeHelper.GetQRCode(
                url, QRCodeGenerator.ECCLevel.M, 12);
            var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(pngBytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            QrImage.Source = bitmap;
        }

        private async Task OnSignedInAsync()
        {
            RefreshUi();
            var account = NuvioAccountService.Instance;
            if (account.Profiles.Count > 1)
            {
                MainShellPage.Current.NavigateToProfilePicker();
            }
            else
            {
                await new MessageDialog(
                    "Signed in. Your profile addons have synced to this Xbox.",
                    "Nuvio Account").ShowAsync();
                MainShellPage.Current.NavigateSection("Home");
            }
        }

        private void Retry_Click(object sender, RoutedEventArgs e)
        {
            var ignored = StartQrSignInAsync();
        }

        private async void EmailSignIn_Click(object sender, RoutedEventArgs e)
        {
            EmailSignInButton.IsEnabled = false;
            try
            {
                await NuvioAccountService.Instance.SignInWithEmailAsync(
                    EmailBox.Text, PasswordBox.Password);
                _pollCancellation?.Cancel();
                await OnSignedInAsync();
            }
            catch (Exception ex)
            {
                await new MessageDialog(ex.Message, "Sign-in failed").ShowAsync();
            }
            finally
            {
                EmailSignInButton.IsEnabled = true;
            }
        }

        private void SwitchProfile_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current.NavigateToProfilePicker();
        }

        private async void SignOut_Click(object sender, RoutedEventArgs e)
        {
            await NuvioAccountService.Instance.SignOutAsync();
            RefreshUi();
            var ignored = StartQrSignInAsync();
        }
    }
}
