using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NuvioXbox.Helpers;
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
        private string _lastQuery = string.Empty;
        private List<CatalogRow> _rows;
        private CancellationTokenSource _searchCts;
        private int _searchGeneration;

        public SearchPage()
        {
            InitializeComponent();
            SettingsService.Instance.LibraryChanged += OnLibraryChangedForBadges;
        }

        private async void OnLibraryChangedForBadges(object sender, EventArgs e)
        {
            try { await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, RefreshLibraryBadges); }
            catch { }
        }

        protected override void OnNavigatedFrom(Windows.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            SettingsService.Instance.LibraryChanged -= OnLibraryChangedForBadges;
            try { _searchCts?.Cancel(); } catch { }
            base.OnNavigatedFrom(e);
        }

        private void RefreshLibraryBadges()
        {
            if (_rows == null) return;
            foreach (var row in _rows)
                foreach (var item in row.Items)
                    item.RefreshLibraryBadge();
        }

        protected override void OnNavigatedTo(Windows.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (string.IsNullOrWhiteSpace(SearchBox.Text) && !string.IsNullOrWhiteSpace(_lastQuery))
                SearchBox.Text = _lastQuery;
            RefreshRecentSearches();
            bool focused = SearchBox.Focus(FocusState.Programmatic);
            if (!focused)
            {
                _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                {
                    try
                    {
                        if (!(FocusManager.GetFocusedElement() is DependencyObject f) || f is ItemsControl)
                        {
                            bool ok = SearchBox.Focus(FocusState.Programmatic);
                            P2PDiagnostics.Log($"[search] initial focus retry={ok}");
                        }
                    }
                    catch { }
                });
            }
        }

        private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(SearchBox.Text) && !string.IsNullOrWhiteSpace(_lastQuery))
            {
                SearchBox.Text = _lastQuery;
                SearchBox.SelectionStart = SearchBox.Text.Length;
            }
        }

        private void RefreshRecentSearches()
        {
            var history = SettingsService.Instance.SearchHistory ?? new List<string>();
            RecentSearchesList.ItemsSource = history.ToList();
            RecentSearchesPanel.Visibility = history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void RecentSearch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string q)
            {
                SearchBox.Text = q;
                _lastQuery = q;
                await RunSearchAsync();
            }
        }

        private async void RemoveRecentSearch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string q)
            {
                await SettingsService.Instance.RemoveSearchAsync(q);
                RefreshRecentSearches();
            }
        }

        private async void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            await SettingsService.Instance.ClearSearchHistoryAsync();
            RefreshRecentSearches();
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
            _lastQuery = query;
            try { _searchCts?.Cancel(); } catch { }
            _searchCts = new CancellationTokenSource();
            var searchToken = _searchCts.Token;
            int gen = ++_searchGeneration;

            SearchRowsControl.ItemsSource = null;
            RecentSearchesPanel.Visibility = Visibility.Collapsed;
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
                        tasks.Add(SearchCatalogSafeAsync(addon, cat, query, searchToken));
                    }
                }

                var rows = (await Task.WhenAll(tasks))
                    .Where(r => r != null && r.Items.Count > 0)
                    .ToList();
                if (gen != _searchGeneration || searchToken.IsCancellationRequested) return;

                SearchRowsControl.ItemsSource = rows;
                _rows = rows;
                if (rows.Count > 0)
                {
                    await SettingsService.Instance.RecordSearchAsync(query);
                    RefreshRecentSearches();
                    RecentSearchesPanel.Visibility = Visibility.Collapsed;
                }
                if (rows.Count == 0)
                {
                    EmptyStateText.Text = $"No results found for \"{query}\".";
                    EmptyStateText.Visibility = Visibility.Visible;
                    RefreshRecentSearches();
                    if (SettingsService.Instance.SearchHistory != null && SettingsService.Instance.SearchHistory.Count > 0)
                        RecentSearchesPanel.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                EmptyStateText.Text = $"Search failed: {ex.Message}";
                EmptyStateText.Visibility = Visibility.Visible;
                try { P2PDiagnostics.Log($"[search] failed: {ex.Message}"); } catch { }
            }
            finally
            {
                if (gen == _searchGeneration)
                    SearchLoadingPanel.Visibility = Visibility.Collapsed;
            }
        }

        private static async Task<CatalogRow> SearchCatalogSafeAsync(Addon addon, AddonCatalogDescriptor cat, string query, CancellationToken token)
        {
            try
            {
                return await AddonService.Instance.GetCatalogAsync(
                    addon,
                    cat,
                    0,
                    new Dictionary<string, string> { { "search", query } },
                    token);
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

        private void SearchResultList_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (!Helpers.TitleContextMenus.IsContextMenuKey(e.Key)) return;
            if (Helpers.TitleContextMenus.TryShowForFocusedElement(FocusManager.GetFocusedElement() as DependencyObject))
                e.Handled = true;
        }

        private void SearchResultCard_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            if (sender is FrameworkElement fe && fe.DataContext is MetaPreview item)
            {
                Helpers.TitleContextMenus.ShowForTitle(fe, item);
                args.Handled = true;
            }
        }
    }
}
