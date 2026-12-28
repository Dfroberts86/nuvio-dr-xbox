using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class AddonsView : UserControl
{
    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly TextBox _urlBox = new() { Watermark = "https://addon.example/manifest.json", MinWidth = 520 };
    private readonly TextBlock _status = Ui.Label("", 14, false, Ui.Muted);
    private bool _loading;

    public AddonsView(MainWindow shell)
    {
        var addBtn = Ui.Btn("Add Addon", () => _ = AddAsync(), primary: true);
        var refreshBtn = Ui.Btn("Refresh", () => _ = RefreshAsync());
        var row = Ui.HRow();
        row.Children.Add(_urlBox);
        row.Children.Add(addBtn);
        row.Children.Add(refreshBtn);

        var root = new StackPanel { Spacing = 16, Margin = new Thickness(44, 28, 44, 44) };
        root.Children.Add(Ui.Label("Addons", 28, true));
        root.Children.Add(Ui.Label("Stremio addon manifest URLs (catalog, meta, stream, subtitles).", 13, false, Ui.Subtle));
        root.Children.Add(row);
        root.Children.Add(_status);
        root.Children.Add(_list);
        Content = Ui.PageScroll(root);
        Loaded += (_, _) => _ = RefreshAsync();
    }

    private async Task AddAsync()
    {
        string url = (_urlBox.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(url)) return;
        _status.Text = "Adding addon...";
        try
        {
            bool ok = await SettingsService.Instance.AddAddonAsync(url);
            if (!ok)
            {
                _status.Text = "Could not add: invalid URL or already installed.";
                return;
            }
            _urlBox.Text = "";
            _status.Text = "Addon added.";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _status.Text = "Add failed: " + ex.Message;
        }
    }

    private async Task RefreshAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var configs = SettingsService.Instance.Addons.ToList();
            Ui.Clear(_list);
            _status.Text = configs.Count == 0 ? "No addons configured. Paste an addon URL above." : $"{configs.Count} addon(s)";
            foreach (var cfg in configs)
            {
                var captured = cfg;
                Addon manifest = null;
                try { manifest = await AddonService.Instance.FetchManifestAsync(captured.Url); } catch { }
                string title = manifest?.Name;
                if (string.IsNullOrWhiteSpace(title))
                {
                    try { title = new Uri(captured.Url).Host; } catch { title = captured.Url; }
                }
                string detail = string.IsNullOrWhiteSpace(manifest?.Description) ? captured.Url : manifest.Description;
                if (detail.Length > 160) detail = detail.Substring(0, 160) + "...";

                var info = new StackPanel { Spacing = 2 };
                info.Children.Add(Ui.Label(title, 16, true, maxLines: 1, trim: true));
                info.Children.Add(Ui.Label(detail, 12, false, Ui.Subtle, maxLines: 2, trim: true));

                var actions = Ui.HRow();
                string url = captured.Url;
                actions.Children.Add(Ui.Btn(captured.Enabled ? "Enabled" : "Disabled", () => _ = ToggleAsync(url)));
                actions.Children.Add(Ui.Btn("Up", () => _ = MoveAsync(url, -1)));
                actions.Children.Add(Ui.Btn("Down", () => _ = MoveAsync(url, 1)));
                actions.Children.Add(Ui.Btn("Remove", () => _ = RemoveAsync(url)));

                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                Grid.SetColumn(info, 0);
                Grid.SetColumn(actions, 1);
                grid.Children.Add(info);
                grid.Children.Add(actions);
                _list.Children.Add(Ui.Box(grid, Ui.Card, new Thickness(14), 10, border: Ui.Line));
            }
        }
        catch (Exception ex)
        {
            _status.Text = "Failed to load addons: " + ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task ToggleAsync(string url)
    {
        var item = SettingsService.Instance.Addons.FirstOrDefault(a => a.Url == url);
        if (item == null) return;
        await SettingsService.Instance.SetAddonEnabledAsync(url, !item.Enabled);
        await RefreshAsync();
    }

    private async Task MoveAsync(string url, int delta)
    {
        await SettingsService.Instance.MoveAddonAsync(url, delta);
        await RefreshAsync();
    }

    private async Task RemoveAsync(string url)
    {
        await SettingsService.Instance.RemoveAddonAsync(url);
        await RefreshAsync();
    }
}
