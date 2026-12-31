using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class SearchView : UserControl
{
    private sealed class SearchSource
    {
        public Addon Addon;
        public AddonCatalogDescriptor Catalog;
    }

    private readonly MainWindow _shell;
    private readonly TextBox _query = new() { Watermark = "Search movies and series...", FontSize = 16, MinWidth = 420 };
    private readonly StackPanel _recentPanel = new() { Spacing = 8 };
    private readonly StackPanel _results = new() { Spacing = 18 };
    private readonly TextBlock _status = Ui.Label("", 14, false, Ui.Muted);
    private CancellationTokenSource _searchCts;
    private int _generation;
    private bool _suppressTextSearch;
    private readonly List<CatalogRow> _resultSlots = new();
    private readonly List<SearchSource> _sources = new();
    private int _finishedSources;
    private int _errorSources;
    private bool _searchRenderScheduled;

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
        _query.TextChanged += (_, _) =>
        {
            if (_suppressTextSearch) return;
            _ = DebouncedSearchAsync();
        };
        var searchRow = Ui.HRow();
        searchRow.Children.Add(_query);
        searchRow.Children.Add(searchBtn);

        var root = new StackPanel { Spacing = 18, Margin = new Thickness(40, 26, 40, 40) };
        root.Children.Add(Ui.Label("Search", 30, true));
        root.Children.Add(Ui.Label("Search across your installed addons", 14, false, Ui.Muted));
        root.Children.Add(searchRow);
        root.Children.Add(_status);
        root.Children.Add(_recentPanel);
        root.Children.Add(_results);
        Content = Ui.PageScroll(root);
        Loaded += (_, _) => RefreshRecent();
    }

    private async Task DebouncedSearchAsync()
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        try
        {
            await Task.Delay(450, cts.Token);
            if (cts.IsCancellationRequested) return;
            await RunSearchAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void RefreshRecent()
    {
        Ui.Clear(_recentPanel);
        var history = SettingsService.Instance.SearchHistory ?? new List<string>();
        if (history.Count == 0) return;
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(Ui.Label("Recent Searches", 16, true));
        var clear = Ui.SmallBtn("Clear history", async () =>
        {
            await SettingsService.Instance.ClearSearchHistoryAsync();
            RefreshRecent();
            _shell.ShowToast("Search history cleared");
        });
        Grid.SetColumn(clear, 1);
        header.Children.Add(clear);
        _recentPanel.Children.Add(header);
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var q in history)
        {
            var query = q;
            row.Children.Add(Ui.Btn(q, () =>
            {
                _suppressTextSearch = true;
                _query.Text = query;
                _suppressTextSearch = false;
                _ = RunSearchAsync();
            }));
        }
        _recentPanel.Children.Add(row);
    }

    private async Task RunSearchAsync()
    {
        string query = (_query.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            _status.Text = "";
            Ui.Clear(_results);
            return;
        }
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var searchToken = _searchCts.Token;
        int gen = ++_generation;
        _status.IsVisible = true;
        _status.Text = "Searching...";
        Ui.Clear(_results);
        _resultSlots.Clear();
        _sources.Clear();
        _finishedSources = 0;
        _errorSources = 0;
        try
        {
            var errors = new ConcurrentDictionary<string, string>();
            var addons = await AddonService.Instance.GetInstalledAddonsAsync(false, errors);
            if (gen != _generation) return;
            foreach (var addon in addons.Where(a => a.Enabled))
            {
                foreach (var cat in addon.Catalogs.Where(c => c.SupportsSearch))
                    _sources.Add(new SearchSource { Addon = addon, Catalog = cat });
            }
            if (_sources.Count == 0)
            {
                _status.Text = "No searchable catalogs found. Add a catalog/meta addon in Addons.";
                return;
            }
            _resultSlots.AddRange(Enumerable.Repeat<CatalogRow>(null, _sources.Count));
            _status.Text = $"Searching {_sources.Count} search source(s)...";

            var tasks = new List<Task>();
            for (int i = 0; i < _sources.Count; i++)
            {
                tasks.Add(RunSearchSourceAsync(_sources[i], i, query, gen, searchToken));
            }
            await Task.WhenAll(tasks);
            if (gen != _generation) return;
            RenderResults(query);
            if (_resultSlots.All(r => r == null || r.Items.Count == 0))
            {
                _status.Text = $"No results found for \"{query}\"" + (_errorSources > 0 ? $" ({_errorSources} source(s) failed)" : "") + ".";
                return;
            }
            await SettingsService.Instance.RecordSearchAsync(query);
            RefreshRecent();
        }
        catch (Exception ex)
        {
            if (gen == _generation)
            {
                P2PDiagnostics.LogException("[linux] search failed", ex);
                _status.Text = "Search failed: " + ex.Message;
            }
        }
    }

    private async Task RunSearchSourceAsync(SearchSource source, int index, string query, int gen, CancellationToken token)
    {
        try
        {
            var row = await AddonService.Instance.GetCatalogAsync(source.Addon, source.Catalog, 0,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["search"] = query }, token);
            if (gen != _generation || token.IsCancellationRequested) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (gen != _generation) return;
                _resultSlots[index] = row;
                _finishedSources++;
                ScheduleRenderResults(query);
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (gen != _generation || token.IsCancellationRequested) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (gen != _generation) return;
                _errorSources++;
                _finishedSources++;
                ScheduleRenderResults(query);
            });
        }
    }

    private void ScheduleRenderResults(string query)
    {
        if (_searchRenderScheduled) return;
        _searchRenderScheduled = true;
        _ = Dispatcher.UIThread.InvokeAsync(async () =>
        {
            await Task.Delay(250);
            _searchRenderScheduled = false;
            RenderResults(query);
        });
    }

    private void RenderResults(string query)
    {
        int total = _resultSlots.Where(r => r != null).Sum(r => r.Items.Count);
        int done = _finishedSources;
        _status.Text = done < _sources.Count
            ? $"Found {total} result(s) · {done}/{_sources.Count} source(s) checked..."
            : $"{total} result(s) from {_resultSlots.Count(r => r != null && r.Items.Count > 0)} source(s)"
              + (_errorSources > 0 ? $" · {_errorSources} failed" : "");
        Ui.Clear(_results);
        foreach (var row in _resultSlots)
        {
            if (row == null || row.Items.Count == 0) continue;
            _results.Children.Add(Ui.Label(row.Title, 18, true));
            var rowPanel = Ui.HRow();
            foreach (var item in row.Items.Take(24))
            {
                var captured = item;
                if (string.IsNullOrWhiteSpace(captured.AddonBaseUrl)) captured.AddonBaseUrl = row.AddonBaseUrl;
                var card = Ui.PosterCard(item.Poster, item.Name,
                    string.IsNullOrWhiteSpace(item.ImdbRating) ? item.ReleaseInfo : $"★ {item.ImdbRating}  {item.ReleaseInfo}",
                    () => _shell.ShowDetail(new DetailArgs
                    {
                        Id = captured.Id,
                        Type = captured.Type,
                        AddonBaseUrl = string.IsNullOrWhiteSpace(captured.AddonBaseUrl) ? row.AddonBaseUrl : captured.AddonBaseUrl,
                        Preview = captured
                    }));
                TitleContextMenus.AttachTitle(card, captured);
                rowPanel.Children.Add(card);
            }
            _results.Children.Add(Ui.HScroll(rowPanel));
        }
    }
}
