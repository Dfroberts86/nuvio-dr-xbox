using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using NuvioXbox.Helpers;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed class DiscoverCatalogEntry
    {
        public Addon Addon { get; set; }
        public AddonCatalogDescriptor Catalog { get; set; }
        public string Display => $"{Catalog.Name} ({Catalog.Type}) - {Addon.Name}";
        public override string ToString() => Display;
    }

    public sealed partial class DiscoverPage : Page
    {
        private readonly ObservableCollection<MetaPreview> _items = new ObservableCollection<MetaPreview>();
        private List<DiscoverCatalogEntry> _entries = new List<DiscoverCatalogEntry>();
        private bool _suppressSelection;
        private int _currentSkip;
        private bool _isLoadingPage;
        private bool _pendingReset;
        private bool _hasMorePages = true;
        private int _loadGeneration;
        private bool _needsCatalogReload;

        public DiscoverPage()
        {
            InitializeComponent();
            DiscoverGrid.ItemsSource = _items;
            SettingsService.Instance.AddonsChanged += OnAddonsChangedForDiscover;
            SettingsService.Instance.LibraryChanged += OnLibraryChangedForBadges;
        }

        private void OnAddonsChangedForDiscover(object sender, EventArgs e)
        {
            _needsCatalogReload = true;
        }

        private async void OnLibraryChangedForBadges(object sender, EventArgs e)
        {
            try { await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, RefreshLibraryBadges); }
            catch { }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            SettingsService.Instance.AddonsChanged -= OnAddonsChangedForDiscover;
            SettingsService.Instance.LibraryChanged -= OnLibraryChangedForBadges;
            base.OnNavigatedFrom(e);
        }

        private void RefreshLibraryBadges()
        {
            foreach (var item in _items) item.RefreshLibraryBadge();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (_entries.Count == 0 || _needsCatalogReload)
            {
                _needsCatalogReload = false;
                await LoadCatalogListAsync();
            }
            if (_items.Count > 0)
            {
                DiscoverGrid.Focus(FocusState.Programmatic);
            }
            else
            {
                CatalogCombo.Focus(FocusState.Programmatic);
            }
        }

        private async Task LoadCatalogListAsync()
        {
            var addons = await AddonService.Instance.GetInstalledAddonsAsync();
            _entries = addons
                .Where(a => a.Enabled)
                .SelectMany(a => a.Catalogs.Where(c => !c.IsSearchOnly).Select(c => new DiscoverCatalogEntry { Addon = a, Catalog = c }))
                .ToList();

            if (_entries.Count == 0)
            {
                var fallback = await AddonService.Instance.GetFallbackCatalogAddonAsync();
                if (fallback != null)
                {
                    _entries = fallback.Catalogs
                        .Where(c => !c.IsSearchOnly)
                        .Select(c => new DiscoverCatalogEntry { Addon = fallback, Catalog = c })
                        .ToList();
                }
            }

            _suppressSelection = true;
            CatalogCombo.ItemsSource = _entries;
            if (_entries.Count > 0)
            {
                CatalogCombo.SelectedIndex = 0;
                PopulateGenres(_entries[0]);
            }
            _suppressSelection = false;

            if (_entries.Count > 0)
            {
                await LoadPageAsync(reset: true);
            }
        }

        private void PopulateGenres(DiscoverCatalogEntry entry)
        {
            var genres = new List<string> { "All Genres" };
            genres.AddRange(entry.Catalog.GenreOptions);
            GenreCombo.ItemsSource = genres;
            GenreCombo.SelectedIndex = 0;
        }

        private async void CatalogCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelection) return;
            if (CatalogCombo.SelectedItem is DiscoverCatalogEntry entry)
            {
                _suppressSelection = true;
                PopulateGenres(entry);
                _suppressSelection = false;
                await LoadPageAsync(reset: true);
            }
        }

        private async void GenreCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelection) return;
            await LoadPageAsync(reset: true);
        }

        private async void LoadMore_Click(object sender, RoutedEventArgs e)
        {
            await LoadPageAsync(reset: false);
        }

        private async Task LoadPageAsync(bool reset)
        {
            if (!(CatalogCombo.SelectedItem is DiscoverCatalogEntry entry)) return;

            if (_isLoadingPage)
            {
                if (reset) _pendingReset = true;
                return;
            }

            if (!reset && !_hasMorePages) return;

            _isLoadingPage = true;
            _pendingReset = false;
            int gen = ++_loadGeneration;

            if (reset)
            {
                _currentSkip = 0;
                _hasMorePages = entry.Catalog.SupportsSkip;
                _items.Clear();
            }

            var extra = new Dictionary<string, string>();
            if (GenreCombo.SelectedItem is string genre && genre != "All Genres")
            {
                extra["genre"] = genre;
            }

            DiscoverLoading.IsActive = true;
            DiscoverLoading.Visibility = Visibility.Visible;
            try
            {
                var row = await AddonService.Instance.GetCatalogAsync(entry.Addon, entry.Catalog, _currentSkip, extra);
                if (gen != _loadGeneration) return;

                int added = 0;
                foreach (var item in row.Items)
                {
                    if (!_items.Any(existing => existing.Id == item.Id))
                    {
                        _items.Add(item);
                        added++;
                    }
                }

                if (row.Items.Count == 0 || (!reset && added == 0))
                {
                    _hasMorePages = false;
                }
                else
                {
                    _currentSkip += row.Items.Count;
                    if (!entry.Catalog.SupportsSkip) _hasMorePages = false;
                }
            }
            catch (Exception ex)
            {
                // A failed page must not be retried forever when the addon has
                // no more usable pages; the user can switch catalog/genre to reset.
                _hasMorePages = false;
                try { P2PDiagnostics.Log($"[discover] page load failed: {ex.Message}"); } catch { }
            }
            finally
            {
                _isLoadingPage = false;
                DiscoverLoading.IsActive = false;
                DiscoverLoading.Visibility = Visibility.Collapsed;
            }

            if (_pendingReset)
            {
                _pendingReset = false;
                await LoadPageAsync(reset: true);
            }
        }

        private void DiscoverGrid_ItemClick(object sender, ItemClickEventArgs e)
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

        private void DiscoverGrid_KeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (!Helpers.TitleContextMenus.IsContextMenuKey(e.Key)) return;
            if (Helpers.TitleContextMenus.TryShowForFocusedElement(
                Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject))
            {
                e.Handled = true;
            }
        }

        private void DiscoverCard_ContextRequested(UIElement sender, Windows.UI.Xaml.Input.ContextRequestedEventArgs args)
        {
            if (sender is FrameworkElement fe && fe.DataContext is MetaPreview item)
            {
                Helpers.TitleContextMenus.ShowForTitle(fe, item);
                args.Handled = true;
            }
        }
    }
}
