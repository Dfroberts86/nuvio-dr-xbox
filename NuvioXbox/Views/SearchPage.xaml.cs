using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace NuvioXbox.Views
{
    public sealed partial class SearchPage : Page
    {
        public SearchPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(Windows.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SearchBox.Focus(FocusState.Programmatic);
        }

        private async void SearchButton_Click(object sender, RoutedEventArgs e)
        {
            await RunSearchAsync();
        }

        private async void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await RunSearchAsync();
            }
        }

        private async Task RunSearchAsync()
        {
            string query = SearchBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(query)) return;

            SearchLoadingPanel.Visibility = Visibility.Visible;
            EmptyStateText.Visibility = Visibility.Collapsed;
            try
            {
                var addons = await AddonService.Instance.GetInstalledAddonsAsync();
                var tasks = new List<Task<CatalogRow>>();

                foreach (var addon in addons.Where(a => a.Enabled))
                {
                    foreach (var cat in addon.Catalogs.Where(c => c.SupportsSearch))
                    {
                        tasks.Add(SearchCatalogSafeAsync(addon, cat, query));
                    }
                }

                var rows = (await Task.WhenAll(tasks))
                    .Where(r => r != null && r.Items.Count > 0)
                    .ToList();

                SearchRowsControl.ItemsSource = rows;
                if (rows.Count == 0)
                {
                    EmptyStateText.Text = $"No results found for \"{query}\".";
                    EmptyStateText.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                SearchLoadingPanel.Visibility = Visibility.Collapsed;
            }
        }

        private static async Task<CatalogRow> SearchCatalogSafeAsync(Addon addon, AddonCatalogDescriptor cat, string query)
        {
            try
            {
                return await AddonService.Instance.GetCatalogAsync(
                    addon,
                    cat,
                    0,
                    new Dictionary<string, string> { { "search", query } });
            }
            catch
            {
                return null;
            }
        }

        private void ResultItem_Click(object sender, ItemClickEventArgs e)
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
    }
}
