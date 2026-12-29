using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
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
    private readonly StackPanel _itemsPanel = new() { Spacing = 12 };

    public FolderDetailView(MainWindow shell, string collectionId, string folderId, string folderTitle = null)
    {
        _shell = shell;
        _collectionId = collectionId;
        _folderId = folderId;

        _title = Ui.Label(string.IsNullOrWhiteSpace(folderTitle) ? "Collection" : folderTitle, 28, true);
        _subtitle = Ui.Label(string.Empty, 13, false, Ui.Subtle);
        _status = Ui.Label("Loading collection...", 14, false, Ui.Muted);

        var root = new StackPanel { Spacing = 16, Margin = new Thickness(44, 28, 44, 44) };
        root.Children.Add(Ui.Btn("Back", () => _shell.GoBack()));
        root.Children.Add(_title);
        root.Children.Add(_subtitle);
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

            _title.Text = folder.Title;
            _subtitle.Text = collection.Title +
                (folder.Sources?.Count > 0 ? $"  -  {folder.Sources.Count} source{(folder.Sources.Count == 1 ? "" : "s")}" : string.Empty);

            if (folder.Sources == null || folder.Sources.Count == 0)
            {
                _status.Text = "This folder has no sources configured.";
                return;
            }

            var items = await CollectionService.Instance.GetFolderItemsAsync(folder);
            Ui.Clear(_itemsPanel);
            if (items.Count == 0)
            {
                _status.Text = "No titles were returned. Make sure the required addon is installed and enabled, and that the TMDB API key / Trakt Client ID are saved in Settings for TMDB/Trakt folders.";
                return;
            }

            _status.IsVisible = false;
            var grid = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var item in items.Take(240))
            {
                var captured = item;
                string sub = string.IsNullOrWhiteSpace(item.ImdbRating) ? item.ReleaseInfo : $"{item.ImdbRating}  {item.ReleaseInfo}";
                grid.Children.Add(Ui.PosterCard(item.Poster, item.Name, sub, () =>
                    _shell.ShowDetail(new DetailArgs
                    {
                        Id = captured.Id,
                        Type = captured.Type,
                        AddonBaseUrl = captured.AddonBaseUrl,
                        Preview = captured
                    })));
            }
            _itemsPanel.Children.Add(grid);
        }
        catch (Exception ex)
        {
            _status.Text = "Could not load this collection: " + ex.Message;
            P2PDiagnostics.Log($"[linux] folder load failed: {ex.Message}");
        }
    }
}
