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
    public static readonly IBrush Card = new SolidColorBrush(Color.Parse("#1E1E1E"));
    public static readonly IBrush CardHover = new SolidColorBrush(Color.Parse("#2A2A2A"));
    public static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#E53935"));
    public static readonly IBrush AccentDark = new SolidColorBrush(Color.Parse("#9A1F1D"));
    public static readonly IBrush TextBrush = Brushes.White;
    public static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#B8B8B8"));
    public static readonly IBrush Subtle = new SolidColorBrush(Color.Parse("#8A8A8A"));
    public static readonly IBrush Line = new SolidColorBrush(Color.Parse("#2C2C2C"));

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

    public static Control PosterCard(string posterUrl, string title, string subtitle, Action onClick,
        double width = 170, double posterHeight = 250)
    {
        var stack = new StackPanel { Width = width, Spacing = 5 };
        var border = new Border
        {
            Width = width,
            Height = posterHeight,
            Background = Card,
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Child = Poster(posterUrl, width, posterHeight)
        };
        stack.Children.Add(border);
        stack.Children.Add(Label(title, 13, true, maxLines: 2, trim: true));
        if (!string.IsNullOrWhiteSpace(subtitle))
            stack.Children.Add(Label(subtitle, 11, false, Subtle, maxLines: 1, trim: true));

        var btn = new Button
        {
            Content = stack,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 12, 6),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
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
        _ = LoadAsync(img, clean);
    }

    private static async Task LoadAsync(Image img, string url)
    {
        try
        {
            var task = Cache.GetOrAdd(url, LoadCoreAsync);
            var bmp = await task;
            if (bmp == null) return;
            if (Done.Count > 400) Done.Clear();
            Done[url] = bmp;
            Dispatcher.UIThread.Post(() =>
            {
                try { img.Source = bmp; } catch { }
            });
        }
        catch
        {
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
