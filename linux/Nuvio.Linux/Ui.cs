using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Nuvio.Core.Helpers;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public static class Ui
{
    public static readonly IBrush Bg = new SolidColorBrush(Color.Parse("#0D0D0D"));
    public static readonly IBrush Panel = new SolidColorBrush(Color.Parse("#151515"));
    public static readonly IBrush Elevated = new SolidColorBrush(Color.Parse("#1B1B1B"));
    public static readonly IBrush Card = new SolidColorBrush(Color.Parse("#1E1E1E"));
    public static readonly IBrush CardHover = new SolidColorBrush(Color.Parse("#2A2A2A"));
    public static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#E53935"));
    public static readonly IBrush AccentDark = new SolidColorBrush(Color.Parse("#9A1F1D"));
    public static readonly IBrush TextBrush = Brushes.White;
    public static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#B8B8B8"));
    public static readonly IBrush Subtle = new SolidColorBrush(Color.Parse("#8A8A8A"));
    public static readonly IBrush Line = new SolidColorBrush(Color.Parse("#2C2C2C"));

    public static void ApplyTheme(AppThemeName theme, bool amoled = true)
    {
        (string accent, string dark) = theme switch
        {
            AppThemeName.Ocean => ("#1E88E5", "#125A9C"),
            AppThemeName.Violet => ("#7C4DFF", "#4E2BB5"),
            AppThemeName.Emerald => ("#00A86B", "#006B44"),
            AppThemeName.Amber => ("#FFB300", "#A66F00"),
            AppThemeName.Rose => ("#E91E63", "#9C1241"),
            AppThemeName.White => ("#BDBDBD", "#7A7A7A"),
            AppThemeName.Gold => ("#D4AF37", "#8F7420"),
            AppThemeName.Jade => ("#00BFA5", "#007D6B"),
            AppThemeName.ArcticBlue => ("#00B0FF", "#0077AD"),
            AppThemeName.Graphite => ("#78909C", "#4D5E66"),
            AppThemeName.RoseGold => ("#B76E79", "#7D464E"),
            _ => ("#E53935", "#9A1F1D")
        };
        if (Accent is SolidColorBrush ab) ab.Color = Color.Parse(accent);
        if (AccentDark is SolidColorBrush ad) ad.Color = Color.Parse(dark);
        if (Bg is SolidColorBrush bg) bg.Color = Color.Parse(amoled ? "#0D0D0D" : "#141414");
        if (Elevated is SolidColorBrush el) el.Color = Color.Parse(amoled ? "#1B1B1B" : "#212121");
    }

    public static Button SmallBtn(string text, Action onClick, bool primary = false)
    {
        var b = new Button
        {
            Content = text,
            Background = primary ? Accent : Card,
            Foreground = Brushes.White,
            BorderBrush = primary ? Accent : Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(8, 4),
            Margin = new Thickness(0, 0, 5, 0),
            FontSize = 12,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        b.Click += (_, _) => onClick?.Invoke();
        return b;
    }

    public static void DecorateCard(Button btn, Border border = null, bool transparentBackground = false)
    {
        if (btn == null) return;
        void Apply(bool hot)
        {
            if (border != null) border.BorderBrush = hot ? Accent : Line;
            if (!transparentBackground) btn.Background = hot ? CardHover : Card;
            btn.BorderBrush = hot ? Accent : Line;
        }
        btn.PointerEntered += (_, _) => Apply(true);
        btn.PointerExited += (_, _) => Apply(false);
        btn.GotFocus += (_, _) => Apply(true);
        btn.LostFocus += (_, _) => Apply(false);
    }

    public static Border Skeleton(double width, double height, double radius = 10)
    {
        return new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(radius),
            Background = CardHover,
            Opacity = 0.55,
            Margin = new Thickness(0, 0, 12, 6)
        };
    }

    public static TextBlock Label(string text, double size = 14, bool bold = false, IBrush color = null,
        bool wrap = true, int maxLines = 0, bool trim = false)
    {
        var tb = new TextBlock
        {
            Text = text ?? string.Empty,
            FontSize = size,
            FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
            Foreground = color ?? TextBrush,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (maxLines > 0) tb.MaxLines = maxLines;
        if (trim) tb.TextTrimming = TextTrimming.CharacterEllipsis;
        return tb;
    }

    public static Button Btn(string text, Action onClick, bool primary = false, double? width = null)
    {
        var b = new Button
        {
            Content = text,
            Background = primary ? Accent : Card,
            Foreground = Brushes.White,
            BorderBrush = primary ? Accent : Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 8),
            Margin = new Thickness(0, 0, 8, 8),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        if (width.HasValue) b.Width = width.Value;
        b.Click += (_, _) => onClick?.Invoke();
        return b;
    }

    public static Border Box(Control child, IBrush background = null, Thickness? padding = null,
        double radius = 12, Thickness? margin = null, IBrush border = null)
    {
        return new Border
        {
            Child = child,
            Background = background ?? Card,
            BorderBrush = border ?? Line,
            BorderThickness = border == null ? new Thickness(0) : new Thickness(1),
            CornerRadius = new CornerRadius(radius),
            Padding = padding ?? new Thickness(16),
            Margin = margin ?? new Thickness(0)
        };
    }

    public static Image Poster(string url, double width, double height)
    {
        var img = new Image
        {
            Width = width,
            Height = height,
            Stretch = Stretch.UniformToFill
        };
        RemoteImages.Set(img, url);
        return img;
    }

    public static Button PosterCard(string posterUrl, string title, string subtitle, Action onClick,
        double width = 170, double posterHeight = 250)
    {
        var stack = new StackPanel { Width = width, Spacing = 7 };
        var border = new Border
        {
            Width = width,
            Height = posterHeight,
            Background = Card,
            BorderBrush = new SolidColorBrush(Color.Parse("#14FFFFFF")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            Child = Poster(posterUrl, width, posterHeight)
        };
        stack.Children.Add(border);
        stack.Children.Add(Label(title, 14, true, maxLines: 2, trim: true));
        if (!string.IsNullOrWhiteSpace(subtitle))
            stack.Children.Add(Label(subtitle, 12, false, Subtle, maxLines: 1, trim: true));

        var btn = new Button
        {
            Content = stack,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12),
            Margin = new Thickness(-12, -8, 0, 6),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(14),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        DecorateCard(btn, border, transparentBackground: true);
        btn.Click += (_, _) => onClick?.Invoke();
        return btn;
    }

    public static Button ContinueWatchingCard(WatchProgressItem item, Action onClick,
        double width = 280, double imageHeight = 158)
    {
        var stack = new StackPanel { Width = width, Spacing = 7 };
        var imageGrid = new Grid { Width = width, Height = imageHeight, ClipToBounds = true };
        imageGrid.Children.Add(Poster(item.Backdrop ?? item.Poster, width, imageHeight));
        var badge = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#CC000000")),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 10, 0),
            Child = Label(item.TimeLeftLabel, 11, true, Brushes.White, wrap: false)
        };
        imageGrid.Children.Add(badge);
        var imageBorder = new Border
        {
            Width = width,
            Height = imageHeight,
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            Background = Card,
            BorderBrush = new SolidColorBrush(Color.Parse("#14FFFFFF")),
            BorderThickness = new Thickness(1),
            Child = imageGrid
        };
        stack.Children.Add(imageBorder);
        stack.Children.Add(new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Value = item.ProgressRatio,
            Height = 3,
            MinHeight = 3,
            Foreground = Accent,
            Background = new SolidColorBrush(Color.Parse("#22FFFFFF")),
            HorizontalAlignment = HorizontalAlignment.Stretch
        });
        stack.Children.Add(Label(item.Title, 15, true, maxLines: 1, trim: true));
        if (!string.IsNullOrWhiteSpace(item.EpisodeLine))
            stack.Children.Add(Label(item.EpisodeLine, 12, false, Subtle, maxLines: 2, trim: true));

        var btn = new Button
        {
            Content = stack,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10),
            Margin = new Thickness(-6, -6, 6, 4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(14),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        DecorateCard(btn, imageBorder, transparentBackground: true);
        btn.Click += (_, _) => onClick?.Invoke();
        return btn;
    }

    public static ScrollViewer HScroll(Control content)
    {
        return new ScrollViewer
        {
            Content = content,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
    }

    public static StackPanel HRow(double spacing = 8)
    {
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
    }

    public static StackPanel VStack(double spacing = 8)
    {
        return new StackPanel { Orientation = Orientation.Vertical, Spacing = spacing };
    }

    public static ScrollViewer PageScroll(Control content)
    {
        return new ScrollViewer
        {
            Content = content,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
    }

    public static void Clear(Panel panel)
    {
        if (panel != null) panel.Children.Clear();
    }

    public static string FormatTime(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }
}

public static class RemoteImages
{
    private static readonly HttpClient Http = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(20));
    private static readonly ConcurrentDictionary<string, Task<Bitmap>> Cache = new();
    private static readonly ConcurrentDictionary<string, Bitmap> Done = new();

    public static void Set(Image img, string url)
    {
        if (img == null) return;
        string clean = ImageUrlHelper.SanitizeHttpUrl(url);
        if (clean == null)
        {
            img.Source = null;
            return;
        }
        if (Done.TryGetValue(clean, out var existing))
        {
            img.Source = existing;
            return;
        }
        _ = SetAsync(img, clean);
    }

    private static async Task SetAsync(Image img, string url)
    {
        try
        {
            var bmp = await LoadAsync(url);
            if (bmp == null) return;
            Dispatcher.UIThread.Post(() =>
            {
                try { img.Source = bmp; } catch { }
            });
        }
        catch
        {
        }
    }

    public static async Task<Bitmap> LoadAsync(string url)
    {
        string clean = ImageUrlHelper.SanitizeHttpUrl(url);
        if (clean == null) return null;
        if (Done.TryGetValue(clean, out var existing)) return existing;
        try
        {
            var task = Cache.GetOrAdd(clean, LoadCoreAsync);
            var bmp = await task;
            if (bmp == null) return null;
            if (Done.Count > 400) Done.Clear();
            Done[clean] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<Bitmap> LoadCoreAsync(string url)
    {
        try
        {
            byte[] bytes = await Http.GetByteArrayAsync(url);
            if (bytes == null || bytes.Length == 0) return null;
            using var ms = new MemoryStream(bytes);
            return new Bitmap(ms);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>Full-bleed backdrop that shows the complete artwork (never cropped) with a dim ambient fill.</summary>
public sealed class BackdropBanner : UserControl
{
    private readonly Image _ambient = new()
    {
        Stretch = Stretch.UniformToFill,
        Opacity = 0.40,
        IsHitTestVisible = false
    };
    private readonly Image _image = new()
    {
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false
    };

    public BackdropBanner(double height, double cornerRadius = 0)
    {
        Height = height;
        var grid = new Grid { ClipToBounds = true };
        grid.Children.Add(_ambient);
        grid.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.Parse("#66000000")),
            IsHitTestVisible = false
        });
        grid.Children.Add(_image);
        Content = new Border
        {
            Height = height,
            CornerRadius = new CornerRadius(cornerRadius),
            ClipToBounds = true,
            Background = Ui.Panel,
            Child = grid
        };
    }

    public void SetImage(string url)
    {
        _ambient.Source = null;
        _image.Source = null;
        if (string.IsNullOrWhiteSpace(url)) return;
        RemoteImages.Set(_ambient, url);
        RemoteImages.Set(_image, url);
    }
}

/// <summary>Circular profile avatar with a coloured initial fallback while the picture loads/fails.</summary>
public sealed class AvatarBadge : UserControl
{
    private readonly Border _circle;
    private readonly TextBlock _initial;
    private readonly Image _image;
    private readonly IBrush _fallback;
    private int _version;

    public AvatarBadge(double size = 24, double fontSize = 12, IBrush fallbackBrush = null)
    {
        _fallback = fallbackBrush ?? Brushes.DimGray;
        _initial = Ui.Label("?", fontSize, true, Brushes.White, wrap: false);
        _initial.HorizontalAlignment = HorizontalAlignment.Center;
        _initial.VerticalAlignment = VerticalAlignment.Center;
        _image = new Image
        {
            Width = size,
            Height = size,
            Stretch = Stretch.UniformToFill,
            IsVisible = false
        };
        var grid = new Grid();
        grid.Children.Add(_initial);
        grid.Children.Add(_image);
        _circle = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            ClipToBounds = true,
            Background = _fallback,
            Child = grid
        };
        Width = size;
        Height = size;
        Content = _circle;
    }

    public void Set(string initial, string colorHex, string avatarUrl, IBrush fallbackBrush = null)
    {
        int version = ++_version;
        _initial.Text = string.IsNullOrWhiteSpace(initial) ? "?" : initial;
        _initial.IsVisible = true;
        _image.Source = null;
        _image.IsVisible = false;
        _circle.Background = BrushFromHex(colorHex) ?? fallbackBrush ?? _fallback;
        if (!string.IsNullOrWhiteSpace(avatarUrl))
            _ = LoadAsync(version, avatarUrl);
    }

    private async Task LoadAsync(int version, string url)
    {
        Bitmap bmp = await RemoteImages.LoadAsync(url);
        if (bmp == null || version != _version) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _version) return;
            _image.Source = bmp;
            _image.IsVisible = true;
            _initial.IsVisible = false;
        });
    }

    private static IBrush BrushFromHex(string hex)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(hex)) return null;
            return new SolidColorBrush(Color.Parse(hex));
        }
        catch
        {
            return null;
        }
    }
}
