using System;
using System.Collections.Generic;
using System.Linq;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed partial class CollectionsPage : Page
    {
        private List<NuvioCollection> _collections = new List<NuvioCollection>();
        private bool _suppressSelection;

        public CollectionsPage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            LoadingRing.IsActive = true;
            StatusPanel.Visibility = Visibility.Visible;
            StatusText.Text = "Loading collections...";
            try
            {
                _collections = (await CollectionService.Instance.GetCollectionsAsync(false))
                    .Where(c => c != null && c.Folders != null && c.Folders.Count > 0)
                    .OrderByDescending(c => c.PinToTop)
                    .ToList();
                if (_collections.Count == 0)
                {
                    LoadingRing.IsActive = false;
                    StatusText.Text = "No collections synced yet. Pull collections from your Nuvio account first (Home → Refresh after sign-in).";
                    return;
                }
                int folders = _collections.Sum(c => c.Folders.Count);
                SummaryText.Text = $"{_collections.Count} collection(s) · {folders} folder(s). Choose a collection to browse its folders.";
                _suppressSelection = true;
                CollectionCombo.ItemsSource = _collections;
                CollectionCombo.DisplayMemberPath = "Title";
                CollectionCombo.SelectedIndex = 0;
                _suppressSelection = false;
                ShowSelectedCollection();
            }
            catch (Exception ex)
            {
                LoadingRing.IsActive = false;
                StatusText.Text = "Could not load collections: " + ex.Message;
            }
        }

        private void CollectionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelection) return;
            ShowSelectedCollection();
        }

        private void ShowSelectedCollection()
        {
            if (CollectionCombo.SelectedItem is NuvioCollection collection)
            {
                FolderGrid.ItemsSource = collection.Folders;
                LoadingRing.IsActive = false;
                bool empty = collection.Folders == null || collection.Folders.Count == 0;
                StatusPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
                StatusText.Text = empty ? "This collection has no folders." : string.Empty;
            }
        }

        private void FolderGrid_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is NuvioCollectionFolder folder
                && !string.IsNullOrWhiteSpace(folder.CollectionId)
                && !string.IsNullOrWhiteSpace(folder.Id))
            {
                MainShellPage.Current?.NavigateToFolder(folder.CollectionId, folder.Id);
            }
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            MainShellPage.Current?.GoBack();
        }
    }
}
