using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class LibraryView : UserControl
{
    private readonly MainWindow _shell;
    private readonly WrapPanel _grid = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _status = Ui.Label("", 14, false, Ui.Muted);

    public LibraryView(MainWindow shell)
    {
        _shell = shell;
        var root = new StackPanel { Spacing = 18, Margin = new Thickness(44, 28, 44, 44) };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var title = Ui.Label("Library", 28, true);
        var refresh = Ui.Btn("Refresh", Refresh);
        Grid.SetColumn(title, 0);
        Grid.SetColumn(refresh, 1);
        header.Children.Add(title);
        header.Children.Add(refresh);
        root.Children.Add(header);
        root.Children.Add(_status);
        root.Children.Add(_grid);
        Content = Ui.PageScroll(root);
        Loaded += (_, _) => Refresh();
    }

    private void Refresh()
    {
        Ui.Clear(_grid);
        var items = SettingsService.Instance.Library.OrderByDescending(i => i.AddedUtc).ToList();
        _status.Text = items.Count == 0 ? "Library is empty. Add titles from their Details page." : $"{items.Count} title(s)";
        foreach (var item in items)
        {
            var captured = item;
            string sub = string.IsNullOrWhiteSpace(item.Status) ? "" : char.ToUpper(item.Status[0]) + item.Status[1..];
            _grid.Children.Add(Ui.PosterCard(item.Poster, item.Name, sub, () =>
                _shell.ShowDetail(new DetailArgs
                {
                    Id = captured.Id,
                    Type = captured.Type,
                    AddonBaseUrl = captured.AddonBaseUrl
                })));
        }
    }
}
