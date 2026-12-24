using System;
using System.Linq;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed partial class LibraryPage : Page
    {
        private string _typeFilter = "all";
        private string _statusFilter = "all";

        public LibraryPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SettingsService.Instance.LibraryChanged += OnLibraryChanged;
            RefreshList();
            if (SettingsService.Instance.Library.Count > 0)
            {
                LibraryGrid.Focus(FocusState.Programmatic);
            }
            else
            {
                StatusAllBtn.Focus(FocusState.Programmatic);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            SettingsService.Instance.LibraryChanged -= OnLibraryChanged;
            base.OnNavigatedFrom(e);
        }

        private async void OnLibraryChanged(object sender, EventArgs e)
        {
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, RefreshList);
            }
            catch
            {
                // Page is navigating away or the window is closing.
            }
        }

        private void RefreshList()
        {
            var items = SettingsService.Instance.Library.AsEnumerable();

            if (_typeFilter != "all")
            {
                items = items.Where(i => string.Equals(i.Type, _typeFilter, StringComparison.OrdinalIgnoreCase));
            }
            if (_statusFilter != "all")
            {
                items = items.Where(i => string.Equals(
                    LibraryStatus.Normalize(i.Status), _statusFilter, StringComparison.OrdinalIgnoreCase));
            }

            var list = items.OrderByDescending(i => i.AddedUtc).ToList();
            LibraryGrid.ItemsSource = list;

            bool libraryEmpty = SettingsService.Instance.Library.Count == 0;
            EmptyLibraryText.Text = libraryEmpty
                ? "Your library is empty. Open any movie or series and select 'Add to Library'."
                : "No items match the current filters.";
            EmptyLibraryText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void StatusFilter_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                _statusFilter = tag;
                var primary = Application.Current.Resources["NuvioPrimaryButtonStyle"] as Style;
                var secondary = Application.Current.Resources["NuvioSecondaryButtonStyle"] as Style;
                StatusAllBtn.Style = tag == "all" ? primary : secondary;
                StatusWatchlistBtn.Style = tag == LibraryStatus.Watchlist ? primary : secondary;
                StatusWatchingBtn.Style = tag == LibraryStatus.Watching ? primary : secondary;
                StatusPausedBtn.Style = tag == LibraryStatus.Paused ? primary : secondary;
                StatusDroppedBtn.Style = tag == LibraryStatus.Dropped ? primary : secondary;
                StatusCompletedBtn.Style = tag == LibraryStatus.Completed ? primary : secondary;
                RefreshList();
            }
        }

        private void Filter_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                _typeFilter = tag;
                var primary = Application.Current.Resources["NuvioPrimaryButtonStyle"] as Style;
                var secondary = Application.Current.Resources["NuvioSecondaryButtonStyle"] as Style;
                FilterAllBtn.Style = tag == "all" ? primary : secondary;
                FilterMovieBtn.Style = tag == "movie" ? primary : secondary;
                FilterSeriesBtn.Style = tag == "series" ? primary : secondary;
                RefreshList();
            }
        }

        private void LibraryGrid_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is SavedLibraryItem item)
            {
                MainShellPage.Current.NavigateToDetail(new DetailNavigationArgs
                {
                    Id = item.Id,
                    Type = item.Type,
                    AddonBaseUrl = item.AddonBaseUrl
                });
            }
        }

        private void LibraryGrid_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.End)
            {
                var items = LibraryGrid.ItemsSource as System.Collections.IEnumerable;
                object last = null;
                if (items != null) foreach (var it in items) last = it;
                if (last != null)
                {
                    LibraryGrid.ScrollIntoView(last);
                    (LibraryGrid.ContainerFromItem(last) as Control)?.Focus(FocusState.Programmatic);
                    e.Handled = true;
                }
                return;
            }
            if (e.Key != VirtualKey.GamepadMenu && e.Key != VirtualKey.Application) return;
            if (FocusManager.GetFocusedElement() is FrameworkElement focused &&
                focused.DataContext is SavedLibraryItem item)
            {
                ShowStatusMenu(focused, item);
                e.Handled = true;
            }
        }

        private void LibraryCard_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            if (sender is FrameworkElement fe && fe.DataContext is SavedLibraryItem item)
            {
                ShowStatusMenu(fe, item);
                args.Handled = true;
            }
        }

        private void ShowStatusMenu(FrameworkElement anchor, SavedLibraryItem item)
        {
            var flyout = new MenuFlyout();
            string current = LibraryStatus.Normalize(item.Status);

            MenuFlyoutItem currentStatusItem = null;

            void AddStatus(string status)
            {
                var menuItem = new MenuFlyoutItem
                {
                    Text = (current == status ? "âœ“  " : "     ") + LibraryStatus.Label(status)
                };
                if (current == status) currentStatusItem = menuItem;
                menuItem.Click += async (s, ev) =>
                {
                    await SettingsService.Instance.SetLibraryStatusAsync(item, status);
                    RefreshList();
                };
                flyout.Items.Add(menuItem);
            }

            AddStatus(LibraryStatus.Watchlist);
            AddStatus(LibraryStatus.Watching);
            AddStatus(LibraryStatus.Paused);
            AddStatus(LibraryStatus.Dropped);
            AddStatus(LibraryStatus.Completed);

            flyout.Items.Add(new MenuFlyoutSeparator());

            var removeItem = new MenuFlyoutItem { Text = "âœ•  Remove from Library" };
            removeItem.Click += async (s, ev) =>
            {
                await SettingsService.Instance.ToggleLibraryAsync(item);
                RefreshList();
            };
            flyout.Items.Add(removeItem);

            flyout.Opened += async (s, ev) =>
            {
                // Land focus on the current status once the menu is attached.
                try
                {
                    await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                    {
                        currentStatusItem?.Focus(FocusState.Programmatic);
                    });
                }
                catch { }
            };

            flyout.ShowAt(anchor);
        }
    }
}
