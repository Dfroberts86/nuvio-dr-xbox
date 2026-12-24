using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NuvioXbox.Helpers;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed partial class HomePage : Page
    {
        private MetaPreview _heroItem;
        private bool _hasLoadedOnce;
        private bool _isActive;
        private bool _needsReload;
        private int _loadGeneration;
        private string _focusedCwKey;
        private string _focusedCatalogId;

        private static string CwKey(WatchProgressItem item)
            => item == null ? null : $"{item.ContentId}|{item.VideoId}";

        private string CaptureFocusedCwKey()
        {
            try
            {
                var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as FrameworkElement;
                return CwKey(focused?.DataContext as WatchProgressItem);
            }
            catch { return null; }
        }

        private void CaptureFocusedKeys()
        {
            try
            {
                var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as FrameworkElement;
                if (focused?.DataContext is WatchProgressItem cw) _focusedCwKey = CwKey(cw);
                else if (focused?.DataContext is MetaPreview mp) _focusedCatalogId = mp.Id;
            }
            catch { }
        }

        public HomePage()
        {
            InitializeComponent();
            SettingsService.Instance.AddonsChanged += OnAddonsChanged;
            SettingsService.Instance.ProgressChanged += OnProgressChanged;
            SettingsService.Instance.LibraryChanged += OnLibraryChanged;
        }

        private async void OnAddonsChanged(object sender, EventArgs e)
        {
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                {
                    if (_isActive)
                    {
                        _needsReload = false;
                        await LoadHomeAsync(true);
                    }
                    else
                    {
                        _needsReload = true;
                    }
                });
            }
            catch
            {
                // Ignore dispatcher failures if window is closing.
            }
        }

        private async void OnProgressChanged(object sender, EventArgs e)
        {
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, RefreshContinueWatching);
            }
            catch
            {
                // Ignore dispatcher failures if window is closing.
            }
        }

        private async void OnLibraryChanged(object sender, EventArgs e)
        {
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, RefreshLibraryBadges);
            }
            catch
            {
            }
        }

        private void RefreshLibraryBadges()
        {
            if (CatalogRowsControl.ItemsSource is IEnumerable<CatalogRow> rows)
            {
                foreach (var row in rows)
                    foreach (var item in row.Items)
                        item.RefreshLibraryBadge();
            }
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _isActive = true;
            Services.P2PDiagnostics.Log(
                $"[home] navigatedTo mode={e.NavigationMode} hasLoaded={_hasLoadedOnce} needsReload={_needsReload}");
            RefreshContinueWatching();
            Services.P2PDiagnostics.Log("[home] cw refreshed");
            if (!_hasLoadedOnce || _needsReload)
            {
                bool force = _needsReload;
                _hasLoadedOnce = true;
                _needsReload = false;
                Services.P2PDiagnostics.Log($"[home] LoadHomeAsync start force={force}");
                await LoadHomeAsync(force);
                Services.P2PDiagnostics.Log("[home] LoadHomeAsync done");
            }
            // Only restore the previously focused item when returning via Back;
            // sidebar/section navigation keeps the default hero focus.
            bool restored = e.NavigationMode == NavigationMode.Back && RestoreHomeFocus();
            Services.P2PDiagnostics.Log($"[home] restoreFocus restored={restored}");
            if (!restored)
            {
                HeroPlayButton.Focus(FocusState.Programmatic);
            }
        }

        private bool RestoreHomeFocus()
        {
            if (!string.IsNullOrWhiteSpace(_focusedCwKey) && RestoreCwFocus(_focusedCwKey))
                return true;
            if (!string.IsNullOrWhiteSpace(_focusedCatalogId) && RestoreCatalogFocus(_focusedCatalogId))
                return true;
            return false;
        }

        private bool RestoreCwFocus(string key)
        {
            return FocusListItemByKey(ContinueWatchingList, key, item => CwKey(item as WatchProgressItem) == key);
        }

        private bool FocusListItemByKey(ListView list, string key, Func<object, bool> matches)
        {
            if (list?.ItemsSource == null || string.IsNullOrWhiteSpace(key)) return false;
            object target = null;
            foreach (var item in (System.Collections.IEnumerable)list.ItemsSource)
            {
                if (matches(item)) { target = item; break; }
            }
            if (target == null) return false;
            list.ScrollIntoView(target);
            var container = list.ContainerFromItem(target) as Control;
            if (container != null)
            {
                container.Focus(FocusState.Programmatic);
                return true;
            }
            // Virtualized item wasn't realized yet; retry once after scroll/layout,
            // but only if the user hasn't deliberately moved focus elsewhere meanwhile.
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                try
                {
                    Services.P2PDiagnostics.Log("[home] deferred focus retry start");
                    var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
                    bool focusStillInitial = focused == null
                        || focused == HeroPlayButton
                        || IsDescendantOf(focused, list);
                    if (!focusStillInitial) return;
                    list.ScrollIntoView(target);
                    (list.ContainerFromItem(target) as Control)?.Focus(FocusState.Programmatic);
                }
                catch { }
            });
            return true;
        }

        private static bool IsDescendantOf(DependencyObject child, DependencyObject parent)
        {
            while (child != null)
            {
                if (child == parent) return true;
                child = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(child);
            }
            return false;
        }

        private bool RestoreCatalogFocus(string itemId)
        {
            var listViews = new List<ListView>();
            CollectListViews(CatalogRowsControl, listViews);
            foreach (var lv in listViews)
            {
                if (FocusListItemByKey(lv, itemId, item => (item as MetaPreview)?.Id == itemId))
                    return true;
            }
            return false;
        }

        private static void CollectListViews(DependencyObject root, List<ListView> results)
        {
            if (root == null) return;
            if (root is ListView lv) results.Add(lv);
            int count = Windows.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
                CollectListViews(Windows.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i), results);
        }


        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            CaptureFocusedKeys();
            _isActive = false;
            base.OnNavigatedFrom(e);
        }

        private void RefreshContinueWatching()
        {
            // Only restore if focus was actually on a CW card when the list was
            // replaced; never steal focus from elsewhere on a background refresh.
            string focusedKey = CaptureFocusedCwKey();
            var items = SettingsService.Instance.GetContinueWatching();
            if (items.Count > 0)
            {
                ContinueWatchingList.ItemsSource = items;
                ContinueWatchingSection.Visibility = Visibility.Visible;
                // Keep focus on the same card even if progress moved it (e.g. to the
                // front after autoplay) and the row was replaced underneath focus.
                if (!string.IsNullOrWhiteSpace(focusedKey))
                    RestoreCwFocus(focusedKey);
            }
            else
            {
                ContinueWatchingSection.Visibility = Visibility.Collapsed;
            }
        }

        private async Task LoadHomeAsync(bool forceRefresh)
        {
            int gen = ++_loadGeneration;
            LoadingPanel.Visibility = Visibility.Visible;
            try
            {
                var addons = await AddonService.Instance.GetInstalledAddonsAsync(forceRefresh);
                if (gen != _loadGeneration) return;

                var catalogTasks = new List<Task<CatalogRow>>();

                foreach (var addon in addons.Where(a => a.Enabled))
                {
                    var homeCatalogs = addon.Catalogs
                .Where(c => c.IsHomeRequestEligible())
                        .Take(4);

                    foreach (var cat in homeCatalogs)
                    {
                        catalogTasks.Add(FetchCatalogSafeAsync(addon, cat));
                    }
                }

                // If none of the enabled addons provide catalogs (e.g. only stream addons like Torrentio),
                // automatically fall back to Cinemeta so Home always has Movies & Series catalogs.
                if (catalogTasks.Count == 0)
                {
                    var fallback = await AddonService.Instance.GetFallbackCatalogAddonAsync();
                    if (fallback != null)
                    {
                foreach (var cat in fallback.Catalogs.Where(c => c.IsHomeRequestEligible()).Take(4))
                        {
                            catalogTasks.Add(FetchCatalogSafeAsync(fallback, cat));
                        }
                    }
                }

                var rows = (await Task.WhenAll(catalogTasks))
                    .Where(r => r != null && r.Items != null && r.Items.Count > 0)
                    .ToList();

                if (rows.Count == 0)
                {
                    var fallback = await AddonService.Instance.GetFallbackCatalogAddonAsync();
                    if (fallback != null)
                    {
                        var fbTasks = fallback.Catalogs
                .Where(c => c.IsHomeRequestEligible())
                            .Take(4)
                            .Select(cat => FetchCatalogSafeAsync(fallback, cat));
                        rows = (await Task.WhenAll(fbTasks))
                            .Where(r => r != null && r.Items != null && r.Items.Count > 0)
                            .ToList();
                    }
                }

                if (gen != _loadGeneration) return;

                CatalogRowsControl.ItemsSource = rows;

                var heroCandidate = rows.SelectMany(r => r.Items)
                    .FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.Background) || !string.IsNullOrWhiteSpace(i.Poster));

                if (heroCandidate != null)
                {
                    SetHero(heroCandidate);
                }
            }
            catch (Exception ex)
            {
                if (gen == _loadGeneration)
                {
                    HeroDescriptionText.Text = $"Could not load catalogs: {ex.Message}";
                }
            }
            finally
            {
                if (gen == _loadGeneration)
                {
                    LoadingPanel.Visibility = Visibility.Collapsed;
                }
            }
        }

        private static async Task<CatalogRow> FetchCatalogSafeAsync(Addon addon, AddonCatalogDescriptor cat)
        {
            try
            {
                return await AddonService.Instance.GetCatalogAsync(addon, cat);
            }
            catch
            {
                return null;
            }
        }

        private void SetHero(MetaPreview item)
        {
            _heroItem = item;
            HeroTitleText.Text = string.IsNullOrWhiteSpace(item.Name) ? "Featured" : item.Name;
            HeroDescriptionText.Text = string.IsNullOrWhiteSpace(item.Description) ? "Ready to stream from your Stremio addons." : item.Description;

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(item.ReleaseInfo)) parts.Add(item.ReleaseInfo);
            if (!string.IsNullOrWhiteSpace(item.ImdbRating)) parts.Add($"★ {item.ImdbRating}");
            if (!string.IsNullOrWhiteSpace(item.DisplayGenres)) parts.Add(item.DisplayGenres);
            string fallbackType = string.IsNullOrWhiteSpace(item.Type) ? "FEATURED" : item.Type.ToUpperInvariant();
            HeroMetaLine.Text = parts.Count > 0 ? string.Join("  •  ", parts) : fallbackType;

            string safeImgUrl = ImageUrlHelper.SanitizeHttpUrl(item.DisplayBackdrop);
            if (safeImgUrl != null && Uri.TryCreate(safeImgUrl, UriKind.Absolute, out var uri))
            {
                HeroBackdropImage.Source = new BitmapImage
                {
                    DecodePixelType = DecodePixelType.Physical,
                    DecodePixelWidth = 1920,
                    UriSource = uri
                };
            }
            else
            {
                HeroBackdropImage.Source = null;
            }
        }

        private void HeroPlayButton_Click(object sender, RoutedEventArgs e)
        {
            if (_heroItem == null) return;
            MainShellPage.Current.NavigateToDetail(new DetailNavigationArgs
            {
                Id = _heroItem.Id,
                Type = _heroItem.Type,
                AddonBaseUrl = _heroItem.AddonBaseUrl,
                Preview = _heroItem
            });
        }

        private void HeroDetailsButton_Click(object sender, RoutedEventArgs e)
        {
            HeroPlayButton_Click(sender, e);
        }

        private async void RefreshHomeButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadHomeAsync(true);
        }

        private void CatalogItem_Click(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is MetaPreview item)
            {
                MainShellPage.Current.NavigateToDetail(new DetailNavigationArgs
                {
                    Id = item.Id,
                    Type = item.Type,
                    AddonBaseUrl = item.AddonBaseUrl,
                    Preview = item
                });
            }
        }

        private void ContinueWatchingList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is WatchProgressItem item)
            {
                MainShellPage.Current.NavigateToDetail(new DetailNavigationArgs
                {
                    Id = item.ContentId,
                    Type = item.ContentType
                });
            }
        }

        private void ContinueWatchingCard_ContextRequested(UIElement sender, Windows.UI.Xaml.Input.ContextRequestedEventArgs args)
        {
            if (sender is FrameworkElement fe && fe.DataContext is WatchProgressItem item)
            {
                ShowContinueWatchingMenu(fe, item);
                args.Handled = true;
            }
        }

        private void ContinueWatchingList_KeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.GamepadMenu || e.Key == Windows.System.VirtualKey.Application)
            {
                var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as FrameworkElement;
                if (focused?.DataContext is WatchProgressItem item)
                {
                    ShowContinueWatchingMenu(focused, item);
                    e.Handled = true;
                }
            }
        }

        private void ShowContinueWatchingMenu(FrameworkElement anchor, WatchProgressItem item)
        {
            var flyout = new MenuFlyout();

            var resumeItem = new MenuFlyoutItem { Text = "▶  Resume" };
            resumeItem.Click += (s, ev) =>
            {
                MainShellPage.Current.NavigateToDetail(new DetailNavigationArgs
                {
                    Id = item.ContentId,
                    Type = item.ContentType
                });
            };
            flyout.Items.Add(resumeItem);

            var restartItem = new MenuFlyoutItem { Text = "↺  Restart from Beginning" };
            restartItem.Click += async (s, ev) =>
            {
                await SettingsService.Instance.ResetWatchProgressAsync(item.ContentId, item.VideoId);
                MainShellPage.Current.NavigateToDetail(new DetailNavigationArgs
                {
                    Id = item.ContentId,
                    Type = item.ContentType
                });
            };
            flyout.Items.Add(restartItem);

            var markWatchedItem = new MenuFlyoutItem { Text = "✓  Mark as Watched" };
            markWatchedItem.Click += async (s, ev) =>
            {
                await SettingsService.Instance.MarkWatchProgressCompletedAsync(item.ContentId, item.VideoId);
            };
            flyout.Items.Add(markWatchedItem);

            var removeItem = new MenuFlyoutItem { Text = "✕  Remove from Continue Watching" };
            removeItem.Click += async (s, ev) =>
            {
                await SettingsService.Instance.RemoveWatchProgressAsync(item.ContentId, item.VideoId);
            };
            flyout.Items.Add(removeItem);

            flyout.ShowAt(anchor);
        }
    }
}
