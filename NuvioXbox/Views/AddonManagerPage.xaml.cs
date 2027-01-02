using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NuvioXbox.Models;
using NuvioXbox.Services;
using QRCoder;
using Windows.Storage.Streams;
using Windows.System.Display;
using Windows.UI.Core;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed class AddonListItem
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public string Description { get; set; }
        public string BaseUrl { get; set; }
        public bool Enabled { get; set; }
    }

    public sealed partial class AddonManagerPage : Page
    {
        private bool _suppressToggles;
        private bool _loading;
        private bool _reloadPending;
        private bool _pendingForceRefresh;
        private bool _isActive;
        private DisplayRequest _displayRequest;
        private bool _displayRequestActive;

        public AddonManagerPage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
          try
          {
            base.OnNavigatedTo(e);
            _isActive = true;
            SettingsService.Instance.AddonsChanged += OnAddonsChanged;
            RemoteManagerService.Instance.PhoneConnected += OnPhoneConnected;
            Application.Current.Resuming += OnAppResuming;
            SetAddonDisplayRequest(true);
            await LoadAddonsAsync(false);
            await StartPhoneManagerAsync();
            if (!FocusAddonRowControl(0, "AddonEnabledToggle"))
            {
                AddonUrlBox.Focus(FocusState.Programmatic);
            }
          }
          catch (Exception ex) { P2PDiagnostics.LogException("[addons] OnNavigatedTo", ex); }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _isActive = false;
            Application.Current.Resuming -= OnAppResuming;
            SettingsService.Instance.AddonsChanged -= OnAddonsChanged;
            RemoteManagerService.Instance.PhoneConnected -= OnPhoneConnected;
            RemoteManagerService.Instance.Stop();
            SetAddonDisplayRequest(false);
        }

        private void SetAddonDisplayRequest(bool active)
        {
            try
            {
                if (active && !_displayRequestActive)
                {
                    if (_displayRequest == null) _displayRequest = new DisplayRequest();
                    _displayRequest.RequestActive();
                    _displayRequestActive = true;
                }
                else if (!active && _displayRequestActive)
                {
                    _displayRequest?.RequestRelease();
                    _displayRequestActive = false;
                }
            }
            catch { }
        }

        private async void OnAppResuming(object sender, object e)
        {
          try
          {
            if (!_isActive) return;
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                if (!_isActive) return;
                try { P2PDiagnostics.Log("[remote] app resumed; restarting listener"); } catch { }
                RemoteManagerService.Instance.Stop();
                await StartPhoneManagerAsync();
            });
          }
          catch (Exception ex) { P2PDiagnostics.LogException("[addons] OnAppResuming", ex); }
        }

        private async void OnAddonsChanged(object sender, EventArgs e)
        {
          try
          {
            // Fires for changes made here and from the phone; refresh the list.
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                await LoadAddonsAsync(false);
            });
          }
          catch (Exception ex) { P2PDiagnostics.LogException("[addons] OnAddonsChanged", ex); }
        }

        private async void OnPhoneConnected(object sender, EventArgs e)
        {
          try
          {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                QrStatusText.Text = "Phone connected. Changes apply right away.";
            });
          }
          catch (Exception ex) { P2PDiagnostics.LogException("[addons] OnPhoneConnected", ex); }
        }

        private async Task StartPhoneManagerAsync()
        {
            try
            {
                string url = await RemoteManagerService.Instance.StartAsync();
                if (url == null)
                {
                    try { P2PDiagnostics.Log("[remote] start failed: no LAN IP or no free port 8713-8717"); } catch { }
                    QrStatusText.Text = "Could not start the phone manager. Check the Xbox network connection.";
                    return;
                }

                QrUrlText.Text = url;
                QrStatusText.Text = "Waiting for your phone...";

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
            catch
            {
                QrStatusText.Text = "Could not start the phone manager. Check the Xbox network connection.";
            }
        }

        private async Task LoadAddonsAsync(bool forceRefresh)
        {
            if (_loading)
            {
                _reloadPending = true;
                _pendingForceRefresh |= forceRefresh;
                return;
            }

            string focusedUrl = null;
            string focusedControlName = null;
            try
            {
                if (Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() is FrameworkElement fe &&
                    fe.DataContext is AddonListItem focusedItem)
                {
                    focusedUrl = focusedItem.BaseUrl;
                    focusedControlName = fe.Name;
                }
            }
            catch
            {
            }

            _loading = true;
            _suppressToggles = true;
            try
            {
                var manifestErrors = new ConcurrentDictionary<string, string>();
                var manifests = await AddonService.Instance.GetInstalledAddonsAsync(forceRefresh, manifestErrors);
                var items = new List<AddonListItem>();

                foreach (var cfg in SettingsService.Instance.Addons)
                {
                    var m = manifests.FirstOrDefault(x => string.Equals(x.BaseUrl, cfg.Url, StringComparison.OrdinalIgnoreCase));
                    string loadError = null;
                    if (m == null)
                    {
                        manifestErrors.TryGetValue(cfg.Url, out loadError);
                    }
                    items.Add(new AddonListItem
                    {
                        Name = m?.Name ?? "Unavailable Addon",
                        Version = m != null ? $"v{m.Version}" : string.Empty,
                        Description = m?.Description ?? (string.IsNullOrWhiteSpace(loadError)
                            ? "Could not fetch manifest. Check URL or connection."
                            : $"Could not fetch manifest: {loadError}"),
                        BaseUrl = cfg.Url,
                        Enabled = cfg.Enabled
                    });
                }

                AddonsList.ItemsSource = items;

                if (!string.IsNullOrWhiteSpace(focusedUrl))
                {
                    int targetIdx = items.FindIndex(x => string.Equals(x.BaseUrl, focusedUrl, StringComparison.OrdinalIgnoreCase));
                    if (targetIdx >= 0)
                    {
                        await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                        {
                            var container = AddonsList.ContainerFromIndex(targetIdx);
                            Control targetControl = !string.IsNullOrWhiteSpace(focusedControlName)
                                ? FindDescendantByName(container, focusedControlName) as Control
                                : null;
                            if (targetControl == null)
                            {
                                targetControl = FindDescendantByName(container, "AddonEnabledToggle") as Control;
                            }
                            targetControl?.Focus(FocusState.Programmatic);
                        });
                    }
                }
            }
            finally
            {
                _suppressToggles = false;
                _loading = false;
            }

            if (_reloadPending)
            {
                bool nextForce = _pendingForceRefresh;
                _reloadPending = false;
                _pendingForceRefresh = false;
                await LoadAddonsAsync(nextForce);
            }
        }

        private async void InstallButton_Click(object sender, RoutedEventArgs e)
        {
            string raw = AddonUrlBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(raw)) return;

            InstallButton.IsEnabled = false;
            try
            {
                string canonical = SettingsService.CanonicalizeAddonUrl(raw);
                var manifest = await AddonService.Instance.FetchManifestAsync(canonical, forceRefresh: true);
                if (manifest == null)
                {
                    var dlg = new MessageDialog("Could not fetch a valid Stremio manifest.json from that URL.", "Invalid Addon");
                    await dlg.ShowAsync();
                    return;
                }

                await SettingsService.Instance.AddAddonAsync(canonical);
                AddonUrlBox.Text = string.Empty;
                await LoadAddonsAsync(false);
            }
            finally
            {
                InstallButton.IsEnabled = true;
            }
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadAddonsAsync(true);
        }

        private async void AddonToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressToggles) return;
            if (sender is ToggleSwitch sw && sw.DataContext is AddonListItem item)
            {
                // Ignore spurious Toggled events fired while XAML realizes or binds the template.
                if (item.Enabled == sw.IsOn) return;
                item.Enabled = sw.IsOn;
                await SettingsService.Instance.SetAddonEnabledAsync(item.BaseUrl, sw.IsOn);
            }
        }

        private void TopBar_PreviewKeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Down || e.OriginalKey == Windows.System.VirtualKey.GamepadDPadDown)
            {
                if (FocusAddonRowControl(0, "AddonEnabledToggle"))
                {
                    e.Handled = true;
                }
            }
        }

        private void AddonsList_PreviewKeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            bool isDown = e.Key == Windows.System.VirtualKey.Down || e.OriginalKey == Windows.System.VirtualKey.GamepadDPadDown;
            bool isUp = e.Key == Windows.System.VirtualKey.Up || e.OriginalKey == Windows.System.VirtualKey.GamepadDPadUp;
            if (!isDown && !isUp) return;

            var items = AddonsList.ItemsSource as IList<AddonListItem>;
            if (items == null || items.Count == 0) return;

            var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as FrameworkElement;
            if (focused == null) return;

            var currentItem = focused.DataContext as AddonListItem;
            if (currentItem == null) return;

            int idx = items.IndexOf(currentItem);
            if (idx < 0) return;

            string controlName = !string.IsNullOrEmpty(focused.Name) ? focused.Name : "AddonEnabledToggle";
            if (isDown)
            {
                if (idx + 1 < items.Count && FocusAddonRowControl(idx + 1, controlName))
                {
                    e.Handled = true;
                }
            }
            else if (isUp)
            {
                if (idx > 0 && FocusAddonRowControl(idx - 1, controlName))
                {
                    e.Handled = true;
                }
                else if (idx == 0)
                {
                    AddonUrlBox.Focus(FocusState.Programmatic);
                    e.Handled = true;
                }
            }
        }

        private bool FocusAddonRowControl(int rowIndex, string controlName)
        {
            try
            {
                var container = AddonsList.ContainerFromIndex(rowIndex) as FrameworkElement;
                if (container == null) return false;

                var target = (FindDescendantByName(container, controlName) as Control)
                             ?? (FindDescendantByName(container, "AddonEnabledToggle") as Control);
                if (target == null) return false;

                container.StartBringIntoView();
                return target.Focus(FocusState.Programmatic);
            }
            catch
            {
                return false;
            }
        }

        private static DependencyObject FindDescendantByName(DependencyObject root, string name)
        {
            if (root == null || string.IsNullOrEmpty(name)) return null;
            int count = Windows.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = Windows.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement fe && fe.Name == name)
                    return fe;
                var match = FindDescendantByName(child, name);
                if (match != null) return match;
            }
            return null;
        }

        private async void MoveUp_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string url)
            {
                await SettingsService.Instance.MoveAddonAsync(url, -1);
                await LoadAddonsAsync(false);
            }
        }

        private async void MoveDown_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string url)
            {
                await SettingsService.Instance.MoveAddonAsync(url, 1);
                await LoadAddonsAsync(false);
            }
        }

        private async void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string url)
            {
                await SettingsService.Instance.RemoveAddonAsync(url);
                await LoadAddonsAsync(false);
            }
        }
    }
}
