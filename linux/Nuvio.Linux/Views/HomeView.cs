using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class HomeView : UserControl
{
    private readonly MainWindow _shell;
    private readonly StackPanel _root = new() { Spacing = 22, Margin = new Thickness(44, 28, 44, 44) };
    private readonly StackPanel _continueSection = new() { Spacing = 8, IsVisible = false };
    private readonly StackPanel _collectionPanel = new() { Spacing = 22 };
    private readonly StackPanel _catalogPanel = new() { Spacing = 22 };
    private readonly TextBlock _status;
    private readonly Image _heroImage = new() { Height = 220, Stretch = Stretch.UniformToFill };
    private readonly TextBlock _heroTitle;
    private readonly TextBlock _heroDesc;
    private readonly Button _heroPlay;
    private readonly Button _heroDetails;
    private readonly Button _refresh;
    private MetaPreview _heroItem;
    private bool _loading;

    public HomeView(MainWindow shell)
    {
        _shell = shell;
        _status = Ui.Label("Loading catalogs...", 14, false, Ui.Muted);
        _heroTitle = Ui.Label("Nuvio", 34, true, wrap: true, maxLines: 2);
        _heroDesc = Ui.Label("Loading your Stremio catalogs...", 14, false, Ui.Muted, maxLines: 3, trim: true);
        _heroPlay = Ui.Btn("Play", () => OpenHero(), primary: true, width: 120);
        _heroDetails = Ui.Btn("More Info", () => OpenHero(), width: 120);
        _refresh = Ui.Btn("Refresh", () => _ = LoadAsync(true));

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var title = Ui.Label("Home", 28, true);
        Grid.SetColumn(title, 0);
        Grid.SetColumn(_refresh, 1);
        header.Children.Add(title);
        header.Children.Add(_refresh);

        var heroInfo = new StackPanel { Spacing = 10, Margin = new Thickness(18, 14, 18, 16) };
        heroInfo.Children.Add(_heroTitle);
        heroInfo.Children.Add(_heroDesc);
        var heroButtons = Ui.HRow();
        heroButtons.Children.Add(_heroPlay);
        heroButtons.Children.Add(_heroDetails);
        heroInfo.Children.Add(heroButtons);

        var heroBorder = Ui.Box(new StackPanel
        {
            Children =
            {
                new Border { Height = 220, ClipToBounds = true, Child = _heroImage },
                heroInfo
            }
        }, Ui.Panel, new Thickness(0), 14, new Thickness(0, 0, 0, 6), Ui.Line);

        _root.Children.Add(header);
        _root.Children.Add(heroBorder);
        _root.Children.Add(_status);
        _root.Children.Add(_continueSection);
        _root.Children.Add(_collectionPanel);
        _root.Children.Add(_catalogPanel);
        Content = Ui.PageScroll(_root);

        Loaded += (_, _) => _ = LoadAsync(false);
        CollectionService.Instance.CollectionsChanged += OnCollectionsChanged;
    }

    private void OnCollectionsChanged(object sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (VisualRoot == null)
            {
                CollectionService.Instance.CollectionsChanged -= OnCollectionsChanged;
                return;
            }
            if (!IsLoaded) return;
            _ = RefreshCollectionsAsync();
        });
    }

    private async Task RefreshCollectionsAsync()
    {
        try
        {
            var collections = await CollectionService.Instance.GetCollectionsAsync(false);
            RenderCollections(collections);
        }
        catch
        {
        }
    }

    private void RenderCollections(List<NuvioCollection> collections)
    {
        Ui.Clear(_collectionPanel);
        var ordered = (collections ?? new List<NuvioCollection>())
            .Where(c => c != null && c.Folders != null && c.Folders.Count > 0)
            .OrderByDescending(c => c.PinToTop)
            .ToList();
        if (ordered.Count == 0) return;

        foreach (var collection in ordered)
        {
            _collectionPanel.Children.Add(Ui.Label(collection.Title, 20, true));
            var row = Ui.HRow(12);
            foreach (var folder in collection.Folders)
            {
                var capturedCollection = collection;
                var capturedFolder = folder;
                row.Children.Add(CollectionFolderCard(capturedCollection, capturedFolder));
            }
            _collectionPanel.Children.Add(Ui.HScroll(row));
        }
    }

    private Control CollectionFolderCard(NuvioCollection collection, NuvioCollectionFolder folder)
    {
        double width = folder.CardWidth;
        double height = folder.CardHeight;
        var grid = new Grid();

        grid.Children.Add(new TextBlock
        {
            Text = folder.DisplayFallback,
            FontSize = 44,
            Foreground = new SolidColorBrush(Color.Parse("#55FFFFFF")),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });

        if (!string.IsNullOrWhiteSpace(folder.CoverImageUrl))
            grid.Children.Add(Ui.Poster(folder.CoverImageUrl, width, height));

        if (!folder.HideTitle && !string.IsNullOrWhiteSpace(folder.Title))
        {
            var titleBorder = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#CC0D0D0D")),
                Padding = new Thickness(10, 6),
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = Ui.Label(folder.Title, 13, true, maxLines: 1, trim: true)
            };
            grid.Children.Add(titleBorder);
        }

        var border = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Background = Ui.Card,
            Child = grid
        };
        var btn = new Button
        {
            Content = border,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 4, 6),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        btn.Click += (_, _) => _shell.ShowFolder(collection.Id, folder.Id, folder.Title);
        return btn;
    }

    private void OpenHero()
    {
        if (_heroItem == null) return;
        _shell.ShowDetail(new DetailArgs
        {
            Id = _heroItem.Id,
            Type = _heroItem.Type,
            AddonBaseUrl = _heroItem.AddonBaseUrl,
            Preview = _heroItem
        });
    }

    private void RefreshContinueWatching()
    {
        Ui.Clear(_continueSection);
        var items = SettingsService.Instance.GetContinueWatching();
        if (items.Count == 0)
        {
            _continueSection.IsVisible = false;
            return;
        }
        _continueSection.IsVisible = true;
        _continueSection.Children.Add(Ui.Label("Continue Watching", 20, true));
        var row = Ui.HRow();
        foreach (var item in items)
        {
            var card = Ui.PosterCard(item.Backdrop ?? item.Poster, item.Title, item.ResumeSubtitle, () =>
                _shell.ShowDetail(new DetailArgs
                {
                    Id = item.ContentId,
                    Type = item.ContentType
                }), 280, 160);
            row.Children.Add(card);
        }
        _continueSection.Children.Add(Ui.HScroll(row));
    }

    private async Task LoadAsync(bool refresh)
    {
        if (_loading) return;
        _loading = true;
        _status.IsVisible = true;
        _status.Text = "Loading catalogs...";
        try
        {
            RefreshContinueWatching();
            var addons = await AddonService.Instance.GetInstalledAddonsAsync(refresh);
            var collections = await CollectionService.Instance.GetCollectionsAsync(refresh);
            RenderCollections(collections);
            var tasks = new List<Task<CatalogRow>>();
            foreach (var addon in addons.Where(a => a.Enabled))
            {
                foreach (var cat in addon.Catalogs.Where(c => c.IsHomeRequestEligible()))
                {
                    tasks.Add(FetchCatalogAsync(addon, cat));
                }
            }
            if (tasks.Count == 0)
            {
                var fallback = await AddonService.Instance.GetFallbackCatalogAddonAsync();
                if (fallback != null)
                {
                    foreach (var cat in fallback.Catalogs.Where(c => c.IsHomeRequestEligible()).Take(4))
                        tasks.Add(FetchCatalogAsync(fallback, cat));
                }
            }

            var rows = (await Task.WhenAll(tasks)).Where(r => r != null && r.Items.Count > 0).ToList();
            Ui.Clear(_catalogPanel);
            if (rows.Count == 0)
            {
                _status.Text = "No catalogs found. Add a catalog addon in Addons.";
                return;
            }
            _status.IsVisible = false;

            MetaPreview hero = rows.SelectMany(r => r.Items)
                .FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.Background) || !string.IsNullOrWhiteSpace(i.Poster));
            if (hero != null)
            {
                _heroItem = hero;
                _heroTitle.Text = string.IsNullOrWhiteSpace(hero.Name) ? "Featured" : hero.Name;
                _heroDesc.Text = string.IsNullOrWhiteSpace(hero.Description) ? "Ready to stream from your Stremio addons." : hero.Description;
                _heroImage.Source = null;
                RemoteImages.Set(_heroImage, hero.DisplayBackdrop);
            }

            foreach (var row in rows)
            {
                _catalogPanel.Children.Add(Ui.Label(row.Title, 20, true));
                var rowPanel = Ui.HRow();
                foreach (var item in row.Items.Take(20))
                {
                    var captured = item;
                    string sub = string.IsNullOrWhiteSpace(item.ImdbRating) ? item.ReleaseInfo : $"★ {item.ImdbRating}  {item.ReleaseInfo}";
                    rowPanel.Children.Add(Ui.PosterCard(item.Poster, item.Name, sub, () =>
                        _shell.ShowDetail(new DetailArgs
                        {
                            Id = captured.Id,
                            Type = captured.Type,
                            AddonBaseUrl = string.IsNullOrWhiteSpace(captured.AddonBaseUrl) ? row.AddonBaseUrl : captured.AddonBaseUrl,
                            Preview = captured
                        })));
                }
                _catalogPanel.Children.Add(Ui.HScroll(rowPanel));
            }
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] home load failed", ex);
            _status.Text = "Could not load catalogs: " + ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private static async Task<CatalogRow> FetchCatalogAsync(Addon addon, AddonCatalogDescriptor cat)
    {
        try
        {
            return await AddonService.Instance.GetCatalogAsync(addon, cat);
        }
        catch
        {
            return null;
        }
    }
}
