using System;
using NuvioXbox.Helpers;
using NuvioXbox.Services;
using NuvioXbox.Views;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox
{
    sealed partial class App : Application
    {
        private bool _showingCrashDialog;

        public App()
        {
            InitializeComponent();
            RequiresPointerMode = ApplicationRequiresPointerMode.WhenRequested;
            FocusVisualKind = FocusVisualKind.Reveal;
            ElementSoundPlayer.State = ElementSoundPlayerState.On;
            Suspending += OnSuspending;
            UnhandledException += OnUnhandledException;
        }

        private async void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            if (_showingCrashDialog) return;
            _showingCrashDialog = true;
            try
            {
                string msg = e.Exception?.ToString() ?? e.Message ?? "Unknown error";
                if (msg.Length > 900) msg = msg.Substring(0, 900) + "...";
                await new MessageDialog(msg, "Unexpected Error").ShowAsync();
            }
            catch
            {
            }
            finally
            {
                _showingCrashDialog = false;
            }
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            await SettingsService.Instance.InitializeAsync();
            NuvioAccountService.Instance.Initialize();
            await SettingsService.Instance.SwitchProfileAsync(NuvioAccountService.Instance.ActiveProfileIndex);
            ThemeService.ApplyTheme(SettingsService.Instance.Settings.Theme, SettingsService.Instance.Settings.AmoledMode);
            XboxInputHelper.ConfigureXboxSafeWindow();

            Frame rootFrame = Window.Current.Content as Frame;
            if (rootFrame == null)
            {
                rootFrame = new Frame();
                rootFrame.NavigationFailed += OnNavigationFailed;
                Window.Current.Content = rootFrame;
            }

            if (e.PrelaunchActivated == false)
            {
                if (rootFrame.Content == null)
                {
                    rootFrame.Navigate(typeof(MainShellPage), e.Arguments);
                }
                Window.Current.Activate();
            }
        }

        void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            throw new Exception("Failed to load Page " + e.SourcePageType.FullName);
        }

        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                await SettingsService.Instance.FlushOnSuspendAsync();
            }
            catch
            {
            }
            finally
            {
                deferral.Complete();
            }
        }
    }
}
