using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class DiscoverView : UserControl
{
    private sealed class Entry
    {
        public Addon Addon { get; set; }
        public AddonCatalogDescriptor Catalog { get; set; }
    }

    private readonly MainWindow _shell;
    private readonly StackPanel _catalogButtons = new() { Spacing = 6 };
    private readonly StackPanel _itemsPanel = new() { Spacing = 12 };
    private readonly TextBlock _status = Ui.Label("Loading catalogs...", 14, false, Ui.Muted);
    private List<Entry> _entries = new();
    private Entry _selected;

    public DiscoverView(MainWindow shell)
    {
        _shell = shell;
        var root = new StackPanel { Spacing = 18, Margin = new Thickness(44, 28, 44, 44) };
        root.Children.Add(Ui.Label("Discover", 28, true));
        root.Children.Add(_status);
        root.Children.Add(_catalogButtons);
        root.Children.Add(_itemsPanel);
        Content = Ui.PageScroll(root);
        Loaded += (_, _) => _ = LoadCatalogsAsync();
    }

    private async Task LoadCatalogsAsync()
    {
        try
        {
            var addons = await AddonService.Instance.GetInstalledAddonsAsync();
            _entries = addons.Where(a => a.Enabled)
                .SelectMany(a => a.Catalogs.Where(c => !c.IsSearchOnly).Select(c => new Entry { Addon = a, Catalog = c }))
                .ToList();
            if (_entries.Count == 0)
            {
                var fallback = await AddonService.Instance.GetFallbackCatalogAddonAsync();
                if (fallback != null)
                {
                    _entries = fallback.Catalogs.Where(c => !c.IsSearchOnly)
                        .Select(c => new Entry { Addon = fallback, Catalog = c }).ToList();
                }
            }
            Ui.Clear(_catalogButtons);
            if (_entries.Count == 0)
            {
                _status.Text = "No catalogs available. Add a catalog addon in Addons.";
                return;
            }
            _status.Text = "Choose a catalog:";
            var row = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var entry in _entries)
            {
                var captured = entry;
                row.Children.Add(Ui.Btn(string.IsNullOrWhiteSpace(captured.Catalog.Name) ? captured.Catalog.Id : captured.Catalog.Name,
                    () => _ = LoadCatalogAsync(captured)));
            }
            _catalogButtons.Children.Add(row);
            await LoadCatalogAsync(_entries[0]);
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] discover catalogs failed", ex);
            _status.Text = "Failed to load catalogs: " + ex.Message;
        }
    }

    private async Task LoadCatalogAsync(Entry entry)
    {
        _selected = entry;
        _status.Text = $"Loading {entry.Catalog.Name}...";
        Ui.Clear(_itemsPanel);
        try
        {
            var row = await AddonService.Instance.GetCatalogAsync(entry.Addon, entry.Catalog);
            var grid = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var item in row.Items.Take(120))
            {
                var captured = item;
                string sub = string.IsNullOrWhiteSpace(item.ImdbRating) ? item.ReleaseInfo : $"★ {item.ImdbRating}  {item.ReleaseInfo}";
                grid.Children.Add(Ui.PosterCard(item.Poster, item.Name, sub, () =>
                    _shell.ShowDetail(new DetailArgs
                    {
                        Id = captured.Id,
                        Type = captured.Type,
                        AddonBaseUrl = string.IsNullOrWhiteSpace(captured.AddonBaseUrl) ? row.AddonBaseUrl : captured.AddonBaseUrl,
                        Preview = captured
                    })));
            }
            _status.Text = $"{row.Title} — {row.Items.Count} item(s)";
            _itemsPanel.Children.Add(grid);
        }
        catch (Exception ex)
        {
            _status.Text = "Failed to load catalog: " + ex.Message;
        }
    }
}
