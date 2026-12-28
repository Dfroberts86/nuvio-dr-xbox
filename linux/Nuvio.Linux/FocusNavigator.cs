using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Nuvio.Linux;

public static class FocusNavigator
{
    public static bool MoveFocus(Window window, GamepadAction action)
    {
        try
        {
            var all = window.GetVisualDescendants().OfType<Control>()
                .Where(c => c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled &&
                            c.Bounds.Width > 2 && c.Bounds.Height > 2)
                .ToList();
            if (all.Count == 0) return false;

            var focused = window.FocusManager?.GetFocusedElement() as Control;
            if (focused == null)
            {
                all[0].Focus();
                return true;
            }
            if (!all.Contains(focused)) all.Add(focused);

            var origin = Center(focused, window);
            if (origin == null) return false;

            double dirX = 0, dirY = 0;
            switch (action)
            {
                case GamepadAction.Left: dirX = -1; break;
                case GamepadAction.Right: dirX = 1; break;
                case GamepadAction.Up: dirY = -1; break;
                case GamepadAction.Down: dirY = 1; break;
                default: return false;
            }

            Control best = null;
            double bestScore = double.MaxValue;
            foreach (var c in all)
            {
                if (ReferenceEquals(c, focused)) continue;
                var center = Center(c, window);
                if (center == null) continue;
                double dx = center.Value.X - origin.Value.X;
                double dy = center.Value.Y - origin.Value.Y;
                double primary = dx * dirX + dy * dirY;
                if (primary <= 4) continue;
                double secondary = Math.Abs(dx * dirY) + Math.Abs(dy * dirX);
                if (secondary > primary * 2.5 + 80) continue;
                double score = primary + secondary * 2.0;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }
            if (best == null) return false;
            return best.Focus();
        }
        catch
        {
            return false;
        }
    }

    public static bool ActivateFocused(Window window)
    {
        try
        {
            var focused = window.FocusManager?.GetFocusedElement();
            if (focused is Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return true;
            }
            if (focused is TextBox tb)
            {
                tb.Focus();
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    public static void FocusFirst(Control root)
    {
        try
        {
            var first = root.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(c => c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled &&
                                     c.Bounds.Width > 2 && c.Bounds.Height > 2);
            first?.Focus();
        }
        catch
        {
        }
    }

    private static Point? Center(Control c, Window window)
    {
        try
        {
            return c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), window);
        }
        catch
        {
            return null;
        }
    }
}
