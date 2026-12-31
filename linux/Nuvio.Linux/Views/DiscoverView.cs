using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class DiscoverView : UserControl
{
    private sealed class Entry
    {
        public Addon Addon { get; set; }
        public AddonCatalogDescriptor Catalog { get; set; }
        public override string ToString()
        {
            string name = string.IsNullOrWhiteSpace(Catalog.Name) ? Catalog.Id : Catalog.Name;
            return $"{name}  ·  {Addon.Name}";
        }
    }

    private readonly MainWindow _shell;
    private readonly string _preferredAddonUrl;
    private readonly string _preferredCatalogId;
    private readonly StackPanel _pickerPanel = new() { Spacing = 8, IsVisible = false };
    private readonly TextBox _catalogSearch = new() { Watermark = "Search catalogs...", MinWidth = 320 };
    private readonly ListBox _catalogList = new()
    {
        Height = 220,
        Background = Ui.Panel,
        BorderBrush = Ui.Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10)
    };
    private readonly ComboBox _addonCombo = new() { MinWidth = 190 };
    private readonly Button _catalogToggle;
    private readonly ComboBox _genreCombo = new() { MinWidth = 170 };
    private readonly Button _loadMoreBtn;
    private readonly WrapPanel _toolbar = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _itemsPanel = new() { Spacing = 12 };
    private readonly TextBlock _status = Ui.Label("Loading catalogs...", 14, false, Ui.Muted);
    private readonly TextBlock _summary = Ui.Label("", 13, false, Ui.Subtle);

    private List<Entry> _allEntries = new();
    private List<Entry> _filteredEntries = new();
    private List<Addon> _addons = new();
    private Entry _selected;
    private WrapPanel _grid;
    private int _currentSkip;
    private bool _hasMore;
    private bool _loadingCatalog;
    private bool _suppressSelection;
    private int _loadGeneration;
    private readonly HashSet<string> _shownKeys = new(StringComparer.OrdinalIgnoreCase);

    private static string _lastAddonUrl;
    private static string _lastCatalogId;

    public DiscoverView(MainWindow shell, string preferredAddonUrl = null, string preferredCatalogId = null)
    {
        _shell = shell;
        _preferredAddonUrl = preferredAddonUrl;
        _preferredCatalogId = preferredCatalogId;

        var title = Ui.Label("Discover", 30, true);
        _catalogToggle = Ui.Btn("Catalog: Select catalog ▾", TogglePicker, width: 300);
        _loadMoreBtn = Ui.Btn("Load More", () => _ = LoadMoreAsync(), primary: true, width: 120);
        _loadMoreBtn.IsVisible = false;
        _catalogSearch.TextChanged += (_, _) => RefreshCatalogList();
        _catalogList.SelectionChanged += (_, _) =>
        {
            if (_suppressSelection) return;
            if (_catalogList.SelectedItem is Entry entry)
            {
                _ = SelectEntryAsync(entry);
            }
        };
        _addonCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressSelection) return;
            RefreshCatalogList();
        };
        _genreCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressSelection || _selected == null) return;
            _ = LoadCatalogAsync(_selected, reset: true);
        };

        _toolbar.Margin = new Thickness(0, 0, 0, 2);
        _toolbar.Children.Add(_addonCombo);
        _toolbar.Children.Add(_catalogToggle);
        _toolbar.Children.Add(_genreCombo);
        _toolbar.Children.Add(_loadMoreBtn);

        _pickerPanel.Children.Add(Ui.Label("Browse catalogs", 15, true));
        _pickerPanel.Children.Add(_catalogSearch);
        _pickerPanel.Children.Add(_catalogList);
        _pickerPanel.Children.Add(Ui.Label("Type to filter · ↑/↓ browse · Enter select · catalogs are grouped by addon.", 11, false, Ui.Subtle));
        var pickerBorder = new Border
        {
            Background = Ui.Elevated,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16),
            Child = _pickerPanel
        };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var titles = new StackPanel { Spacing = 4 };
        titles.Children.Add(title);
        titles.Children.Add(Ui.Label("Search, filter and browse catalogs from your addons", 14, false, Ui.Muted));
        var countPill = new Border
        {
            Background = Ui.Card,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(14, 8),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Ui.Label("", 13, false, Ui.Muted)
        };
        var countText = (TextBlock)((Border)countPill).Child;
        Grid.SetColumn(titles, 0);
        Grid.SetColumn(countPill, 1);
        header.Children.Add(titles);
        header.Children.Add(countPill);

        var root = new StackPanel { Spacing = 14, Margin = new Thickness(40, 26, 40, 40) };
        root.Children.Add(header);
        root.Children.Add(_toolbar);
        root.Children.Add(_summary);
        root.Children.Add(_status);
        root.Children.Add(pickerBorder);
        root.Children.Add(_itemsPanel);
        Content = Ui.PageScroll(root);
        Loaded += (_, _) => _ = LoadCatalogsAsync(countText);
    }

    private void TogglePicker()
    {
        _pickerPanel.IsVisible = !_pickerPanel.IsVisible;
        if (_pickerPanel.IsVisible) _catalogSearch.Focus();
    }

    private async Task LoadCatalogsAsync(TextBlock countText)
    {
        try
        {
            var errors = new ConcurrentDictionary<string, string>();
            _addons = (await AddonService.Instance.GetInstalledAddonsAsync(false, errors))
                .Where(a => a.Enabled)
                .ToList();
            _allEntries = _addons
                .SelectMany(a => a.Catalogs.Where(c => !c.IsSearchOnly)
                    .Select(c => new Entry { Addon = a, Catalog = c }))
                .ToList();
            if (_allEntries.Count == 0)
            {
                var fallback = await AddonService.Instance.GetFallbackCatalogAddonAsync();
                if (fallback != null)
                {
                    _addons = new List<Addon> { fallback };
                    _allEntries = fallback.Catalogs.Where(c => !c.IsSearchOnly)
                        .Select(c => new Entry { Addon = fallback, Catalog = c }).ToList();
                }
            }
            countText.Text = $"{_allEntries.Count} catalog(s) available";

            _suppressSelection = true;
            var addonOptions = new List<string> { "All Addons" };
            addonOptions.AddRange(_addons.Select(a => a.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct());
            _addonCombo.ItemsSource = addonOptions;
            string wantedAddon = _preferredAddonUrl ?? _lastAddonUrl;
            Addon preferredAddon = null;
            if (!string.IsNullOrWhiteSpace(wantedAddon))
            {
                string canonical = SettingsService.CanonicalizeAddonUrl(wantedAddon);
                preferredAddon = _addons.FirstOrDefault(a =>
                    string.Equals(a.BaseUrl, canonical, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.Id, wantedAddon, StringComparison.OrdinalIgnoreCase));
            }
            _addonCombo.SelectedItem = preferredAddon != null ? preferredAddon.Name : "All Addons";

            string wantedCatalog = _preferredCatalogId ?? _lastCatalogId;
            _suppressSelection = false;
            RefreshCatalogList();
            if (_allEntries.Count == 0)
            {
                _status.Text = "No catalogs available. Add a catalog addon in Addons.";
                return;
            }
            var initial = _filteredEntries.FirstOrDefault(e => string.Equals(e.Catalog.Id, wantedCatalog, StringComparison.OrdinalIgnoreCase))
                ?? _filteredEntries.FirstOrDefault();
            if (initial != null)
                await SelectEntryAsync(initial);
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] discover catalogs failed", ex);
            _status.Text = "Failed to load catalogs: " + ex.Message;
        }
    }

    private void RefreshCatalogList()
    {
        string addonName = _addonCombo.SelectedItem as string ?? "All Addons";
        string query = (_catalogSearch.Text ?? "").Trim();
        _filteredEntries = _allEntries.Where(e =>
        {
            if (addonName != "All Addons" && !string.Equals(e.Addon.Name, addonName, StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.IsNullOrWhiteSpace(query)) return true;
            return (e.Catalog.Name ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                || (e.Catalog.Id ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                || (e.Addon.Name ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }).ToList();
        _suppressSelection = true;
        _catalogList.ItemsSource = _filteredEntries;
        if (_selected != null)
        {
            var match = _filteredEntries.FirstOrDefault(e =>
                string.Equals(e.Catalog.Id, _selected.Catalog.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Addon.BaseUrl, _selected.Addon.BaseUrl, StringComparison.OrdinalIgnoreCase));
            _catalogList.SelectedItem = match;
        }
        _suppressSelection = false;
    }

    private async Task SelectEntryAsync(Entry entry)
    {
        if (entry == null) return;
        _selected = entry;
        _lastAddonUrl = entry.Addon.BaseUrl;
        _lastCatalogId = entry.Catalog.Id;
        string name = string.IsNullOrWhiteSpace(entry.Catalog.Name) ? entry.Catalog.Id : entry.Catalog.Name;
        _catalogToggle.Content = $"Catalog: {name} ▾";
        _pickerPanel.IsVisible = false;

        _suppressSelection = true;
        var genres = new List<string> { "All Genres" };
        if (entry.Catalog.GenreOptions != null) genres.AddRange(entry.Catalog.GenreOptions);
        _genreCombo.ItemsSource = genres;
        _genreCombo.SelectedIndex = 0;
        _suppressSelection = false;
        await LoadCatalogAsync(entry, reset: true);
    }

    private async Task LoadCatalogAsync(Entry entry, bool reset)
    {
        if (entry == null) return;
        if (!reset && _loadingCatalog) return;
        if (!reset && !_hasMore) return;
        int gen = ++_loadGeneration;
        _loadingCatalog = true;
        try
        {
            if (reset)
            {
                _currentSkip = 0;
                _shownKeys.Clear();
                Ui.Clear(_itemsPanel);
                _grid = new WrapPanel { Orientation = Orientation.Horizontal };
                _grid.Children.Add(Ui.Skeleton(170, 250));
                _grid.Children.Add(Ui.Skeleton(170, 250));
                _grid.Children.Add(Ui.Skeleton(170, 250));
                _grid.Children.Add(Ui.Skeleton(170, 250));
                _grid.Children.Add(Ui.Skeleton(170, 250));
                _itemsPanel.Children.Add(_grid);
            }
            _status.IsVisible = true;
            _status.Text = reset ? "Loading catalog..." : "Loading more...";
            _loadMoreBtn.IsEnabled = false;

            var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (_genreCombo.SelectedItem is string genre && genre != "All Genres")
                extra["genre"] = genre;
            var row = await AddonService.Instance.GetCatalogAsync(entry.Addon, entry.Catalog, _currentSkip, extra);
            if (gen != _loadGeneration) return;

            if (reset) Ui.Clear(_grid);
            int added = 0;
            foreach (var item in row.Items)
            {
                string key = $"{item.Type}|{item.Id}";
                if (string.IsNullOrWhiteSpace(item.Id) || !_shownKeys.Add(key)) continue;
                added++;
                var captured = item;
                if (string.IsNullOrWhiteSpace(captured.AddonBaseUrl)) captured.AddonBaseUrl = row.AddonBaseUrl;
                var card = Ui.PosterCard(item.Poster, item.Name,
                    string.IsNullOrWhiteSpace(item.ImdbRating) ? item.ReleaseInfo : $"★ {item.ImdbRating}  {item.ReleaseInfo}",
                    () => _shell.ShowDetail(new DetailArgs
                    {
                        Id = captured.Id,
                        Type = captured.Type,
                        AddonBaseUrl = string.IsNullOrWhiteSpace(captured.AddonBaseUrl) ? row.AddonBaseUrl : captured.AddonBaseUrl,
                        Preview = captured
                    }));
                TitleContextMenus.AttachTitle(card, captured);
                _grid.Children.Add(card);
            }
            _currentSkip += row.Items.Count;
            _hasMore = row.Items.Count > 0 && added > 0 && entry.Catalog.SupportsSkip;
            _loadMoreBtn.IsVisible = _hasMore;
            _status.IsVisible = _shownKeys.Count == 0;
            _status.Text = _shownKeys.Count == 0
                ? "No items returned for this catalog/filter."
                : string.Empty;
            _summary.Text = $"{entry.Addon.Name}  ·  {row.Title}  ·  {_shownKeys.Count} item(s)";
        }
        catch (Exception ex)
        {
            if (gen == _loadGeneration)
            {
                _hasMore = false;
                _loadMoreBtn.IsVisible = false;
                _status.IsVisible = true;
                _status.Text = "Failed to load catalog: " + ex.Message;
            }
        }
        finally
        {
            if (gen == _loadGeneration)
            {
                _loadingCatalog = false;
                _loadMoreBtn.IsEnabled = true;
            }
        }
    }

    private Task LoadMoreAsync() => LoadCatalogAsync(_selected, reset: false);
}
