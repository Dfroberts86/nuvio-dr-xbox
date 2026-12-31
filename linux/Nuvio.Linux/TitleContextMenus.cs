using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

/// <summary>
/// Avalonia equivalent of the Xbox title context menus. Cards expose a
/// ContextMenu for right-click / keyboard and the shell opens it from the
/// controller Menu button.
/// </summary>
public static class TitleContextMenus
{
    private static ContextMenu _activeMenu;
    private static readonly List<MenuItem> _activeItems = new();
    private static int _activeIndex = -1;

    public static SavedLibraryItem ToLibraryItem(MetaPreview item)
    {
        return new SavedLibraryItem
        {
            Id = item.Id,
            Type = item.Type,
            Name = item.Name,
            Poster = item.Poster,
            Background = item.Background,
            ReleaseInfo = item.ReleaseInfo,
            ImdbRating = item.ImdbRating,
            AddonBaseUrl = item.AddonBaseUrl,
            Status = LibraryStatus.Watchlist
        };
    }

    private static SavedLibraryItem ToLibraryItem(WatchProgressItem item, SavedLibraryItem existing)
    {
        if (existing != null) return existing;
        return new SavedLibraryItem
        {
            Id = item.ContentId,
            Type = item.ContentType,
            Name = item.Title,
            Poster = item.Poster,
            Background = item.Backdrop,
            Status = LibraryStatus.Watchlist
        };
    }

