using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class LibraryView : UserControl
{
    private readonly MainWindow _shell;
    private readonly WrapPanel _grid = new() { Orientation = Orientation.Horizontal };
    private readonly WrapPanel _tabs = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _status = Ui.Label("", 14, false, Ui.Muted);
    private readonly ComboBox _sortCombo = new() { MinWidth = 170 };
    private string _filter = "All";
    private static string _lastFilter = "All";
    private int _libraryRenderLimit = 120;

    private static readonly (string Key, string Label)[] Filters =
    {
        ("All", "All"),
        (LibraryStatus.Watchlist, "Watchlist"),
        (LibraryStatus.Watching, "Watching"),
        (LibraryStatus.Paused, "Paused"),
        (LibraryStatus.Dropped, "Dropped"),
        (LibraryStatus.Completed, "Completed")
    };

    public LibraryView(MainWindow shell)
    {
        _shell = shell;
        _filter = _lastFilter;
        var root = new StackPanel { Spacing = 14, Margin = new Thickness(40, 26, 40, 40) };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var titleStack = new StackPanel { Spacing = 4 };
        titleStack.Children.Add(Ui.Label("Library", 30, true));
        titleStack.Children.Add(Ui.Label("Your saved movies and series", 14, false, Ui.Muted));
        _sortCombo.ItemsSource = new List<string> { "Recently added", "Title (A–Z)", "Status" };
        _sortCombo.SelectedIndex = 0;
        _sortCombo.SelectionChanged += (_, _) => { _libraryRenderLimit = 120; Refresh(); };
        Grid.SetColumn(titleStack, 0);
        Grid.SetColumn(_sortCombo, 1);
        _sortCombo.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(titleStack);
        header.Children.Add(_sortCombo);

        root.Children.Add(header);
        root.Children.Add(_tabs);
        root.Children.Add(_status);
        root.Children.Add(_grid);
        Content = Ui.PageScroll(root);
        Loaded += (_, _) =>
        {
            SettingsService.Instance.LibraryChanged += OnLibraryChanged;
            SettingsService.Instance.ProgressChanged += OnProgressChanged;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            SettingsService.Instance.LibraryChanged -= OnLibraryChanged;
            SettingsService.Instance.ProgressChanged -= OnProgressChanged;
        };
    }

    private void OnLibraryChanged(object sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (VisualRoot != null) Refresh(); });

    private void OnProgressChanged(object sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (VisualRoot != null) Refresh(); });

    private void RenderTabs()
    {
        Ui.Clear(_tabs);
        foreach (var (key, label) in Filters)
        {
            bool selected = string.Equals(_filter, key, StringComparison.OrdinalIgnoreCase);
            var btn = Ui.Btn(label, () =>
            {
                _filter = key;
                _lastFilter = key;
                _libraryRenderLimit = 120;
                Refresh();
            }, primary: selected);
            _tabs.Children.Add(btn);
        }
    }

    private void Refresh()
    {
        RenderTabs();
        Ui.Clear(_grid);
        IEnumerable<SavedLibraryItem> items = SettingsService.Instance.Library;
        if (!string.Equals(_filter, "All", StringComparison.OrdinalIgnoreCase))
            items = items.Where(i => string.Equals(LibraryStatus.Normalize(i.Status), _filter, StringComparison.OrdinalIgnoreCase));

        int sort = _sortCombo.SelectedIndex;
        items = sort switch
        {
            1 => items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
            2 => items.OrderBy(i => LibraryStatus.Label(i.Status)).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
            _ => items.OrderByDescending(i => i.AddedUtc)
        };
        var list = items.ToList();
        _status.Text = list.Count == 0
            ? (SettingsService.Instance.Library.Count == 0
                ? "Library is empty. Add titles from their Details page."
                : "No titles in this status.")
            : $"{list.Count} title(s)";

        var visible = list.Take(_libraryRenderLimit).ToList();
        foreach (var item in visible)
        {
            var captured = item;
            var stack = new StackPanel { Width = 170, Spacing = 0, Margin = new Thickness(0, 0, 8, 14) };
            var posterCard = Ui.PosterCard(item.Poster, item.Name, LibraryStatus.Label(item.Status), () =>
                _shell.ShowDetail(new DetailArgs
                {
                    Id = captured.Id,
                    Type = captured.Type,
                    AddonBaseUrl = captured.AddonBaseUrl
                }), width: 170, posterHeight: 250);
            TitleContextMenus.AttachLibrary(posterCard, captured, Refresh);
            stack.Children.Add(posterCard);

            var actions = Ui.HRow(4);
            if (!string.Equals(LibraryStatus.Normalize(item.Status), LibraryStatus.Completed, StringComparison.OrdinalIgnoreCase))
            {
                actions.Children.Add(Ui.SmallBtn("Watched", async () =>
                {
                    await SettingsService.Instance.SetLibraryStatusAsync(captured, LibraryStatus.Completed);
                    _shell.ShowToast($"Marked watched: {captured.Name}");
                    Refresh();
                }));
            }
            actions.Children.Add(Ui.SmallBtn("Remove", async () =>
            {
                await SettingsService.Instance.ToggleLibraryAsync(captured);
                _shell.ShowToast($"Removed: {captured.Name}");
                Refresh();
            }));
            stack.Children.Add(actions);
            _grid.Children.Add(stack);
        }
        if (visible.Count < list.Count)
        {
            var more = Ui.Btn($"Show more titles ({visible.Count} of {list.Count})", () =>
            {
                _libraryRenderLimit += 120;
                Refresh();
            });
            more.HorizontalAlignment = HorizontalAlignment.Left;
            _grid.Children.Add(more);
        }
    }
}
