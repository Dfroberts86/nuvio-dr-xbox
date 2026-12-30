using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class CollectionsView : UserControl
{
    private readonly MainWindow _shell;
    private readonly ComboBox _collectionCombo = new() { MinWidth = 340 };
    private readonly WrapPanel _folders = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _status = Ui.Label("Loading collections...", 14, false, Ui.Muted);
    private readonly TextBlock _summary = Ui.Label("", 13, false, Ui.Subtle);
    private List<NuvioCollection> _collections = new();
    private bool _suppress;

    public CollectionsView(MainWindow shell)
    {
        _shell = shell;
        _collectionCombo.SelectionChanged += (_, _) => { if (!_suppress) ShowSelected(); };
        var root = new StackPanel { Spacing = 14, Margin = new Thickness(40, 26, 40, 40) };
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(Ui.Btn("← Back", () => _shell.GoBack()));
        header.Children.Add(Ui.Label("All Collections", 30, true));
        header.Children.Add(Ui.Label("Browse every synced collection without rendering all folders on Home.", 14, false, Ui.Muted));
        root.Children.Add(header);
        root.Children.Add(_collectionCombo);
        root.Children.Add(_summary);
        root.Children.Add(_status);
        root.Children.Add(_folders);
        Content = Ui.PageScroll(root);
        Loaded += (_, _) => _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            _collections = (await CollectionService.Instance.GetCollectionsAsync(false))
                .Where(c => c != null && c.Folders != null && c.Folders.Count > 0)
                .OrderByDescending(c => c.PinToTop)
                .ToList();
            if (_collections.Count == 0)
            {
                _status.Text = "No collections synced yet. Sign in and refresh collections in Settings → Account.";
                return;
            }
            _suppress = true;
            _collectionCombo.ItemsSource = _collections.Select(c => c.Title).ToList();
            _collectionCombo.SelectedIndex = 0;
            _suppress = false;
            ShowSelected();
        }
        catch (Exception ex)
        {
            _status.Text = "Could not load collections: " + ex.Message;
        }
    }

    private void ShowSelected()
    {
        int index = _collectionCombo.SelectedIndex;
        if (index < 0 || index >= _collections.Count) return;
        var collection = _collections[index];
        _status.IsVisible = false;
        _summary.Text = $"{collection.Folders.Count} folder(s) in {collection.Title}";
        Ui.Clear(_folders);
        foreach (var folder in collection.Folders)
        {
            var capturedCollection = collection;
            var capturedFolder = folder;
            var stack = new StackPanel { Width = 200, Spacing = 6, Margin = new Thickness(0, 0, 12, 12) };
            var border = new Border
            {
                Width = 200,
                Height = 112,
                CornerRadius = new CornerRadius(10),
                ClipToBounds = true,
                Background = Ui.Card,
                Child = string.IsNullOrWhiteSpace(folder.CoverImageUrl)
                    ? (Control)new TextBlock
                    {
                        Text = folder.DisplayFallback,
                        FontSize = 38,
                        Foreground = Ui.Subtle,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                    : Ui.Poster(folder.CoverImageUrl, 200, 112)
            };
            var btn = new Button
            {
                Content = border,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
            };
            Ui.DecorateCard(btn, border, transparentBackground: true);
            btn.Click += (_, _) => _shell.ShowFolder(capturedCollection.Id, capturedFolder.Id, capturedFolder.Title);
            stack.Children.Add(btn);
            if (!folder.HideTitle)
                stack.Children.Add(Ui.Label(folder.Title, 13, true, maxLines: 1, trim: true));
            _folders.Children.Add(stack);
        }
    }
}