    private static async Task ToggleLibraryAsync(MetaPreview item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Id)) return;
        var existing = SettingsService.Instance.GetLibraryItem(item.Id, item.Type);
        await SettingsService.Instance.ToggleLibraryAsync(existing ?? ToLibraryItem(item));
        MainWindow.Instance?.ShowToast(existing != null ? $"Removed from Library: {item.Name}" : $"Added to Library: {item.Name}");
    }

    private static async Task ToggleLibraryAsync(WatchProgressItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.ContentId)) return;
        var existing = SettingsService.Instance.GetLibraryItem(item.ContentId, item.ContentType);
        var target = ToLibraryItem(item, existing);
        await SettingsService.Instance.ToggleLibraryAsync(target);
        MainWindow.Instance?.ShowToast(existing != null ? $"Removed from Library: {item.Title}" : $"Added to Library: {item.Title}");
    }

    private static ContextMenu CreateMenu(Action<ContextMenu> populate)
    {
        var menu = new ContextMenu();
        menu.Opening += (_, _) => populate?.Invoke(menu);
        menu.Opening += (_, _) => BeginMenu(menu);
        menu.Closing += (_, _) => EndMenu(menu);
        return menu;
    }

    private static MenuItem Item(string header, Func<Task> onClick)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) => await onClick();
        return item;
    }

    public static void AttachTitle(Button card, MetaPreview item, Action onChanged = null)
    {
        if (card == null || item == null) return;
        var menu = CreateMenu(m =>
        {
            m.Items.Clear();
            bool inLibrary = SettingsService.Instance.IsInLibrary(item.Id, item.Type);
            m.Items.Add(Item(inLibrary ? "Remove from Library" : "+  Add to Library", async () =>
            {
                await ToggleLibraryAsync(item);
                onChanged?.Invoke();
            }));
        });
        card.ContextMenu = menu;
    }

    public static void AttachContinueWatching(Button card, WatchProgressItem item, Action onResume, Action onChanged = null)
    {
        if (card == null || item == null) return;
        var menu = CreateMenu(m =>
        {
            m.Items.Clear();
            bool inLibrary = SettingsService.Instance.IsInLibrary(item.ContentId, item.ContentType);
            m.Items.Add(Item(inLibrary ? "Remove from Library" : "+  Add to Library", async () =>
            {
                await ToggleLibraryAsync(item);
                onChanged?.Invoke();
            }));
            m.Items.Add(new Separator());
            m.Items.Add(Item("Resume", () =>
            {
                onResume?.Invoke();
                return Task.CompletedTask;
            }));
            m.Items.Add(Item("Restart from Beginning", async () =>
            {
                await SettingsService.Instance.ResetWatchProgressAsync(item.ContentId, item.VideoId);
                onChanged?.Invoke();
                onResume?.Invoke();
            }));
            m.Items.Add(Item("Mark as Watched", async () =>
            {
                await SettingsService.Instance.MarkWatchProgressCompletedAsync(item.ContentId, item.VideoId);
                onChanged?.Invoke();
            }));
            m.Items.Add(Item("Remove from Continue Watching", async () =>
            {
                await SettingsService.Instance.RemoveWatchProgressAsync(item.ContentId, item.VideoId);
                onChanged?.Invoke();
            }));
        });
        card.ContextMenu = menu;
    }

    public static void AttachLibrary(Button card, SavedLibraryItem item, Action onChanged = null)
    {
        if (card == null || item == null) return;
        var menu = CreateMenu(m =>
        {
            m.Items.Clear();
            var currentItem = SettingsService.Instance.GetLibraryItem(item.Id, item.Type) ?? item;
            string current = LibraryStatus.Normalize(currentItem.Status);
            bool watched = string.Equals(current, LibraryStatus.Completed, StringComparison.OrdinalIgnoreCase);

            m.Items.Add(Item(watched ? "Mark as Unwatched" : "Mark as Watched", async () =>
            {
                Meta meta = null;
                try { meta = await AddonService.Instance.GetMetaAsync(currentItem.Type, currentItem.Id, currentItem.AddonBaseUrl); }
                catch { }
                if (meta == null)
                {
                    meta = new Meta
                    {
                        Id = currentItem.Id,
                        Type = currentItem.Type,
                        Name = currentItem.Name,
                        Poster = currentItem.Poster,
                        Background = currentItem.Background,
                        AddonBaseUrl = currentItem.AddonBaseUrl
                    };
                }
                await SettingsService.Instance.SetContentWatchedAsync(meta, !watched);
                MainWindow.Instance?.ShowToast(watched ? $"Marked unwatched: {currentItem.Name}" : $"Marked watched: {currentItem.Name}");
                onChanged?.Invoke();
            }));
            m.Items.Add(new Separator());

            void AddStatus(string status)
            {
                var menuItem = new MenuItem
                {
                    Header = LibraryStatus.Label(status),
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = string.Equals(current, status, StringComparison.OrdinalIgnoreCase),
                    GroupName = "NuvioLibraryStatus"
                };
                menuItem.Click += async (_, _) =>
                {
                    await SettingsService.Instance.SetLibraryStatusAsync(currentItem, status);
                    MainWindow.Instance?.ShowToast($"Status: {LibraryStatus.Label(status)} — {currentItem.Name}");
                    onChanged?.Invoke();
                };
                m.Items.Add(menuItem);
            }

            AddStatus(LibraryStatus.Watchlist);
            AddStatus(LibraryStatus.Watching);
            AddStatus(LibraryStatus.Paused);
            AddStatus(LibraryStatus.Dropped);
            AddStatus(LibraryStatus.Completed);

            m.Items.Add(new Separator());
            m.Items.Add(Item("Remove from Library", async () =>
            {
                await SettingsService.Instance.ToggleLibraryAsync(currentItem);
                MainWindow.Instance?.ShowToast($"Removed from Library: {currentItem.Name}");
                onChanged?.Invoke();
            }));
        });
        card.ContextMenu = menu;
    }

    /// <summary>Open the context menu of the focused control (or its card ancestor).</summary>
    public static bool TryOpenForFocused(Control focused)
    {
        if (focused == null) return false;
        try
        {
            Visual node = focused;
            while (node != null)
            {
                if (node is Control control && control.ContextMenu != null)
                {
                    control.ContextMenu.Open(control);
                    return true;
                }
                node = node.GetVisualParent();
            }
        }
        catch
        {
        }
        return false;
    }

    private static void BeginMenu(ContextMenu menu)
    {
        _activeMenu = menu;
        _activeItems.Clear();
        _activeIndex = -1;
        foreach (var obj in menu.Items)
        {
            if (obj is MenuItem mi) _activeItems.Add(mi);
        }
        if (_activeItems.Count > 0) SelectMenuIndex(0);
    }

    private static void EndMenu(ContextMenu menu)
    {
        if (!ReferenceEquals(_activeMenu, menu)) return;
        _activeMenu = null;
        _activeItems.Clear();
        _activeIndex = -1;
    }

    private static void SelectMenuIndex(int index)
    {
        if (_activeItems.Count == 0) return;
        if (index < 0) index = _activeItems.Count - 1;
        if (index >= _activeItems.Count) index = 0;
        _activeIndex = index;
        for (int i = 0; i < _activeItems.Count; i++)
        {
            try { _activeItems[i].IsSelected = i == _activeIndex; } catch { }
        }
        try { _activeItems[_activeIndex].Focus(); } catch { }
    }

    /// <summary>Route controller input to an open context menu. Returns true if consumed.</summary>
    public static bool HandleGamepad(GamepadAction action)
    {
        var menu = _activeMenu;
        if (menu == null) return false;
        switch (action)
        {
            case GamepadAction.Up:
                SelectMenuIndex(_activeIndex <= 0 ? _activeItems.Count - 1 : _activeIndex - 1);
                return true;
            case GamepadAction.Down:
                SelectMenuIndex(_activeIndex < 0 ? 0 : (_activeIndex + 1) % _activeItems.Count);
                return true;
            case GamepadAction.Accept:
                if (_activeIndex >= 0 && _activeIndex < _activeItems.Count)
                {
                    var selected = _activeItems[_activeIndex];
                    menu.Close();
                    try { selected.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent, selected)); } catch { }
                }
                return true;
            case GamepadAction.Back:
                menu.Close();
                return true;
            case GamepadAction.Menu:
                menu.Close();
                return true;
            default:
                return true;
        }
    }
}
