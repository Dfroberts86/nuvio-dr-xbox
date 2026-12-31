using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class FolderDetailView : UserControl
{
    private readonly MainWindow _shell;
    private readonly string _collectionId;
    private readonly string _folderId;
    private readonly TextBlock _title;
    private readonly TextBlock _subtitle;
    private readonly TextBlock _status;
    private readonly TextBlock _summary = Ui.Label("", 13, false, Ui.Subtle);
    private readonly WrapPanel _tabs = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _itemsPanel = new() { Spacing = 12 };
    private readonly Dictionary<int, List<MetaPreview>> _cache = new();
    private NuvioCollectionFolder _folder;
    private string _collectionTitle = "";
    private int _activeTab = -1;
    private bool _loading;
    private int _folderRenderLimit = 96;

    public FolderDetailView(MainWindow shell, string collectionId, string folderId, string folderTitle = null)
    {
        _shell = shell;
        _collectionId = collectionId;
        _folderId = folderId;
        _title = Ui.Label(string.IsNullOrWhiteSpace(folderTitle) ? "Collection" : folderTitle, 30, true);
        _subtitle = Ui.Label("", 13, false, Ui.Subtle);
        _status = Ui.Label("Loading collection...", 14, false, Ui.Muted);

        var root = new StackPanel { Spacing = 14, Margin = new Thickness(40, 26, 40, 40) };
        root.Children.Add(Ui.Btn("← Back", () => _shell.GoBack()));
        root.Children.Add(_subtitle);
        root.Children.Add(_title);
        root.Children.Add(_tabs);
        root.Children.Add(_summary);
        root.Children.Add(_status);
        root.Children.Add(_itemsPanel);
        Content = Ui.PageScroll(root);
        Loaded += (_, _) => _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var collections = await CollectionService.Instance.GetCollectionsAsync(false);
            var collection = collections.FirstOrDefault(c =>
                string.Equals(c.Id, _collectionId, StringComparison.OrdinalIgnoreCase));
            var folder = collection?.Folders?.FirstOrDefault(f =>
                string.Equals(f.Id, _folderId, StringComparison.OrdinalIgnoreCase));
            if (folder == null)
            {
                _status.Text = "This collection folder is no longer available. Refresh Home after updating collections in Ultra MAX.";
                return;
            }

            _folder = folder;
            _collectionTitle = collection.Title;
            _title.Text = folder.Title;
            _subtitle.Text = $"{collection.Title}  ›  {folder.Title}";
            if (folder.Sources == null || folder.Sources.Count == 0)
            {
                _status.Text = "This folder has no sources configured.";
                return;
            }
            RenderTabs();
            await SelectTabAsync(-1);
        }
        catch (Exception ex)
        {
            _status.Text = "Could not load this collection: " + ex.Message;
            P2PDiagnostics.Log($"[linux] folder load failed: {ex.Message}");
        }
    }

    private static string SourceLabel(NuvioCollectionSource source, int index)
    {
        if (source.IsTmdbSource)
            return $"TMDB · {(string.IsNullOrWhiteSpace(source.Title) ? source.TmdbSourceType : source.Title)}";
        if (source.IsTraktSource)
            return $"Trakt · {(string.IsNullOrWhiteSpace(source.Title) ? source.TraktListId?.ToString() : source.Title)}";
        return string.IsNullOrWhiteSpace(source.CatalogId) ? $"Source {index + 1}" : source.CatalogId;
    }

    private void RenderTabs()
    {
        Ui.Clear(_tabs);
        if (_folder?.Sources == null) return;
        _tabs.Children.Add(Ui.Btn(_cache.TryGetValue(-1, out var all) ? $"All ({all.Count})" : "All",
            () => _ = SelectTabAsync(-1), primary: _activeTab == -1));
        for (int i = 0; i < _folder.Sources.Count; i++)
        {
            int index = i;
            string label = SourceLabel(_folder.Sources[i], i);
            if (_cache.TryGetValue(index, out var items)) label += $" ({items.Count})";
            _tabs.Children.Add(Ui.Btn(label, () => _ = SelectTabAsync(index), primary: _activeTab == index));
        }
    }

    private async Task SelectTabAsync(int index)
    {
        if (_folder == null || _loading) return;
        _activeTab = index;
        _folderRenderLimit = 96;
        RenderTabs();
        if (_cache.TryGetValue(index, out var cached))
        {
            RenderItems(cached);
            return;
        }
        _loading = true;
        _status.IsVisible = true;
        _status.Text = "Loading titles...";
        Ui.Clear(_itemsPanel);
        try
        {
            List<MetaPreview> items;
            if (index < 0)
            {
                items = await CollectionService.Instance.GetFolderItemsAsync(_folder);
            }
            else
            {
                if (index >= _folder.Sources.Count) return;
                items = await CollectionService.Instance.GetFolderSourceItemsAsync(_folder.Sources[index]);
            }
            _cache[index] = items;
            if (index >= 0 && _cache.TryGetValue(-1, out var all))
            {
                // Keep an existing merged cache if present; otherwise it loads on demand.
            }
            RenderTabs();
            RenderItems(items);
        }
        catch (Exception ex)
        {
            _status.IsVisible = true;
            _status.Text = "Could not load titles: " + ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private void RenderItems(List<MetaPreview> items)
    {
        Ui.Clear(_itemsPanel);
        if (items == null || items.Count == 0)
        {
            _summary.Text = "";
            _status.IsVisible = true;
            _status.Text = "No titles were returned. Make sure the required addon is installed and enabled, and that the TMDB API key / Trakt Client ID are saved in Settings for TMDB/Trakt folders.";
            return;
        }
        _status.IsVisible = false;
        _summary.Text = $"{_collectionTitle}  ·  {_folder.Title}  ·  {items.Count} item(s)";
        var grid = new WrapPanel { Orientation = Orientation.Horizontal };
        var visible = items.Take(_folderRenderLimit).ToList();
        foreach (var item in visible)
        {
            var captured = item;
            string sub = string.IsNullOrWhiteSpace(item.ImdbRating) ? item.ReleaseInfo : $"{item.ImdbRating}  {item.ReleaseInfo}";
            var card = Ui.PosterCard(item.Poster, item.Name, sub, () =>
                _shell.ShowDetail(new DetailArgs
                {
                    Id = captured.Id,
                    Type = captured.Type,
                    AddonBaseUrl = captured.AddonBaseUrl,
                    Preview = captured
                }));
            TitleContextMenus.AttachTitle(card, captured);
            grid.Children.Add(card);
        }
        _itemsPanel.Children.Add(grid);
        if (visible.Count < items.Count)
        {
            var capturedItems = items;
            var more = Ui.Btn($"Show more titles ({visible.Count} of {items.Count})", () =>
            {
                _folderRenderLimit += 96;
                RenderItems(capturedItems);
            }, width: 300);
            more.HorizontalAlignment = HorizontalAlignment.Left;
            _itemsPanel.Children.Add(more);
        }
    }
}
