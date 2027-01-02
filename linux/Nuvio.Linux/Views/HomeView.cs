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
    private readonly StackPanel _root = new() { Spacing = 0, Margin = new Thickness(0) };
    private readonly StackPanel _body = new() { Spacing = 24, Margin = new Thickness(92, 22, 44, 44) };
    private readonly StackPanel _continueSection = new() { Spacing = 8, IsVisible = false };
    private readonly StackPanel _collectionPanel = new() { Spacing = 22 };
    private readonly StackPanel _catalogPanel = new() { Spacing = 22 };
    private readonly TextBlock _status;
    private readonly TextBlock _addonNotice = Ui.Label("", 12, false, Ui.Subtle, maxLines: 2, trim: true);
    private bool _skeletonsShown;
    private readonly Image _heroImage = new() { Stretch = Stretch.UniformToFill, Opacity = 0.86, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly Image _heroLogo = new() { Stretch = Stretch.Uniform, MaxHeight = 112, HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false, IsHitTestVisible = false };
    private readonly TextBlock _heroOverline = Ui.Label("FEATURED", 13, true, Brushes.White, wrap: false);
    private readonly TextBlock _heroMeta;
    private readonly TextBlock _heroTitle;
    private readonly TextBlock _heroProgress = Ui.Label("", 13, true, Ui.Accent, wrap: false);
    private readonly TextBlock _heroDesc;
    private readonly Button _heroPlay;
    private readonly Button _heroDetails;
    private readonly Button _refresh;
    private MetaPreview _heroItem;
    private bool _loading;
    private readonly List<MetaPreview> _heroSlides = new();
    private int _heroSlideIndex;
    private DispatcherTimer _heroTimer;
    private readonly StackPanel _heroDots = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private Button _heroPrevButton;
    private Button _heroNextButton;
    private bool _heroHover;
    private readonly Dictionary<int, CatalogRow> _pendingCatalogRows = new();
    private readonly List<int> _renderedCatalogIndexes = new();
    private int _catalogRenderLimit = 10;
    private Button _showMoreCatalogButton;

    public HomeView(MainWindow shell)
    {
        _shell = shell;
        _status = Ui.Label("Loading catalogs...", 14, false, Ui.Muted);
        _heroMeta = Ui.Label("", 14, false, Brushes.White);
        _heroTitle = Ui.Label("Nuvio", 48, true, Brushes.White, wrap: true, maxLines: 2);
        _heroDesc = Ui.Label("Loading your Stremio catalogs...", 15, false,
            new SolidColorBrush(Color.Parse("#FFE6E6E6")), maxLines: 3, trim: true);
        _heroPlay = Ui.Btn("▶  Watch Now", OpenHero, primary: true, width: 170);
        _heroDetails = Ui.Btn("More Info", OpenHero, width: 130);
        _refresh = Ui.Btn("↻ Refresh", () => _ = LoadAsync(true), width: 130);
        _heroProgress.IsVisible = false;

        var heroInfo = new StackPanel
        {
            Spacing = 11,
            MaxWidth = 780,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        heroInfo.Children.Add(_heroLogo);
        heroInfo.Children.Add(_heroTitle);
        heroInfo.Children.Add(_heroMeta);
        heroInfo.Children.Add(_heroProgress);
        heroInfo.Children.Add(_heroDesc);
        var heroButtons = Ui.HRow(10);
        heroButtons.Margin = new Thickness(0, 8, 0, 0);
        heroButtons.Children.Add(_heroPlay);
        heroButtons.Children.Add(_heroDetails);
        heroButtons.Children.Add(_refresh);
        heroInfo.Children.Add(heroButtons);
        _heroDots.Margin = new Thickness(2, 10, 0, 0);
        heroInfo.Children.Add(_heroDots);

        // Left inset clears the floating sidebar rail (16 margin + 58 collapsed /
        // 196 expanded); the hero art itself bleeds to the window's left edge.
        var heroContent = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Margin = new Thickness(92, 30, 44, 34)
        };
        _heroOverline.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetRow(_heroOverline, 0);
        heroContent.Children.Add(_heroOverline);
        Grid.SetRow(heroInfo, 2);
        heroContent.Children.Add(heroInfo);

        var heroBorderBg = new Border { Background = new SolidColorBrush(Color.Parse("#FF171717")), IsHitTestVisible = false };
        var heroGrid = new Grid { ClipToBounds = true };
        heroGrid.Children.Add(heroBorderBg);
        heroGrid.Children.Add(_heroImage);
        heroGrid.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.72, 0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#E60A0A0A"), 0.0),
                    new GradientStop(Color.Parse("#990A0A0A"), 0.42),
                    new GradientStop(Color.Parse("#000A0A0A"), 1.0)
                }
            }
        });
        heroGrid.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 1.0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 0.35, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#FF0D0D0D"), 0.0),
                    new GradientStop(Color.Parse("#B30D0D0D"), 0.5),
                    new GradientStop(Color.Parse("#000D0D0D"), 1.0)
                }
            }
        });
        heroGrid.Children.Add(heroContent);

        _heroPrevButton = Ui.Btn("\u2039", () => ShowSlide(_heroSlideIndex - 1), width: 40);
        _heroPrevButton.HorizontalAlignment = HorizontalAlignment.Right;
        _heroPrevButton.VerticalAlignment = VerticalAlignment.Bottom;
        _heroPrevButton.Margin = new Thickness(0, 0, 104, 34);
        _heroPrevButton.IsVisible = false;
        _heroPrevButton.FontSize = 20;
        _heroPrevButton.ZIndex = 20;
        heroGrid.Children.Add(_heroPrevButton);

        _heroNextButton = Ui.Btn("\u203a", () => ShowSlide(_heroSlideIndex + 1), width: 40);
        _heroNextButton.HorizontalAlignment = HorizontalAlignment.Right;
        _heroNextButton.VerticalAlignment = VerticalAlignment.Bottom;
        _heroNextButton.Margin = new Thickness(0, 0, 52, 34);
        _heroNextButton.IsVisible = false;
        _heroNextButton.FontSize = 20;
        _heroNextButton.ZIndex = 20;
        heroGrid.Children.Add(_heroNextButton);
        heroGrid.PointerEntered += (_, _) => { _heroHover = true; UpdateHeroArrows(); };
        heroGrid.PointerExited += (_, _) => { _heroHover = false; UpdateHeroArrows(); };

        var heroBorder = new Border
        {
            Height = 500,
            Background = new SolidColorBrush(Color.Parse("#FF171717")),
            ClipToBounds = true,
            Child = heroGrid
        };

        _body.Children.Add(_status);
        _body.Children.Add(_addonNotice);
        _body.Children.Add(_continueSection);
        _body.Children.Add(_collectionPanel);
        _body.Children.Add(_catalogPanel);
        _root.Children.Add(heroBorder);
        _root.Children.Add(_body);
        Content = Ui.PageScroll(_root);

        Loaded += (_, _) =>
        {
            SettingsService.Instance.ProgressChanged += OnProgressChanged;
            EnsureHeroTimer();
            _heroTimer?.Start();
            _ = LoadAsync(false);
        };
        Unloaded += (_, _) =>
        {
            SettingsService.Instance.ProgressChanged -= OnProgressChanged;
            CollectionService.Instance.CollectionsChanged -= OnCollectionsChanged;
            _heroTimer?.Stop();
        };
        CollectionService.Instance.CollectionsChanged += OnCollectionsChanged;
    }

    private void OnProgressChanged(object sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (VisualRoot != null && IsLoaded) RefreshContinueWatching();
        });
    }

    private void OnCollectionsChanged(object sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (VisualRoot == null || !IsLoaded) return;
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
        var heading = Ui.Label("Continue watching", 21, true);
        heading.Margin = new Thickness(0, 0, 0, 2);
        _continueSection.Children.Add(heading);
        var row = Ui.HRow(12);
        foreach (var item in items)
        {
            var captured = item;
            var card = Ui.ContinueWatchingCard(captured, () =>
                _shell.ShowDetail(new DetailArgs
                {
                    Id = captured.ContentId,
                    Type = captured.ContentType
                }));
            TitleContextMenus.AttachContinueWatching(card, captured, () =>
                _shell.ShowDetail(new DetailArgs
                {
                    Id = captured.ContentId,
                    Type = captured.ContentType
                }), RefreshContinueWatching);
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
            _pendingCatalogRows.Clear();
            _heroSlides.Clear();
            _heroSlideIndex = 0;
            _renderedCatalogIndexes.Clear();
            _catalogRenderLimit = 10;
            _showMoreCatalogButton = null;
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

        CollectHeroSlides(row);
        _pendingCatalogRows[index] = row;
        PromoteCatalogRows(shownIndexes);
    }

    private void PromoteCatalogRows(List<int> shownIndexes)
    {
        while (_renderedCatalogIndexes.Count < _catalogRenderLimit && _pendingCatalogRows.Count > 0)
        {
            int index = int.MaxValue;
            foreach (var k in _pendingCatalogRows.Keys) if (k < index) index = k;
            var row = _pendingCatalogRows[index];
            _pendingCatalogRows.Remove(index);

            int insertAt = _renderedCatalogIndexes.Count(i => i < index);
            _renderedCatalogIndexes.Insert(insertAt, index);
            if (!shownIndexes.Contains(index)) shownIndexes.Insert(shownIndexes.Count(i => i < index), index);

            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var label = Ui.Label(row.Title, 21, true);
            var seeAll = Ui.SmallBtn("See all \u203a", () => _shell.ShowDiscoverFor(row.AddonBaseUrl, row.CatalogId));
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
                if (string.IsNullOrWhiteSpace(captured.AddonBaseUrl)) captured.AddonBaseUrl = row.AddonBaseUrl;
                string sub = string.IsNullOrWhiteSpace(item.ImdbRating) ? item.ReleaseInfo : $"\u2605 {item.ImdbRating}  {item.ReleaseInfo}";
                var card = Ui.PosterCard(item.Poster, item.Name, sub, () =>
                    _shell.ShowDetail(new DetailArgs
                    {
                        Id = captured.Id,
                        Type = captured.Type,
                        AddonBaseUrl = string.IsNullOrWhiteSpace(captured.AddonBaseUrl) ? row.AddonBaseUrl : captured.AddonBaseUrl,
                        Preview = captured
                    }));
                TitleContextMenus.AttachTitle(card, captured);
                rowPanel.Children.Add(card);
            }

            int childIndex = Math.Min(_catalogPanel.Children.Count, insertAt * 2);
            _catalogPanel.Children.Insert(childIndex, header);
            _catalogPanel.Children.Insert(Math.Min(_catalogPanel.Children.Count, childIndex + 1), Ui.HScroll(rowPanel));
            _status.IsVisible = false;
        }
        UpdateShowMoreCatalogButton(shownIndexes);
    }

    private void UpdateShowMoreCatalogButton(List<int> shownIndexes)
    {
        if (_pendingCatalogRows.Count > 0)
        {
            if (_showMoreCatalogButton == null)
            {
                _showMoreCatalogButton = Ui.Btn($"Show more rows ({_pendingCatalogRows.Count} more)", () =>
                {
                    _catalogRenderLimit += 10;
                    PromoteCatalogRows(shownIndexes);
                }, width: 240);
                _showMoreCatalogButton.HorizontalAlignment = HorizontalAlignment.Left;
            }
            else
            {
                _catalogPanel.Children.Remove(_showMoreCatalogButton);
                _showMoreCatalogButton.Content = $"Show more rows ({_pendingCatalogRows.Count} more)";
            }
            _catalogPanel.Children.Add(_showMoreCatalogButton);
        }
        else if (_showMoreCatalogButton != null)
        {
            _catalogPanel.Children.Remove(_showMoreCatalogButton);
            _showMoreCatalogButton = null;
        }
    }


    private void CollectHeroSlides(CatalogRow row)
    {
        if (row?.Items == null || _heroSlides.Count >= 5) return;
        foreach (var item in row.Items.Take(2))
        {
            if (_heroSlides.Count >= 5) break;
            if (item == null) continue;
            if (string.IsNullOrWhiteSpace(item.Background) && string.IsNullOrWhiteSpace(item.Poster)) continue;
            if (_heroSlides.Any(h => string.Equals(h.Id, item.Id, StringComparison.OrdinalIgnoreCase))) continue;
            _heroSlides.Add(item);
        }
        if (_heroSlides.Count > 0 && _heroSlideIndex == 0 && _heroItem == null)
        {
            ShowSlide(0);
        }
        UpdateHeroDots();
    }

    private void EnsureHeroTimer()
    {
        if (_heroTimer != null) return;
        _heroTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _heroTimer.Tick += (_, _) =>
        {
            if (_heroHover) return;
            if (_heroSlides.Count > 1) ShowSlide(_heroSlideIndex + 1);
        };
    }

    private void ShowSlide(int index)
    {
        if (_heroSlides.Count == 0) return;
        int count = _heroSlides.Count;
        _heroSlideIndex = ((index % count) + count) % count;
        SetHero(_heroSlides[_heroSlideIndex]);
        UpdateHeroDots();
        UpdateHeroArrows();
        RestartHeroTimer();
    }

    private void RestartHeroTimer()
    {
        EnsureHeroTimer();
        _heroTimer?.Stop();
        _heroTimer?.Start();
    }

    private void UpdateHeroArrows()
    {
        bool show = _heroSlides.Count > 1 && _heroHover;
        if (_heroPrevButton != null) _heroPrevButton.IsVisible = show;
        if (_heroNextButton != null) _heroNextButton.IsVisible = show;
    }

    private void UpdateHeroDots()
    {
        Ui.Clear(_heroDots);
        if (_heroSlides.Count < 2) return;
        for (int i = 0; i < _heroSlides.Count; i++)
        {
            int idx = i;
            bool active = i == _heroSlideIndex;
            var dot = Ui.Btn(active ? "\u25cf" : "\u25cb", () => ShowSlide(idx), width: 28);
            dot.FontSize = 10;
            dot.Padding = new Thickness(4, 1);
            _heroDots.Children.Add(dot);
        }
    }

    private void SetHero(MetaPreview hero)
    {
        _heroItem = hero;
        var parts = new List<string>();
        string typeLabel = string.Equals(hero.Type, "series", StringComparison.OrdinalIgnoreCase) ? "Series"
            : (string.Equals(hero.Type, "movie", StringComparison.OrdinalIgnoreCase) ? "Film"
            : (string.IsNullOrWhiteSpace(hero.Type) ? "Featured" : hero.Type));
        parts.Add(typeLabel);
        if (hero.Genres != null)
        {
            foreach (var genre in hero.Genres.Where(g => !string.IsNullOrWhiteSpace(g)).Take(2))
                parts.Add(genre);
        }
        if (!string.IsNullOrWhiteSpace(hero.Runtime)) parts.Add(hero.Runtime);
        if (!string.IsNullOrWhiteSpace(hero.ReleaseInfo)) parts.Add(hero.ReleaseInfo);
        _heroMeta.Text = string.Join("  •  ", parts);
        _heroTitle.Text = string.IsNullOrWhiteSpace(hero.Name) ? "Featured" : hero.Name;
        _heroLogo.IsVisible = false;
        _heroLogo.Source = null;
        _heroTitle.IsVisible = true;
        _ = LoadHeroLogoAsync(hero);
        _heroDesc.Text = string.IsNullOrWhiteSpace(hero.Description)
            ? "Ready to stream from your Stremio addons."
            : hero.Description;

        _heroProgress.IsVisible = false;
        try
        {
            var progress = SettingsService.Instance.WatchProgress
                .Where(p => p != null && string.Equals(p.ContentId, hero.Id, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.LastWatchedUtc)
                .FirstOrDefault();
            if (progress != null && progress.DurationMs > 0 && progress.PositionMs > 0 && !progress.IsCompleted)
            {
                _heroProgress.Text = "◷  " + progress.TimeLeftLabel.ToUpperInvariant();
                _heroProgress.IsVisible = true;
            }
        }
        catch
        {
        }
        _heroImage.Source = null;
        RemoteImages.Set(_heroImage, hero.DisplayBackdrop, 1920);
    }

    private async Task LoadHeroLogoAsync(MetaPreview hero)
    {
        if (hero == null || string.IsNullOrWhiteSpace(hero.Logo)) return;
        try
        {
            var bmp = await RemoteImages.LoadAsync(hero.Logo, 800);
            Dispatcher.UIThread.Post(() =>
            {
                if (bmp == null || !ReferenceEquals(_heroItem, hero)) return;
                _heroLogo.Source = bmp;
                _heroLogo.IsVisible = true;
                _heroTitle.IsVisible = false;
            });
        }
        catch
        {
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
