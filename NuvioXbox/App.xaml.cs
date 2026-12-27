using System;
using System.Threading.Tasks;
using NuvioXbox.Helpers;
using NuvioXbox.Services;
using NuvioXbox.Views;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Core;
using Windows.System;
using Windows.UI.Core;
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
            Resuming += OnResuming;
            UnhandledException += OnUnhandledException;
            RegisterDiagnosticHooks();
            LogSessionStart();
        }

        private void RegisterDiagnosticHooks()
        {
            try { AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException; } catch { }
            try { TaskScheduler.UnobservedTaskException += OnUnobservedTaskException; } catch { }
            try { CoreApplication.UnhandledErrorDetected += OnCoreUnhandledErrorDetected; } catch { }
            try
            {
                CoreApplication.Exiting += (s, e) =>
                {
                    P2PDiagnostics.Log("[life] CoreApplication.Exiting");
                    P2PDiagnostics.LogMemory("[life] exiting");
                };
            }
            catch { }

            try
            {
                MemoryManager.AppMemoryUsageIncreased += (s, e) => P2PDiagnostics.LogMemory("[mem] increased");
                MemoryManager.AppMemoryUsageLimitChanging += OnAppMemoryUsageLimitChanging;
            }
            catch { }
        }

        private void LogSessionStart()
        {
            try
            {
                string version = "?";
                try
                {
                    var v = Package.Current.Id.Version;
                    version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
                }
                catch { }

                string family = "?";
                try { family = Windows.System.Profile.AnalyticsInfo.VersionInfo.DeviceFamily; } catch { }

                P2PDiagnostics.Log($"[diag] session start version={version} deviceFamily={family} time={DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}");
                P2PDiagnostics.LogMemory("[diag] session start");
            }
            catch
            {
            }
        }

        private void OnAppMemoryUsageLimitChanging(object sender, AppMemoryUsageLimitChangingEventArgs e)
        {
            P2PDiagnostics.Log($"[mem] limit changing old={e.OldLimit / (1024 * 1024)}MB new={e.NewLimit / (1024 * 1024)}MB");
            P2PDiagnostics.LogMemory("[mem] limit changing");

            if (e.NewLimit < e.OldLimit)
            {
                // Going to the background on Xbox drops the cap toward 128 MB with a
                // ~2 s grace period. Release cached Home visuals + tile cache and GC.
                P2PDiagnostics.Log("[mem] background limit drop -> release request");
                try
                {
                    var dispatcher = Windows.ApplicationModel.Core.CoreApplication.MainView?.CoreWindow?.Dispatcher;
                    if (dispatcher != null)
                    {
                        _ = dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.High,
                            () => ReleaseMemoryForBackground("limit-drop"));
                    }
                    else
                    {
                        P2PDiagnostics.ForceFullCollect("[mem] background-gc (no dispatcher)");
                    }
                }
                catch (Exception ex)
                {
                    P2PDiagnostics.LogException("[mem] background release dispatch failed", ex);
                    P2PDiagnostics.ForceFullCollect("[mem] background-gc (dispatch failed)");
                }
            }
        }

        private static void ReleaseMemoryForBackground(string reason)
        {
            try
            {
                P2PDiagnostics.Log($"[mem] release for background ({reason})");
                P2PDiagnostics.LogMemory($"[mem] pre-release {reason}");
                try { HomePage.Instance?.ReleaseVisualsForBackground(); } catch { }
                try { Helpers.SafeImageSourceConverter.ClearCache(); } catch { }
                P2PDiagnostics.ForceFullCollect($"[mem] background-gc {reason}");
                P2PDiagnostics.LogMemory($"[mem] post-release {reason}");
            }
            catch (Exception ex)
            {
                P2PDiagnostics.LogException("[mem] background release failed", ex);
            }
        }

        private void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
        {
            try
            {
                string detail = "?";
                try { detail = e.ExceptionObject?.ToString() ?? "(null)"; } catch { }
                if (detail.Length > 4000) detail = detail.Substring(0, 4000) + "...";
                P2PDiagnostics.Log($"[crash] AppDomain.UnhandledException terminating={e.IsTerminating} {detail}");
                P2PDiagnostics.LogMemory("[crash] AppDomain.UnhandledException");
            }
            catch
            {
            }
        }

        private void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            try
            {
                P2PDiagnostics.LogException("[crash] TaskScheduler.UnobservedTaskException", e.Exception);
                e.SetObserved();
            }
            catch
            {
            }
        }

        private void OnCoreUnhandledErrorDetected(object sender, UnhandledErrorDetectedEventArgs e)
        {
            try
            {
                if (e?.UnhandledError == null || e.UnhandledError.Handled) return;

                // Propagate wraps the WinRT error in a language-specific exception and
                // marks it handled. Log it, then let the app continue: if the Xbox close
                // still happens afterwards, the fault is not a managed async-handler error.
                try
                {
                    e.UnhandledError.Propagate();
                    P2PDiagnostics.Log("[crash] CoreApplication.UnhandledErrorDetected (handled, no exception surfaced)");
                }
                catch (Exception ex)
                {
                    P2PDiagnostics.LogException("[crash] CoreApplication.UnhandledErrorDetected (handled)", ex);
                    P2PDiagnostics.LogMemory("[crash] CoreApplication.UnhandledErrorDetected");
                }
            }
            catch (Exception ex)
            {
                P2PDiagnostics.LogException("[crash] UnhandledErrorDetected handler failed", ex);
            }
        }

        private async void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            try
            {
                P2PDiagnostics.Log($"[crash] Application.UnhandledException handled_before={e.Handled} msg={e.Message}");
                if (e.Exception != null)
                    P2PDiagnostics.LogException("[crash] Application.UnhandledException", e.Exception);
                P2PDiagnostics.LogMemory("[crash] Application.UnhandledException");
            }
            catch
            {
            }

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
            DiagFlags.Load();
            P2PDiagnostics.Log("[diag] flags " + DiagFlags.Describe());
            if (DiagFlags.LogAllImageEvents) P2PDiagnostics.VerboseImageLog = true;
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

            try
            {
                Window.Current.VisibilityChanged += (s, args) =>
                    P2PDiagnostics.Log($"[life] window visibility={args.Visible}");
                Window.Current.Closed += (s, args) =>
                {
                    P2PDiagnostics.Log("[life] window closed");
                    P2PDiagnostics.LogMemory("[life] window closed");
                };
            }
            catch { }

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
            P2PDiagnostics.Log($"[crash] NavigationFailed {e.SourcePageType?.FullName} {e.Exception}");
            throw new Exception("Failed to load Page " + e.SourcePageType.FullName);
        }

        private void OnResuming(object sender, object e)
        {
            P2PDiagnostics.Log("[life] resumed");
            P2PDiagnostics.LogMemory("[life] resumed");
            try { HomePage.Instance?.RehydrateAfterBackground(); } catch (Exception ex) { P2PDiagnostics.LogException("[life] resume rehydrate failed", ex); }
            P2PDiagnostics.LogMemory("[life] resumed done");
        }

        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            P2PDiagnostics.Log($"[life] suspending deadline={e.SuspendingOperation.Deadline:HH:mm:ss.fff}");
            P2PDiagnostics.LogMemory("[life] suspending");
            var deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                await SettingsService.Instance.FlushOnSuspendAsync();
                ReleaseMemoryForBackground("suspending");
            }
            catch
            {
            }
            finally
            {
                P2PDiagnostics.Log("[life] suspend deferral complete");
                deferral.Complete();
            }
        }
    }
}
