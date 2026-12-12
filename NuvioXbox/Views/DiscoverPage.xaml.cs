using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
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
        public string Display => $"{Catalog.Name} ({Catalog.Type}) — {Addon.Name}";
        public override string ToString() => Display;
    }

    public sealed partial class DiscoverPage : Page
    {
        private readonly ObservableCollection<MetaPreview> _items = new ObservableCollection<MetaPreview>();
        private List<DiscoverCatalogEntry> _entries = new List<DiscoverCatalogEntry>();
        private bool _suppressSelection;
        private int _currentSkip;

        public DiscoverPage()
        {
            InitializeComponent();
            DiscoverGrid.ItemsSource = _items;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (_entries.Count == 0)
            {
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

            if (reset)
            {
                _currentSkip = 0;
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
                foreach (var item in row.Items)
                {
                    if (!_items.Any(existing => existing.Id == item.Id))
                    {
                        _items.Add(item);
                    }
                }
                _currentSkip += row.Items.Count;
            }
            catch
            {
            }
            finally
            {
                DiscoverLoading.IsActive = false;
                DiscoverLoading.Visibility = Visibility.Collapsed;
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
    }
}
