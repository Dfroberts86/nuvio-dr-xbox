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
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed partial class HomePage : Page
    {
        private MetaPreview _heroItem;
        private readonly List<MetaPreview> _heroSlides = new List<MetaPreview>();
        private int _heroSlideIndex;
        private DispatcherTimer _heroTimer;
        private bool _heroPointerOver;
        private ObservableCollection<CatalogRow> _rows = new ObservableCollection<CatalogRow>();
        private ObservableCollection<CatalogRow> _displayRows;
        private int _rehydrateGeneration;
        private List<NuvioCollection> _collections = new List<NuvioCollection>();
        private bool _collectionsDirty;
        private const int MaxHomeCollections = 4;
        private const int MaxHomeFoldersPerCollection = 12;
        private BitmapImage _heroBitmap;
        private string _heroBitmapUrl;
        private bool _releasedForBackground;
        public static HomePage Instance { get; private set; }
        private bool _hasLoadedOnce;
        private bool _isActive;
        private bool _needsReload;
        private int _loadGeneration;
        private string _focusedCwKey;
        private string _focusedCatalogId;

        private static string CwKey(WatchProgressItem item)
            => item == null ? null : $"{item.ContentId}|{item.VideoId}";

        private string CaptureFocusedCwKey()
        {
            try
            {
                var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as FrameworkElement;
                return CwKey(focused?.DataContext as WatchProgressItem);
            }
            catch { return null; }
        }

        private void CaptureFocusedKeys()
        {
            try
            {
                var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as FrameworkElement;
                if (focused?.DataContext is WatchProgressItem cw) _focusedCwKey = CwKey(cw);
                else if (focused?.DataContext is MetaPreview mp) _focusedCatalogId = mp.Id;
            }
            catch { }
        }

        public HomePage()
        {
            InitializeComponent();
            Instance = this;
            if (DiagFlags.DisableHomeCache)
            {
                this.NavigationCacheMode = Windows.UI.Xaml.Navigation.NavigationCacheMode.Disabled;
            }
            if (HeroContainer != null)
            {
                HeroContainer.PointerEntered += (s, e) => { _heroPointerOver = true; };
                HeroContainer.PointerExited += (s, e) => { _heroPointerOver = false; };
            }
            SettingsService.Instance.AddonsChanged += OnAddonsChanged;
            SettingsService.Instance.ProgressChanged += OnProgressChanged;
            SettingsService.Instance.LibraryChanged += OnLibraryChanged;
            CollectionService.Instance.CollectionsChanged += OnCollectionsChanged;
        }

        private async void OnCollectionsChanged(object sender, EventArgs e)
        {
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                {
                    try
                    {
                        var collections = await CollectionService.Instance.GetCollectionsAsync(false);
                        _collections = collections ?? new List<NuvioCollection>();
                        if (_isActive)
                        {
                            ApplyCollectionsToUi();
                        }
                        else
                        {
                            _collectionsDirty = true;
                        }
                    }
                    catch (Exception ex) { Services.P2PDiagnostics.LogException("[home] OnCollectionsChanged apply", ex); }
                });
            }
            catch (Exception ex) { Services.P2PDiagnostics.LogException("[home] OnCollectionsChanged", ex); }
        }

        private void ApplyCollectionsToUi()
        {
            try
            {
                var ordered = (_collections ?? new List<NuvioCollection>())
                    .Where(c => c != null && c.Folders != null && c.Folders.Count > 0)
                    .OrderByDescending(c => c.PinToTop)
                    .ToList();
                bool overflow = ordered.Count > MaxHomeCollections
                    || ordered.Any(c => c.Folders.Count > MaxHomeFoldersPerCollection);
                var preview = ordered.Take(MaxHomeCollections)
                    .Select(c => new NuvioCollection
                    {
                        Id = c.Id,
                        Title = c.Title,
                        BackdropImageUrl = c.BackdropImageUrl,
                        PinToTop = c.PinToTop,
                        ShowAllTab = c.ShowAllTab,
                        ViewMode = c.ViewMode,
                        FocusGlowEnabled = c.FocusGlowEnabled,
                        Folders = c.Folders.Take(MaxHomeFoldersPerCollection).ToList()
                    })
                    .ToList();
                CollectionRowsControl.ItemsSource = preview.Count > 0 ? preview : null;
                CollectionRowsControl.Visibility = preview.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (AllCollectionsButton != null)
                    AllCollectionsButton.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
                _collectionsDirty = false;
            }
            catch
            {
            }
        }

        private void RestoreCollectionsUi()
        {
            if (_collectionsDirty)
            {
                _ = ReloadCollectionsAfterChangeAsync();
                return;
            }
            ApplyCollectionsToUi();
        }

        private async Task ReloadCollectionsAfterChangeAsync()
        {
            try
            {
                var collections = await CollectionService.Instance.GetCollectionsAsync(false);
                _collections = collections ?? new List<NuvioCollection>();
                if (_isActive) ApplyCollectionsToUi();
            }
            catch { }
        }

        private async void OnAddonsChanged(object sender, EventArgs e)
        {
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                {
                    if (_isActive)
                    {
                        _needsReload = false;
                        await LoadHomeAsync(true);
                    }
                    else
                    {
                        _needsReload = true;
                    }
                });
            }
            catch (Exception ex) { Services.P2PDiagnostics.LogException("[home] OnAddonsChanged", ex); }
        }

        private async void OnProgressChanged(object sender, EventArgs e)
        {
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, RefreshContinueWatching);
            }
            catch (Exception ex) { Services.P2PDiagnostics.LogException("[home] OnProgressChanged", ex); }
        }

        private async void OnLibraryChanged(object sender, EventArgs e)
        {
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, RefreshLibraryBadges);
            }
            catch (Exception ex) { Services.P2PDiagnostics.LogException("[home] OnLibraryChanged", ex); }
        }

        private void RefreshLibraryBadges()
        {
            IEnumerable<CatalogRow> rows = _rows;
            if ((rows == null || !rows.Any()) && CatalogRowsControl.ItemsSource is IEnumerable<CatalogRow> current)
                rows = current;
            if (rows == null) return;
            foreach (var row in rows)
                foreach (var item in row.Items)
                    item.RefreshLibraryBadge();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _isActive = true;
            EnsureHeroTimer();
            _heroTimer?.Start();
            Services.P2PDiagnostics.Log(
                $"[home] navigatedTo mode={e.NavigationMode} hasLoaded={_hasLoadedOnce} needsReload={_needsReload}");
            if (DiagFlags.SkipHomeContent)
            {
                Services.P2PDiagnostics.Log("[home] SkipHomeContent flag active - leaving Home content empty");
                StartDefaultHeroFocus();
                return;
            }
            RefreshContinueWatching();
            Services.P2PDiagnostics.Log("[home] cw refreshed");
            if (!_hasLoadedOnce || _needsReload)
            {
                bool force = _needsReload;
                _hasLoadedOnce = true;
                _needsReload = false;
                Services.P2PDiagnostics.Log($"[home] LoadHomeAsync start force={force}");
                await LoadHomeAsync(force);
                Services.P2PDiagnostics.Log("[home] LoadHomeAsync done");
            }
            else if (CatalogRowsControl.ItemsSource == null)
            {
                // The page instance is cached, but its heavy visual tree (templates,
                // decoded bitmaps) is released on leave. Rehydrate collections first,
                // then add the cached catalog rows a few at a time so XAML/image
                // decoding doesn't spike all at once (which crashed on return).
                _ = RehydrateCachedHomeAsync(e.NavigationMode == NavigationMode.Back);
            }
            // Only restore the previously focused item when returning via Back;
            // sidebar/section navigation keeps the default hero focus.
            bool restored = e.NavigationMode == NavigationMode.Back && RestoreHomeFocus();
            Services.P2PDiagnostics.Log($"[home] restoreFocus restored={restored}");
            if (!restored)
            {
                StartDefaultHeroFocus();
            }
        }

        private async Task RehydrateCachedHomeAsync(bool restoreFocusOnComplete)
        {
            int gen = ++_rehydrateGeneration;
            var cachedRows = _rows.ToList();
            var displayRows = new ObservableCollection<CatalogRow>();
            _displayRows = displayRows;
            CatalogRowsControl.ItemsSource = displayRows;
            RefreshLibraryBadges();
            RestoreCollectionsUi();
            if (_heroItem != null) SetHero(_heroItem);
            Services.P2PDiagnostics.Log($"[home] rehydrated cached rows={cachedRows.Count} hero={_heroItem != null}");
            Services.P2PDiagnostics.LogMemory("[home] rehydrated");
            try
            {
                // Let the collections row realize and settle before streaming in
                // the catalog rows.
                await Task.Delay(40);
                for (int i = 0; i < cachedRows.Count; i++)
                {
                    if (gen != _rehydrateGeneration || !_isActive) return;
                    var row = cachedRows[i];
                    if (row != null && !displayRows.Contains(row))
                        displayRows.Add(row);
                    if ((i & 1) == 1)
                        await Task.Delay(35);
                }
                if (gen != _rehydrateGeneration || !_isActive) return;
                Services.P2PDiagnostics.Log($"[home] staged rehydrate complete rows={displayRows.Count}");
                if (restoreFocusOnComplete
                    && !string.IsNullOrWhiteSpace(_focusedCatalogId)
                    && ReferenceEquals(Windows.UI.Xaml.Input.FocusManager.GetFocusedElement(), HeroPlayButton))
                {
                    RestoreCatalogFocus(_focusedCatalogId);
                }
            }
            catch (Exception ex)
            {
                Services.P2PDiagnostics.LogException("[home] staged rehydrate failed", ex);
            }
        }

        private void StartDefaultHeroFocus()
        {
            bool focused = false;
            try { focused = HeroPlayButton.Focus(FocusState.Programmatic); } catch { }
            Services.P2PDiagnostics.Log($"[home] default hero focus={focused}");
            if (focused) return;

            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                try
                {
                    if (!_isActive || !ShouldRetryDefaultHeroFocus()) return;
                    try { UpdateLayout(); } catch { }
                    bool ok = HeroPlayButton.Focus(FocusState.Programmatic);
                    Services.P2PDiagnostics.Log($"[home] default hero focus retry1={ok}");
                    if (!ok) _ = RetryDefaultHeroFocusAfterDelay();
                }
                catch { }
            });
        }

        private async Task RetryDefaultHeroFocusAfterDelay()
        {
            try
            {
                await Task.Delay(80);
                if (!_isActive || !ShouldRetryDefaultHeroFocus()) return;
                try { UpdateLayout(); } catch { }
                bool ok = HeroPlayButton.Focus(FocusState.Programmatic);
                Services.P2PDiagnostics.Log($"[home] default hero focus retry2={ok}");
            }
            catch { }
        }

        private bool ShouldRetryDefaultHeroFocus()
        {
            try
            {
                var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
                if (focused == null) return true;
                if (ReferenceEquals(focused, HeroPlayButton)) return true;
                // If focus already moved to a real control inside Home (user acted), leave it.
                return !IsDescendantOf(focused, this);
            }
            catch
            {
                return true;
            }
        }

        internal void ReleaseVisualsForBackground()
        {
            try
            {
                if (!_isActive || _releasedForBackground) return;
                _rehydrateGeneration++;
                _displayRows = null;
                CatalogRowsControl.ItemsSource = null;
                CollectionRowsControl.ItemsSource = null;
                ContinueWatchingList.ItemsSource = null;
                HeroBackdropImage.Source = null;
                HeroLogoImage.Source = null;
                _heroBitmap = null;
                _heroBitmapUrl = null;
                SafeImageSourceConverter.ClearCache();
                _releasedForBackground = true;
                Services.P2PDiagnostics.Log("[home] released visuals for background");
                Services.P2PDiagnostics.LogMemory("[home] background release");
            }
            catch (Exception ex)
            {
                Services.P2PDiagnostics.LogException("[home] background release failed", ex);
            }
        }

        internal void RehydrateAfterBackground()
        {
            if (!_isActive || !_releasedForBackground) return;
            _releasedForBackground = false;
            try
            {
                if (DiagFlags.SkipHomeContent)
                {
                    Services.P2PDiagnostics.Log("[home] SkipHomeContent active; skipping resume rehydrate");
                    return;
                }
                RefreshContinueWatching();
                if (CatalogRowsControl.ItemsSource == null && (_rows.Count > 0 || _heroItem != null))
                {
                    if (_rows.Count > 0)
                    {
                        _ = RehydrateCachedHomeAsync(restoreFocusOnComplete: true);
                    }
                    else if (_heroItem != null)
                    {
                        SetHero(_heroItem);
                    }
                }
                Services.P2PDiagnostics.Log($"[home] rehydrated after resume rows={_rows.Count}");
                Services.P2PDiagnostics.LogMemory("[home] resume rehydrated");
                if (!RestoreHomeFocus())
                {
                    StartDefaultHeroFocus();
                }
            }
            catch (Exception ex)
            {
                Services.P2PDiagnostics.LogException("[home] resume rehydrate failed", ex);
            }
        }

        private bool RestoreHomeFocus()
        {
            if (!string.IsNullOrWhiteSpace(_focusedCwKey) && RestoreCwFocus(_focusedCwKey))
                return true;
            if (!string.IsNullOrWhiteSpace(_focusedCatalogId) && RestoreCatalogFocus(_focusedCatalogId))
                return true;
            return false;
        }

        private bool RestoreCwFocus(string key)
        {
            return FocusListItemByKey(ContinueWatchingList, key, item => CwKey(item as WatchProgressItem) == key);
        }

        private bool FocusListItemByKey(ListView list, string key, Func<object, bool> matches)
        {
            if (list?.ItemsSource == null || string.IsNullOrWhiteSpace(key)) return false;
            object target = null;
            foreach (var item in (System.Collections.IEnumerable)list.ItemsSource)
            {
                if (matches(item)) { target = item; break; }
            }
            if (target == null) return false;
            list.ScrollIntoView(target);
            var container = list.ContainerFromItem(target) as Control;
            if (container != null)
            {
                container.Focus(FocusState.Programmatic);
                return true;
            }
            // Virtualized item wasn't realized yet; retry once after scroll/layout,
            // but only if the user hasn't deliberately moved focus elsewhere meanwhile.
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                try
                {
                    Services.P2PDiagnostics.Log("[home] deferred focus retry start");
                    var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
                    bool focusStillInitial = focused == null
                        || focused == HeroPlayButton
                        || IsDescendantOf(focused, list);
                    if (!focusStillInitial) return;
                    list.ScrollIntoView(target);
                    (list.ContainerFromItem(target) as Control)?.Focus(FocusState.Programmatic);
                }
                catch { }
            });
            return true;
        }

        private static bool IsDescendantOf(DependencyObject child, DependencyObject parent)
        {
            while (child != null)
            {
                if (child == parent) return true;
                child = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(child);
            }
            return false;
        }

        private bool RestoreCatalogFocus(string itemId)
        {
            var listViews = new List<ListView>();
            CollectListViews(CatalogRowsControl, listViews);
            foreach (var lv in listViews)
            {
                if (FocusListItemByKey(lv, itemId, item => (item as MetaPreview)?.Id == itemId))
                    return true;
            }
            return false;
        }

        private static void CollectListViews(DependencyObject root, List<ListView> results)
        {
            if (root == null) return;
            if (root is ListView lv) results.Add(lv);
            int count = Windows.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
                CollectListViews(Windows.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i), results);
        }


        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            CaptureFocusedKeys();
            _isActive = false;
            _heroTimer?.Stop();
            base.OnNavigatedFrom(e);

            if (DiagFlags.KeepHomeVisualsOnLeave)
            {
                Services.P2PDiagnostics.Log("[home] keep visuals flag active — skipping release");
                Services.P2PDiagnostics.LogMemory("[home] leave kept");
                return;
            }

            // Data-only cache: drop list containers, templates and decoded artwork
            // while another page is current. The small hero bitmap is reused across
            // returns (avoids a ~450 ms re-decode each time) and dropped on background.
            try
            {
                _rehydrateGeneration++;
                _displayRows = null;
                CatalogRowsControl.ItemsSource = null;
                CollectionRowsControl.ItemsSource = null;
                ContinueWatchingList.ItemsSource = null;
                HeroBackdropImage.Source = null;
            }
            catch { }
            SafeImageSourceConverter.ClearCache();
            Services.P2PDiagnostics.Log("[home] released visuals (cached data kept)");
            Services.P2PDiagnostics.LogMemory("[home] leave released");
            Services.P2PDiagnostics.TrimMemoryIfUnderPressure("[home] leave", includeMedium: true);
        }

        private void RefreshContinueWatching()
        {
            if (!_isActive) return;
            // Only restore if focus was actually on a CW card when the list was
            // replaced; never steal focus from elsewhere on a background refresh.
            string focusedKey = CaptureFocusedCwKey();
            var items = SettingsService.Instance.GetContinueWatching();
            UpdateHeroProgress();
            if (items.Count > 0)
            {
                ContinueWatchingList.ItemsSource = items;
                ContinueWatchingSection.Visibility = Visibility.Visible;
                // Keep focus on the same card even if progress moved it (e.g. to the
                // front after autoplay) and the row was replaced underneath focus.
                if (!string.IsNullOrWhiteSpace(focusedKey))
                    RestoreCwFocus(focusedKey);
            }
            else
            {
                ContinueWatchingList.ItemsSource = null;
                ContinueWatchingSection.Visibility = Visibility.Collapsed;
            }
        }

        private async Task LoadHomeAsync(bool forceRefresh)
        {
            int gen = ++_loadGeneration;
            _rehydrateGeneration++;
            _displayRows = null;
            LoadingPanel.Visibility = Visibility.Visible;
            try
            {
                var addons = await AddonService.Instance.GetInstalledAddonsAsync(forceRefresh);
                if (gen != _loadGeneration) return;

                _collections = (await CollectionService.Instance.GetCollectionsAsync(forceRefresh))
                    ?? new List<NuvioCollection>();
                if (gen != _loadGeneration) return;

                var homeSpecs = new List<(Addon Addon, AddonCatalogDescriptor Catalog)>();
                foreach (var addon in addons.Where(a => a.Enabled))
                {
                    // Multi-row catalog addons (e.g. Ultra MAX) mark Discover-only
                    // rows with showInHome=false / required extras; keep every
                    // Home-eligible catalog instead of silently dropping rows
                    // after the first four.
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
                var catalogTasks = homeSpecs
                    .Select(spec => FetchCatalogSafeAsync(spec.Addon, spec.Catalog))
                    .ToList();

                // If none of the enabled addons provide catalogs (e.g. only stream addons like Torrentio),
                // automatically fall back to Cinemeta so Home always has Movies & Series catalogs.
                if (catalogTasks.Count == 0)
                {
                    var fallback = await AddonService.Instance.GetFallbackCatalogAddonAsync();
                    if (fallback != null)
                    {
                foreach (var cat in fallback.Catalogs.Where(c => c.IsHomeRequestEligible()).Take(4))
                        {
                            catalogTasks.Add(FetchCatalogSafeAsync(fallback, cat));
                        }
                    }
                }

                // Progressive rendering: show each catalog row as soon as it
                // arrives (in its original position) instead of waiting for
                // the slowest catalog of the slowest addon. With a multi-row
                // addon like Ultra MAX the all-or-nothing wait was seconds.
                _rows = new ObservableCollection<CatalogRow>();
                if (gen == _loadGeneration) { _heroSlides.Clear(); _heroSlideIndex = 0; }
                if (_isActive)
                {
                    CatalogRowsControl.ItemsSource = _rows;
                    ApplyCollectionsToUi();
                }

                var shownIndexes = new List<int>();
                var heroState = new bool[1];
                var rowTasks = new List<Task>();
                for (int i = 0; i < catalogTasks.Count; i++)
                {
                    int index = i;
                    rowTasks.Add(ShowHomeRowWhenReadyAsync(
                        catalogTasks[index], index, gen, shownIndexes, heroState));
                }
                await Task.WhenAll(rowTasks);

                if (gen != _loadGeneration) return;

                if (_rows.Count == 0)
                {
                    var fallback = await AddonService.Instance.GetFallbackCatalogAddonAsync();
                    if (fallback != null && gen == _loadGeneration)
                    {
                        var fbTasks = fallback.Catalogs
                            .Where(c => c.IsHomeRequestEligible())
                            .Take(4)
                            .Select(cat => FetchCatalogSafeAsync(fallback, cat))
                            .ToList();
                        var fbShown = new List<int>();
                        var fbRowTasks = new List<Task>();
                        for (int i = 0; i < fbTasks.Count; i++)
                        {
                            int index = i;
                            fbRowTasks.Add(ShowHomeRowWhenReadyAsync(
                                fbTasks[index], index, gen, fbShown, heroState));
                        }
                        await Task.WhenAll(fbRowTasks);
                    }
                }

                if (gen != _loadGeneration) return;

                if (!_isActive)
                {
                    Services.P2PDiagnostics.Log($"[home] LoadHomeAsync finished inactive; cached rows={_rows.Count} for rehydrate");
                }
            }
            catch (Exception ex)
            {
                if (gen == _loadGeneration)
                {
                    HeroDescriptionText.Text = $"Could not load catalogs: {ex.Message}";
                }
            }
            finally
            {
                if (gen == _loadGeneration)
                {
                    LoadingPanel.Visibility = Visibility.Collapsed;
                }
            }
        }

        private async Task ShowHomeRowWhenReadyAsync(
            Task<CatalogRow> catalogTask, int index, int gen,
            List<int> shownIndexes, bool[] heroState)
        {
            var row = await catalogTask;
            if (row == null || row.Items == null || row.Items.Count == 0) return;
            if (gen != _loadGeneration) return;

            int insertAt = shownIndexes.Count(i => i < index);
            shownIndexes.Insert(insertAt, index);
            _rows.Insert(insertAt, row);
            if (_displayRows != null && !ReferenceEquals(_displayRows, _rows) && !_displayRows.Contains(row))
                _displayRows.Insert(Math.Min(insertAt, _displayRows.Count), row);
            LoadingPanel.Visibility = Visibility.Collapsed;

            CollectHeroSlides(row);

            if (!_isActive) return;

            // A load that started while Home was inactive did not bind the new
            // collection yet; ensure the visible list tracks progressive inserts.
            if (!ReferenceEquals(CatalogRowsControl.ItemsSource, _rows))
                CatalogRowsControl.ItemsSource = _rows;
        }

        private static async Task<CatalogRow> FetchCatalogSafeAsync(Addon addon, AddonCatalogDescriptor cat)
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
            if (_heroSlides.Count > 0 && _heroSlideIndex == 0 && _heroItem == null && _isActive)
            {
                ShowSlide(0);
            }
            UpdateHeroDots();
            UpdateHeroArrows();
        }

        private void EnsureHeroTimer()
        {
            if (_heroTimer != null) return;
            _heroTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _heroTimer.Tick += (s, e) =>
            {
                if (!_isActive || _heroPointerOver) return;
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
            EnsureHeroTimer();
            _heroTimer.Stop();
            if (_isActive) _heroTimer.Start();
        }

        private void HeroPrev_Click(object sender, RoutedEventArgs e) => ShowSlide(_heroSlideIndex - 1);
        private void HeroNext_Click(object sender, RoutedEventArgs e) => ShowSlide(_heroSlideIndex + 1);

        private void UpdateHeroArrows()
        {
            if (HeroPrevButton == null || HeroNextButton == null) return;
            var vis = _heroSlides.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            HeroPrevButton.Visibility = vis;
            HeroNextButton.Visibility = vis;
        }

        private void UpdateHeroDots()
        {
            if (HeroDotsPanel == null) return;
            HeroDotsPanel.Children.Clear();
            if (_heroSlides.Count < 2) return;
            for (int i = 0; i < _heroSlides.Count; i++)
            {
                int idx = i;
                bool active = i == _heroSlideIndex;
                var dot = new Button
                {
                    Content = active ? "\u25cf" : "\u25cb",
                    FontSize = 10,
                    Padding = new Windows.UI.Xaml.Thickness(8, 2, 8, 2),
                    MinWidth = 0,
                    MinHeight = 0
                };
                dot.Resources.Remove(typeof(Style));
                dot.Click += (s, e) => ShowSlide(idx);
                HeroDotsPanel.Children.Add(dot);
            }
        }

        private void SetHero(MetaPreview item)
        {
            _heroItem = item;
            HeroTitleText.Text = string.IsNullOrWhiteSpace(item.Name) ? "Featured" : item.Name;
            HeroDescriptionText.Text = string.IsNullOrWhiteSpace(item.Description) ? "Ready to stream from your Stremio addons." : item.Description;
            HeroLogoImage.Source = null;
            HeroLogoImage.Visibility = Visibility.Collapsed;
            HeroTitleText.Visibility = Visibility.Visible;

            var parts = new List<string>();
            string typeLabel = string.Equals(item.Type, "series", StringComparison.OrdinalIgnoreCase) ? "Series"
                : (string.Equals(item.Type, "movie", StringComparison.OrdinalIgnoreCase) ? "Film"
                : (string.IsNullOrWhiteSpace(item.Type) ? "Featured" : item.Type));
            parts.Add(typeLabel);
            if (item.Genres != null)
            {
                foreach (var genre in item.Genres.Where(g => !string.IsNullOrWhiteSpace(g)).Take(2))
                    parts.Add(genre);
            }
            if (!string.IsNullOrWhiteSpace(item.Runtime)) parts.Add(item.Runtime);
            if (!string.IsNullOrWhiteSpace(item.ReleaseInfo)) parts.Add(item.ReleaseInfo);
            HeroMetaLine.Text = string.Join("  •  ", parts);
            UpdateHeroProgress();

            if (!string.IsNullOrWhiteSpace(item.Logo))
            {
                string safeLogoUrl = ImageUrlHelper.SanitizeHttpUrl(item.Logo);
                if (safeLogoUrl != null && Uri.TryCreate(safeLogoUrl, UriKind.Absolute, out var logoUri))
                {
                    var logo = new BitmapImage
                    {
                        DecodePixelType = DecodePixelType.Physical,
                        DecodePixelHeight = 224
                    };
                    var capturedItem = item;
                    logo.ImageOpened += (s, e) =>
                    {
                        if (ReferenceEquals(_heroItem, capturedItem))
                        {
                            HeroLogoImage.Source = logo;
                            HeroLogoImage.Visibility = Visibility.Visible;
                            HeroTitleText.Visibility = Visibility.Collapsed;
                        }
                    };
                    logo.ImageFailed += (s, e) =>
                    {
                        if (ReferenceEquals(_heroItem, capturedItem))
                        {
                            HeroLogoImage.Source = null;
                            HeroLogoImage.Visibility = Visibility.Collapsed;
                            HeroTitleText.Visibility = Visibility.Visible;
                        }
                    };
                    logo.UriSource = logoUri;
                }
            }

            string safeImgUrl = ImageUrlHelper.SanitizeHttpUrl(item.DisplayBackdrop);
            if (DiagFlags.DisableHeroImage)
            {
                HeroBackdropImage.Source = null;
                _heroBitmap = null;
                _heroBitmapUrl = null;
                Services.P2PDiagnostics.Log("[img] hero disabled by flag");
            }
            else if (safeImgUrl != null && Uri.TryCreate(safeImgUrl, UriKind.Absolute, out var uri))
            {
                if (_heroBitmap != null && string.Equals(_heroBitmapUrl, safeImgUrl, StringComparison.Ordinal))
                {
                    HeroBackdropImage.Source = _heroBitmap;
                    Services.P2PDiagnostics.Log("[img] home-hero cache hit");
                }
                else
                {
                    var bmp = new BitmapImage
                    {
                        DecodePixelType = DecodePixelType.Physical,
                        DecodePixelWidth = 1920
                    };
                    bool logImage = Services.P2PDiagnostics.VerboseImageLog;
                    if (logImage)
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        bmp.ImageOpened += (s, e) =>
                        {
                            var b = s as BitmapImage;
                            Services.P2PDiagnostics.LogImageEvent("home-hero", safeImgUrl, true, b?.PixelWidth ?? 0, b?.PixelHeight ?? 0, sw.ElapsedMilliseconds, null);
                        };
                        bmp.ImageFailed += (s, e) =>
                        {
                            Services.P2PDiagnostics.LogImageEvent("home-hero", safeImgUrl, false, 0, 0, sw.ElapsedMilliseconds, e?.ErrorMessage);
                        };
                    }
                    bmp.UriSource = uri;
                    _heroBitmap = bmp;
                    _heroBitmapUrl = safeImgUrl;
                    HeroBackdropImage.Source = bmp;
                }
            }
            else
            {
                HeroBackdropImage.Source = null;
                _heroBitmap = null;
                _heroBitmapUrl = null;
            }
        }

        private void UpdateHeroProgress()
        {
            try
            {
                if (_heroItem == null || HeroProgressText == null) return;
                WatchProgressItem progress = null;
                var all = SettingsService.Instance.WatchProgress;
                if (all != null)
                {
                    progress = all
                        .Where(p => p != null && string.Equals(p.ContentId, _heroItem.Id, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(p => p.LastWatchedUtc)
                        .FirstOrDefault();
                }
                if (progress != null && progress.DurationMs > 0 && progress.PositionMs > 0 && !progress.IsCompleted)
                {
                    HeroProgressText.Text = "◷  " + progress.TimeLeftLabel.ToUpperInvariant();
                    HeroProgressText.Visibility = Visibility.Visible;
                }
                else
                {
                    HeroProgressText.Visibility = Visibility.Collapsed;
                }
            }
            catch
            {
            }
        }

        private void HeroPlayButton_Click(object sender, RoutedEventArgs e)
        {
            if (_heroItem == null) return;
            MainShellPage.Current.NavigateToDetail(new DetailNavigationArgs
            {
                Id = _heroItem.Id,
                Type = _heroItem.Type,
                AddonBaseUrl = _heroItem.AddonBaseUrl,
                Preview = _heroItem
            });
        }

        private void HeroDetailsButton_Click(object sender, RoutedEventArgs e)
        {
            HeroPlayButton_Click(sender, e);
        }

        private async void RefreshHomeButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadHomeAsync(true);
        }

        private void CatalogItem_Click(object sender, ItemClickEventArgs e)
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

        private void AllCollectionsButton_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current?.NavigateToCollections();
        }

        private void CollectionFolder_Click(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is NuvioCollectionFolder folder
                && !string.IsNullOrWhiteSpace(folder.CollectionId)
                && !string.IsNullOrWhiteSpace(folder.Id))
            {
                MainShellPage.Current?.NavigateToFolder(folder.CollectionId, folder.Id);
            }
        }

        private void ContinueWatchingList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is WatchProgressItem item)
            {
                MainShellPage.Current.NavigateToDetail(new DetailNavigationArgs
                {
                    Id = item.ContentId,
                    Type = item.ContentType
                });
            }
        }

        private void HomePage_KeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (!Helpers.TitleContextMenus.IsContextMenuKey(e.Key)) return;
            var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
            if ((ReferenceEquals(focused, HeroPlayButton) || ReferenceEquals(focused, HeroDetailsButton)) && _heroItem != null)
            {
                Helpers.TitleContextMenus.ShowForTitle(focused as FrameworkElement ?? HeroPlayButton, _heroItem);
                e.Handled = true;
            }
            else if (Helpers.TitleContextMenus.TryShowForFocusedElement(focused))
            {
                e.Handled = true;
            }
        }

        private void CatalogCard_ContextRequested(UIElement sender, Windows.UI.Xaml.Input.ContextRequestedEventArgs args)
        {
            if (sender is FrameworkElement fe && fe.DataContext is MetaPreview item)
            {
                Helpers.TitleContextMenus.ShowForTitle(fe, item);
                args.Handled = true;
            }
        }

        private void ContinueWatchingCard_ContextRequested(UIElement sender, Windows.UI.Xaml.Input.ContextRequestedEventArgs args)
        {
            if (sender is FrameworkElement fe && fe.DataContext is WatchProgressItem item)
            {
                ShowContinueWatchingMenu(fe, item);
                args.Handled = true;
            }
        }

        private void ContinueWatchingList_KeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.GamepadMenu || e.Key == Windows.System.VirtualKey.Application)
            {
                var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
                if (Helpers.TitleContextMenus.TryShowForFocusedElement(focused))
                    e.Handled = true;
                return;
            }

            // From the Continue Watching row, Down should land on the first catalog
            // row below. After Home rehydrates (or on a fresh page) the row below may
            // not have realized its items yet, so XY focus fell through to the page
            // ScrollBar instead. Drive that move explicitly.
            if (e.Key == Windows.System.VirtualKey.GamepadDPadDown ||
                e.Key == Windows.System.VirtualKey.GamepadLeftThumbstickDown ||
                e.Key == Windows.System.VirtualKey.Down)
            {
                e.Handled = true;
                _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, FocusFirstCatalogItemFromContinueWatching);
            }
        }

        private void FocusFirstCatalogItemFromContinueWatching()
        {
            try
            {
                if (!_isActive) return;
                CatalogRowsControl.UpdateLayout();
                var listViews = new List<ListView>();
                CollectListViews(CatalogRowsControl, listViews);
                ListView target = null;
                foreach (var lv in listViews)
                {
                    if (lv?.Items != null && lv.Items.Count > 0)
                    {
                        target = lv;
                        break;
                    }
                }
                if (target == null)
                {
                    Services.P2PDiagnostics.Log("[home] cw down -> no catalog row available");
                    return;
                }

                var item = target.Items[0];
                target.StartBringIntoView();
                target.UpdateLayout();
                target.ScrollIntoView(item);
                target.UpdateLayout();
                var container = target.ContainerFromIndex(0) as Control;
                if (container != null)
                {
                    container.Focus(FocusState.Programmatic);
                    Services.P2PDiagnostics.Log("[home] cw down -> catalog row focus container=True");
                }
                else
                {
                    // BringIntoView may need a layout pass before the first item is realized.
                    target.Focus(FocusState.Programmatic);
                    _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                    {
                        try
                        {
                            if (!_isActive) return;
                            target.UpdateLayout();
                            var c = target.ContainerFromIndex(0) as Control;
                            if (c != null) c.Focus(FocusState.Programmatic);
                            Services.P2PDiagnostics.Log($"[home] cw down -> deferred catalog row focus container={c != null}");
                        }
                        catch { }
                    });
                }
            }
            catch (Exception ex)
            {
                Services.P2PDiagnostics.LogException("[home] cw down focus failed", ex);
            }
        }

        internal void ShowContinueWatchingMenuFor(FrameworkElement anchor, WatchProgressItem item)
        {
            if (!_isActive || anchor == null || item == null) return;
            ShowContinueWatchingMenu(anchor, item);
        }

        private void ShowContinueWatchingMenu(FrameworkElement anchor, WatchProgressItem item)
        {
            var flyout = new MenuFlyout();

            bool inLibrary = SettingsService.Instance.IsInLibrary(item.ContentId, item.ContentType);
            var libraryItem = new MenuFlyoutItem
            {
                Text = inLibrary ? "Remove from Library" : "＋  Add to Library"
            };
            libraryItem.Click += async (s, ev) =>
            {
                await Helpers.TitleContextMenus.ToggleLibraryAsync(item);
            };
            flyout.Items.Add(libraryItem);
            flyout.Items.Add(new MenuFlyoutSeparator());

            var resumeItem = new MenuFlyoutItem { Text = "▶  Resume" };
            resumeItem.Click += (s, ev) =>
            {
                MainShellPage.Current.NavigateToDetail(new DetailNavigationArgs
                {
                    Id = item.ContentId,
                    Type = item.ContentType
                });
            };
            flyout.Items.Add(resumeItem);

            var restartItem = new MenuFlyoutItem { Text = "↺  Restart from Beginning" };
            restartItem.Click += async (s, ev) =>
            {
                await SettingsService.Instance.ResetWatchProgressAsync(item.ContentId, item.VideoId);
                MainShellPage.Current.NavigateToDetail(new DetailNavigationArgs
                {
                    Id = item.ContentId,
                    Type = item.ContentType
                });
            };
            flyout.Items.Add(restartItem);

            var markWatchedItem = new MenuFlyoutItem { Text = "✓  Mark as Watched" };
            markWatchedItem.Click += async (s, ev) =>
            {
                await SettingsService.Instance.MarkWatchProgressCompletedAsync(item.ContentId, item.VideoId);
            };
            flyout.Items.Add(markWatchedItem);

            var removeItem = new MenuFlyoutItem { Text = "✕  Remove from Continue Watching" };
            removeItem.Click += async (s, ev) =>
            {
                await SettingsService.Instance.RemoveWatchProgressAsync(item.ContentId, item.VideoId);
            };
            flyout.Items.Add(removeItem);

            flyout.Opened += async (s, ev) =>
            {
                try
                {
                    await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                    {
                        try { resumeItem.Focus(FocusState.Programmatic); } catch { }
                    });
                }
                catch { }
            };

            flyout.ShowAt(anchor);
        }
    }
}
