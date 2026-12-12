using System;
using System.Linq;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed partial class LibraryPage : Page
    {
        private string _filter = "all";

        public LibraryPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            RefreshList();
            if (SettingsService.Instance.Library.Count > 0)
            {
                LibraryGrid.Focus(FocusState.Programmatic);
            }
            else
            {
                FilterAllBtn.Focus(FocusState.Programmatic);
            }
        }

        private void RefreshList()
        {
            var items = SettingsService.Instance.Library.AsEnumerable();
            if (_filter != "all")
            {
                items = items.Where(i => string.Equals(i.Type, _filter, StringComparison.OrdinalIgnoreCase));
            }
            var list = items.ToList();
            LibraryGrid.ItemsSource = list;
            EmptyLibraryText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Filter_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                _filter = tag;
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
    }
}
