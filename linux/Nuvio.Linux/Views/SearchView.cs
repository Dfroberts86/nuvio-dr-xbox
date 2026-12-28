using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class SearchView : UserControl
{
    private readonly MainWindow _shell;
    private readonly TextBox _query = new() { Watermark = "Search movies and series...", FontSize = 16, MinWidth = 420 };
    private readonly StackPanel _recentPanel = new() { Spacing = 8 };
    private readonly StackPanel _results = new() { Spacing = 18 };
    private readonly TextBlock _status = Ui.Label("", 14, false, Ui.Muted);

    public SearchView(MainWindow shell)
    {
        _shell = shell;
        var searchBtn = Ui.Btn("Search", () => _ = RunSearchAsync(), primary: true);
        _query.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = RunSearchAsync();
            }
        };
        var searchRow = Ui.HRow();
        searchRow.Children.Add(_query);
        searchRow.Children.Add(searchBtn);

        var root = new StackPanel { Spacing = 18, Margin = new Thickness(44, 28, 44, 44) };
        root.Children.Add(Ui.Label("Search", 28, true));
        root.Children.Add(searchRow);
        root.Children.Add(_status);
        root.Children.Add(_recentPanel);
        root.Children.Add(_results);
        Content = Ui.PageScroll(root);
        Loaded += (_, _) => RefreshRecent();
    }

    private void RefreshRecent()
    {
        Ui.Clear(_recentPanel);
        var history = SettingsService.Instance.SearchHistory ?? new List<string>();
        if (history.Count == 0) return;
        _recentPanel.Children.Add(Ui.Label("Recent Searches", 16, true));
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var q in history)
        {
            var query = q;
            row.Children.Add(Ui.Btn(q, () =>
            {
                _query.Text = query;
                _ = RunSearchAsync();
            }));
        }
        _recentPanel.Children.Add(row);
    }

    private async Task RunSearchAsync()
    {
        string query = (_query.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(query)) return;
        _status.Text = "Searching...";
        Ui.Clear(_results);
        try
        {
            var addons = await AddonService.Instance.GetInstalledAddonsAsync();
            var tasks = new List<Task<CatalogRow>>();
            foreach (var addon in addons.Where(a => a.Enabled))
            {
                foreach (var cat in addon.Catalogs.Where(c => c.SupportsSearch))
                {
                    var addonLocal = addon;
                    var catLocal = cat;
                    tasks.Add(Task.Run(async () =>
                    {
                        try
                        {
                            return await AddonService.Instance.GetCatalogAsync(addonLocal, catLocal, 0,
                                new Dictionary<string, string> { { "search", query } });
                        }
                        catch
                        {
                            return null;
                        }
                    }));
                }
            }
            var rows = (await Task.WhenAll(tasks)).Where(r => r != null && r.Items.Count > 0).ToList();
            if (rows.Count == 0)
            {
                _status.Text = $"No results found for \"{query}\".";
                return;
            }
            await SettingsService.Instance.RecordSearchAsync(query);
            RefreshRecent();
            _status.Text = "";
            foreach (var row in rows)
            {
                _results.Children.Add(Ui.Label(row.Title, 18, true));
                var rowPanel = Ui.HRow();
                foreach (var item in row.Items.Take(20))
                {
                    var captured = item;
                    rowPanel.Children.Add(Ui.PosterCard(item.Poster, item.Name, item.ReleaseInfo, () =>
                        _shell.ShowDetail(new DetailArgs
                        {
                            Id = captured.Id,
                            Type = captured.Type,
                            AddonBaseUrl = string.IsNullOrWhiteSpace(captured.AddonBaseUrl) ? row.AddonBaseUrl : captured.AddonBaseUrl,
                            Preview = captured
                        })));
                }
                _results.Children.Add(Ui.HScroll(rowPanel));
            }
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] search failed", ex);
            _status.Text = "Search failed: " + ex.Message;
        }
    }
}
