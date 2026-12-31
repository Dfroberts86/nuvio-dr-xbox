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
    private readonly TextBlock _addonNotice = Ui.Label("", 12, false, Ui.Subtle, maxLines: 2, trim: true);
    private bool _skeletonsShown;
    private readonly Image _heroImage = new() { Stretch = Stretch.UniformToFill, Opacity = 0.65, IsHitTestVisible = false };
    private readonly TextBlock _heroMeta;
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
        _heroMeta = Ui.Label("FEATURED", 14, true, Ui.Accent);
        _heroTitle = Ui.Label("Nuvio", 38, true, wrap: true, maxLines: 2);
        _heroDesc = Ui.Label("Loading your Stremio catalogs...", 15, false,
            new SolidColorBrush(Color.Parse("#FFCCCCCC")), maxLines: 3, trim: true);
        _heroPlay = Ui.Btn("▶  Watch Now", OpenHero, primary: true, width: 180);
        _heroDetails = Ui.Btn("More Info", OpenHero, width: 140);
        _refresh = Ui.Btn("↻ Refresh", () => _ = LoadAsync(true), width: 140);

        var heroInfo = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 620,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        heroInfo.Children.Add(_heroMeta);
        heroInfo.Children.Add(_heroTitle);
        heroInfo.Children.Add(_heroDesc);
        var heroButtons = Ui.HRow(14);
        heroButtons.Margin = new Thickness(0, 8, 0, 0);
        heroButtons.Children.Add(_heroPlay);
        heroButtons.Children.Add(_heroDetails);
        heroButtons.Children.Add(_refresh);
        heroInfo.Children.Add(heroButtons);

        var heroContent = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Margin = new Thickness(36, 28, 36, 28)
        };
        Grid.SetRow(heroInfo, 1);
        heroContent.Children.Add(heroInfo);

        var heroGrid = new Grid();
        heroGrid.Children.Add(_heroImage);
        heroGrid.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#EE0D0D0D"), 0.0),
                    new GradientStop(Color.Parse("#BB0D0D0D"), 0.45),
                    new GradientStop(Color.Parse("#220D0D0D"), 1.0)
                }
            }
        });
        heroGrid.Children.Add(heroContent);

        var heroBorder = new Border
        {
            Height = 380,
            CornerRadius = new CornerRadius(16),
            ClipToBounds = true,
            Background = new SolidColorBrush(Color.Parse("#FF241A1A")),
            BorderBrush = new SolidColorBrush(Color.Parse("#22FFFFFF")),
            BorderThickness = new Thickness(1),
            Child = heroGrid
        };

        _root.Children.Add(heroBorder);
        _root.Children.Add(_status);
        _root.Children.Add(_addonNotice);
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

        const int maxCollections = 4;
        const int maxFolders = 12;
        bool overflow = ordered.Count > maxCollections || ordered.Any(c => c.Folders.Count > maxFolders);
        if (overflow)
        {
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            header.Children.Add(Ui.Label("Collections", 20, true));
            var browse = Ui.SmallBtn("Browse all collections ›", () => _shell.ShowCollections());
            Grid.SetColumn(browse, 1);
            header.Children.Add(browse);
            _collectionPanel.Children.Add(header);
        }
        foreach (var collection in ordered.Take(maxCollections))
        {
            if (!overflow) _collectionPanel.Children.Add(Ui.Label(collection.Title, 20, true));
            else _collectionPanel.Children.Add(Ui.Label(collection.Title, 16, true, Ui.Muted));
            var row = Ui.HRow(12);
            foreach (var folder in collection.Folders.Take(maxFolders))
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
            var addonErrors = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
            var addons = await AddonService.Instance.GetInstalledAddonsAsync(refresh, addonErrors);
            if (addonErrors.Count > 0)
            {
                var parts = addonErrors.Take(3).Select(kv =>
                {
                    string name;
                    try { name = new Uri(SettingsService.CanonicalizeAddonUrl(kv.Key)).Host; }
                    catch { name = "Addon"; }
                    return $"{name}: {kv.Value}";
                });
                _addonNotice.Text = $"{addonErrors.Count} addon(s) unavailable — " + string.Join("  ·  ", parts);
                _addonNotice.IsVisible = true;
            }
            else
            {
                _addonNotice.IsVisible = false;
            }
            var collections = await CollectionService.Instance.GetCollectionsAsync(refresh);
            RenderCollections(collections);
            var tasks = new List<Task<CatalogRow>>();
            var homeSpecs = new List<(Addon Addon, AddonCatalogDescriptor Catalog)>();
            foreach (var addon in addons.Where(a => a.Enabled))
            {
                foreach (var cat in addon.Catalogs.Where(c => c.IsHomeRequestEligible()))
                {
                    homeSpecs.Add((addon, cat));
                }
            }
            int homeLimit = SettingsService.Instance.Settings.HomeCatalogLimit;
            if (homeLimit > 0)
            {
                homeLimit = Math.Max(1, Math.Min(200, homeLimit));
                if (homeSpecs.Count > homeLimit)
                    homeSpecs = homeSpecs.Take(homeLimit).ToList();
            }
            foreach (var spec in homeSpecs)
                tasks.Add(FetchCatalogAsync(spec.Addon, spec.Catalog));
            if (tasks.Count == 0)
            {
                var fallback = await AddonService.Instance.GetFallbackCatalogAddonAsync();
                if (fallback != null)
                {
                    foreach (var cat in fallback.Catalogs.Where(c => c.IsHomeRequestEligible()).Take(4))
                        tasks.Add(FetchCatalogAsync(fallback, cat));
                }
            }

            // Progressive rendering: insert each catalog row as soon as it
            // arrives (in its original order) rather than waiting for the
            // slowest catalog/addon. Show skeleton rows while the first rows load.
            Ui.Clear(_catalogPanel);
            if (tasks.Count > 0) ShowSkeletons();
            var shownIndexes = new List<int>();
            var heroState = new bool[1];
            var rowTasks = new List<Task>();
            for (int i = 0; i < tasks.Count; i++)
            {
                int index = i;
                rowTasks.Add(ShowCatalogRowWhenReadyAsync(tasks[index], index, shownIndexes, heroState));
            }
            await Task.WhenAll(rowTasks);

            if (shownIndexes.Count == 0)
            {
                var fallback = await AddonService.Instance.GetFallbackCatalogAddonAsync();
                if (fallback != null)
                {
                    var fbTasks = fallback.Catalogs
                        .Where(c => c.IsHomeRequestEligible())
                        .Take(4)
                        .Select(cat => FetchCatalogAsync(fallback, cat))
                        .ToList();
                    var fbRowTasks = new List<Task>();
                    for (int i = 0; i < fbTasks.Count; i++)
                    {
                        int index = i;
                        fbRowTasks.Add(ShowCatalogRowWhenReadyAsync(fbTasks[index], index, shownIndexes, heroState));
                    }
                    await Task.WhenAll(fbRowTasks);
                }
            }

            if (shownIndexes.Count == 0)
            {
                Ui.Clear(_catalogPanel);
                _skeletonsShown = false;
                _status.IsVisible = true;
                _status.Text = "No catalogs found. Add a catalog addon in Addons.";
            }
            else
            {
                _status.IsVisible = false;
            }
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] home load failed", ex);
            _status.IsVisible = true;
            _status.Text = "Could not load catalogs: " + ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task ShowCatalogRowWhenReadyAsync(
        Task<CatalogRow> catalogTask, int index,
        List<int> shownIndexes, bool[] heroState)
    {
        CatalogRow row = null;
        try { row = await catalogTask; } catch { }
        if (row == null || row.Items == null || row.Items.Count == 0) return;
        await Dispatcher.UIThread.InvokeAsync(() =>
            AddCatalogRowToPanel(row, index, shownIndexes, heroState));
    }

    private void ShowSkeletons()
    {
        _skeletonsShown = true;
        for (int r = 0; r < 3; r++)
        {
            var row = new StackPanel { Spacing = 8 };
            row.Children.Add(Ui.Skeleton(170, 22, 6));
            var cards = new WrapPanel { Orientation = Orientation.Horizontal };
            for (int c = 0; c < 6; c++) cards.Children.Add(Ui.Skeleton(170, 250));
            row.Children.Add(cards);
            _catalogPanel.Children.Add(row);
        }
    }

    private void AddCatalogRowToPanel(
        CatalogRow row, int index,
        List<int> shownIndexes, bool[] heroState)
    {
        if (VisualRoot == null) return;
        if (_skeletonsShown)
        {
            Ui.Clear(_catalogPanel);
            _skeletonsShown = false;
        }

        int insertAt = shownIndexes.Count(i => i < index);
        shownIndexes.Insert(insertAt, index);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var label = Ui.Label(row.Title, 20, true);
        var seeAll = Ui.SmallBtn("See all ›", () => _shell.ShowDiscoverFor(row.AddonBaseUrl, row.CatalogId));
        seeAll.Margin = new Thickness(0);
        seeAll.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 0);
        Grid.SetColumn(seeAll, 1);
        header.Children.Add(label);
        header.Children.Add(seeAll);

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

        int childIndex = Math.Min(_catalogPanel.Children.Count, insertAt * 2);
        _catalogPanel.Children.Insert(childIndex, header);
        _catalogPanel.Children.Insert(Math.Min(_catalogPanel.Children.Count, childIndex + 1), Ui.HScroll(rowPanel));
        _status.IsVisible = false;

        if (!heroState[0])
        {
            var hero = row.Items.FirstOrDefault(i =>
                !string.IsNullOrWhiteSpace(i.Background) || !string.IsNullOrWhiteSpace(i.Poster));
            if (hero != null)
            {
                heroState[0] = true;
                SetHero(hero);
            }
        }
    }

    private void SetHero(MetaPreview hero)
    {
        _heroItem = hero;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(hero.ReleaseInfo)) parts.Add(hero.ReleaseInfo);
        if (!string.IsNullOrWhiteSpace(hero.ImdbRating)) parts.Add("★ " + hero.ImdbRating);
        if (!string.IsNullOrWhiteSpace(hero.DisplayGenres)) parts.Add(hero.DisplayGenres);
        string fallbackType = string.IsNullOrWhiteSpace(hero.Type) ? "FEATURED" : hero.Type.ToUpperInvariant();
        _heroMeta.Text = parts.Count > 0 ? string.Join("  •  ", parts) : fallbackType;
        _heroTitle.Text = string.IsNullOrWhiteSpace(hero.Name) ? "Featured" : hero.Name;
        _heroDesc.Text = string.IsNullOrWhiteSpace(hero.Description)
            ? "Ready to stream from your Stremio addons."
            : hero.Description;
        _heroImage.Source = null;
        RemoteImages.Set(_heroImage, hero.DisplayBackdrop);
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
