using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using NuvioXbox.Helpers;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed partial class FolderDetailPage : Page
    {
        private readonly ObservableCollection<MetaPreview> _items = new ObservableCollection<MetaPreview>();
        private int _loadGeneration;
        private NuvioCollectionFolder _folder;

        public FolderDetailPage()
        {
            InitializeComponent();
            FolderGrid.ItemsSource = _items;
        }

        private async void OnLibraryChanged(object sender, EventArgs e)
        {
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    foreach (var item in _items) item.RefreshLibraryBadge();
                });
            }
            catch { }
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SettingsService.Instance.LibraryChanged += OnLibraryChanged;
            int gen = ++_loadGeneration;
            var args = e.Parameter as FolderDetailNavigationArgs;
            FolderTitleText.Text = args?.FolderTitle ?? "Collection";
            FolderSubtitleText.Text = string.Empty;
            FolderStatusPanel.Visibility = Visibility.Visible;
            FolderLoadingRing.IsActive = true;
            FolderStatusText.Text = "Loading collection...";

            try
            {
                var collections = await CollectionService.Instance.GetCollectionsAsync(false);
                if (gen != _loadGeneration) return;

                NuvioCollection collection = args == null
                    ? null
                    : collections.FirstOrDefault(c => string.Equals(c.Id, args.CollectionId, StringComparison.OrdinalIgnoreCase));
                var folder = collection?.Folders?.FirstOrDefault(f =>
                    string.Equals(f.Id, args.FolderId, StringComparison.OrdinalIgnoreCase));
                if (folder == null)
                {
                    FolderStatusText.Text = "This collection folder is no longer available. Refresh Home after updating your collections in Ultra MAX.";
                    FolderLoadingRing.IsActive = false;
                    return;
                }

                _folder = folder;
                FolderTitleText.Text = folder.Title;
                FolderSubtitleText.Text = collection.Title +
                    (folder.Sources?.Count > 0 ? $"  •  {folder.Sources.Count} source{(folder.Sources.Count == 1 ? "" : "s")}" : string.Empty);

                if (folder.Sources == null || folder.Sources.Count == 0)
                {
                    FolderStatusText.Text = "This folder has no sources configured.";
                    FolderLoadingRing.IsActive = false;
                    return;
                }

                FolderStatusText.Text = "Loading titles from your addons...";
                var items = await CollectionService.Instance.GetFolderItemsAsync(folder);
                if (gen != _loadGeneration) return;

                _items.Clear();
                foreach (var item in items) _items.Add(item);

                if (_items.Count == 0)
                {
                    FolderLoadingRing.IsActive = false;
                    FolderStatusPanel.Visibility = Visibility.Visible;
                    FolderStatusText.Text = "No titles were returned. Make sure the required addon is installed and enabled, and that the TMDB API key / Trakt Client ID are saved in Settings for TMDB/Trakt folders.";
                    return;
                }

                FolderLoadingRing.IsActive = false;
                FolderStatusPanel.Visibility = Visibility.Collapsed;
                FolderGrid.Focus(FocusState.Programmatic);
            }
            catch (Exception ex)
            {
                if (gen != _loadGeneration) return;
                FolderLoadingRing.IsActive = false;
                FolderStatusText.Text = "Could not load this collection: " + ex.Message;
                try { P2PDiagnostics.Log($"[collections] folder load failed: {ex.Message}"); } catch { }
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _loadGeneration++;
            SettingsService.Instance.LibraryChanged -= OnLibraryChanged;
            base.OnNavigatedFrom(e);
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current?.GoBack();
        }

        private void FolderGrid_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is MetaPreview item)
            {
                MainShellPage.Current?.NavigateToDetail(new DetailNavigationArgs
                {
                    Id = item.Id,
                    Type = item.Type,
                    AddonBaseUrl = item.AddonBaseUrl,
                    Preview = item
                });
            }
        }

        private void FolderGrid_KeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (!Helpers.TitleContextMenus.IsContextMenuKey(e.Key)) return;
            if (Helpers.TitleContextMenus.TryShowForFocusedElement(
                Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject))
            {
                e.Handled = true;
            }
        }

        private void FolderCard_ContextRequested(UIElement sender, Windows.UI.Xaml.Input.ContextRequestedEventArgs args)
        {
            if (sender is FrameworkElement fe && fe.DataContext is MetaPreview item)
            {
                Helpers.TitleContextMenus.ShowForTitle(fe, item);
                args.Handled = true;
            }
        }
    }
}
