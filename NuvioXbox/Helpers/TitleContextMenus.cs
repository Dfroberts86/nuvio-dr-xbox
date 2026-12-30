using System;
using System.Threading.Tasks;
using NuvioXbox.Models;
using NuvioXbox.Services;
using NuvioXbox.Views;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace NuvioXbox.Helpers
{
    public static class TitleContextMenus
    {
        public static bool IsContextMenuKey(VirtualKey key)
            => key == VirtualKey.GamepadMenu || key == VirtualKey.Application;

        private static bool IsSupportedTarget(object value)
            => value is MetaPreview || value is WatchProgressItem || value is SavedLibraryItem;

        public static bool TryResolveFocusedTarget(DependencyObject focused, out FrameworkElement anchor, out object target)
        {
            anchor = null;
            target = null;
            DependencyObject node = focused;
            while (node != null)
            {
                if (node is SelectorItem container)
                {
                    object item = null;
                    try
                    {
                        var itemsControl = ItemsControl.ItemsControlFromItemContainer(container);
                        if (itemsControl != null)
                        {
                            int index = itemsControl.IndexFromContainer(container);
                            if (index >= 0 && index < itemsControl.Items.Count)
                                item = itemsControl.Items[index];
                        }
                    }
                    catch { }
                    if (!IsSupportedTarget(item) && container is ContentControl cc && IsSupportedTarget(cc.Content))
                        item = cc.Content;
                    if (IsSupportedTarget(item))
                    {
                        anchor = container;
                        target = item;
                        return true;
                    }
                }
                if (node is FrameworkElement fe && IsSupportedTarget(fe.DataContext))
                {
                    anchor = fe;
                    target = fe.DataContext;
                    return true;
                }
                node = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
            }
            return false;
        }

        public static bool TryShowForFocusedElement(DependencyObject focused)
        {
            if (!TryResolveFocusedTarget(focused, out var anchor, out var target)) return false;
            if (target is MetaPreview preview)
            {
                ShowForTitle(anchor, preview);
                return true;
            }
            if (target is WatchProgressItem progress)
            {
                if (HomePage.Instance == null) return false;
                HomePage.Instance.ShowContinueWatchingMenuFor(anchor, progress);
                return true;
            }
            if (target is SavedLibraryItem libraryItem)
            {
                ShowForLibrary(anchor, libraryItem);
                return true;
            }
            return false;
        }

        public static SavedLibraryItem ToLibraryItem(MetaPreview item)
        {
            return new SavedLibraryItem
            {
                Id = item.Id,
                Type = item.Type,
                Name = item.Name,
                Poster = item.Poster,
                Background = item.Background,
                ReleaseInfo = item.ReleaseInfo,
                ImdbRating = item.ImdbRating,
                AddonBaseUrl = item.AddonBaseUrl,
                Status = LibraryStatus.Watchlist
            };
        }

        public static async Task ToggleLibraryAsync(SavedLibraryItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Id)) return;
            var existing = SettingsService.Instance.GetLibraryItem(item.Id, item.Type);
            await SettingsService.Instance.ToggleLibraryAsync(existing ?? item);
        }

        public static async Task ToggleLibraryAsync(MetaPreview item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Id)) return;
            var existing = SettingsService.Instance.GetLibraryItem(item.Id, item.Type);
            await SettingsService.Instance.ToggleLibraryAsync(existing ?? ToLibraryItem(item));
        }

        public static async Task ToggleLibraryAsync(WatchProgressItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.ContentId)) return;
            var existing = SettingsService.Instance.GetLibraryItem(item.ContentId, item.ContentType);
            if (existing == null)
            {
                existing = new SavedLibraryItem
                {
                    Id = item.ContentId,
                    Type = item.ContentType,
                    Name = item.Title,
                    Poster = item.Poster,
                    Background = item.Backdrop,
                    Status = LibraryStatus.Watchlist
                };
            }
            await SettingsService.Instance.ToggleLibraryAsync(existing);
        }

        public static void ShowForTitle(FrameworkElement anchor, MetaPreview item)
        {
            if (anchor == null || item == null) return;
            bool inLibrary = SettingsService.Instance.IsInLibrary(item.Id, item.Type);
            var flyout = new MenuFlyout();
            var action = new MenuFlyoutItem
            {
                Text = inLibrary ? "Remove from Library" : "＋  Add to Library"
            };
            action.Click += async (s, e) => await ToggleLibraryAsync(item);
            flyout.Items.Add(action);
            ShowWithFocus(flyout, anchor, action);
        }

        public static void ShowForLibrary(FrameworkElement anchor, SavedLibraryItem item)
        {
            if (anchor == null || item == null) return;

            string current = LibraryStatus.Normalize(item.Status);
            bool watched = string.Equals(current, LibraryStatus.Completed, StringComparison.Ordinal);
            var flyout = new MenuFlyout();

            var watchedItem = new MenuFlyoutItem
            {
                Text = watched ? "↺  Mark as Unwatched" : "✓  Mark as Watched"
            };
            watchedItem.Click += async (s, e) =>
            {
                Meta meta = null;
                try { meta = await AddonService.Instance.GetMetaAsync(item.Type, item.Id, item.AddonBaseUrl); }
                catch { }
                if (meta == null)
                {
                    meta = new Meta
                    {
                        Id = item.Id,
                        Type = item.Type,
                        Name = item.Name,
                        Poster = item.Poster,
                        Background = item.Background,
                        AddonBaseUrl = item.AddonBaseUrl
                    };
                }
                await SettingsService.Instance.SetContentWatchedAsync(meta, !watched);
            };
            flyout.Items.Add(watchedItem);

            flyout.Items.Add(new MenuFlyoutSeparator());

            MenuFlyoutItem currentStatusItem = null;
            void AddStatus(string status)
            {
                var menuItem = new MenuFlyoutItem
                {
                    Text = (current == status ? "[x] " : "    ") + LibraryStatus.Label(status)
                };
                if (current == status) currentStatusItem = menuItem;
                menuItem.Click += async (s, ev) =>
                {
                    await SettingsService.Instance.SetLibraryStatusAsync(item, status);
                };
                flyout.Items.Add(menuItem);
            }

            AddStatus(LibraryStatus.Watchlist);
            AddStatus(LibraryStatus.Watching);
            AddStatus(LibraryStatus.Paused);
            AddStatus(LibraryStatus.Dropped);
            AddStatus(LibraryStatus.Completed);

            flyout.Items.Add(new MenuFlyoutSeparator());

            var removeItem = new MenuFlyoutItem { Text = "Remove from Library" };
            removeItem.Click += async (s, ev) =>
            {
                await ToggleLibraryAsync(item);
            };
            flyout.Items.Add(removeItem);

            ShowWithFocus(flyout, anchor, watchedItem);
        }

        private static void ShowWithFocus(MenuFlyout flyout, FrameworkElement anchor, MenuFlyoutItem focusItem)
        {
            flyout.Opened += async (s, e) =>
            {
                try
                {
                    await anchor.Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                    {
                        try { focusItem?.Focus(FocusState.Programmatic); } catch { }
                    });
                }
                catch { }
            };
            flyout.ShowAt(anchor);
        }
    }
}
