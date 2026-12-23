using System;
using NuvioXbox.Models;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace NuvioXbox.Services
{
    public sealed class ThemePalette
    {
        public Color Accent { get; set; }
        public Color AccentDark { get; set; }
        public Color OnAccent { get; set; }
        public Color FocusRing { get; set; }
        public Color FocusBackground { get; set; }
        public Color Background { get; set; }
        public Color Elevated { get; set; }
        public Color Card { get; set; }
        public Color Surface { get; set; }
    }

    public static class ThemeService
    {
        public static ThemePalette GetPalette(AppThemeName theme, bool amoledMode)
        {
            ThemePalette palette;
            switch (theme)
            {
                case AppThemeName.Ocean:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0x1E, 0x88, 0xE5),
                        AccentDark = Color.FromArgb(255, 0x15, 0x65, 0xC0),
                        OnAccent = Colors.White,
                        FocusRing = Color.FromArgb(255, 0x42, 0xA5, 0xF5),
                        FocusBackground = Color.FromArgb(255, 0x1A, 0x2D, 0x3D),
                        Background = Color.FromArgb(255, 0x0D, 0x0D, 0x0F),
                        Elevated = Color.FromArgb(255, 0x1A, 0x1A, 0x1E),
                        Card = Color.FromArgb(255, 0x1A, 0x1F, 0x24),
                        Surface = Color.FromArgb(255, 0x1E, 0x1E, 0x22)
                    };
                    break;
                case AppThemeName.Violet:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0x8E, 0x24, 0xAA),
                        AccentDark = Color.FromArgb(255, 0x6A, 0x1B, 0x9A),
                        OnAccent = Colors.White,
                        FocusRing = Color.FromArgb(255, 0xAB, 0x47, 0xBC),
                        FocusBackground = Color.FromArgb(255, 0x2D, 0x1A, 0x3D),
                        Background = Color.FromArgb(255, 0x0D, 0x0D, 0x0F),
                        Elevated = Color.FromArgb(255, 0x1A, 0x1A, 0x1E),
                        Card = Color.FromArgb(255, 0x1F, 0x1A, 0x24),
                        Surface = Color.FromArgb(255, 0x1E, 0x1E, 0x22)
                    };
                    break;
                case AppThemeName.Emerald:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0x43, 0xA0, 0x47),
                        AccentDark = Color.FromArgb(255, 0x2E, 0x7D, 0x32),
                        OnAccent = Colors.White,
                        FocusRing = Color.FromArgb(255, 0x66, 0xBB, 0x6A),
                        FocusBackground = Color.FromArgb(255, 0x1A, 0x3D, 0x1E),
                        Background = Color.FromArgb(255, 0x0D, 0x0D, 0x0D),
                        Elevated = Color.FromArgb(255, 0x1A, 0x1A, 0x1A),
                        Card = Color.FromArgb(255, 0x1A, 0x24, 0x1A),
                        Surface = Color.FromArgb(255, 0x1E, 0x1E, 0x1E)
                    };
                    break;
                case AppThemeName.Amber:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0xFB, 0x8C, 0x00),
                        AccentDark = Color.FromArgb(255, 0xEF, 0x6C, 0x00),
                        OnAccent = Colors.White,
                        FocusRing = Color.FromArgb(255, 0xFF, 0xA7, 0x26),
                        FocusBackground = Color.FromArgb(255, 0x3D, 0x2D, 0x1A),
                        Background = Color.FromArgb(255, 0x0F, 0x0D, 0x0D),
                        Elevated = Color.FromArgb(255, 0x1E, 0x1A, 0x1A),
                        Card = Color.FromArgb(255, 0x24, 0x20, 0x1A),
                        Surface = Color.FromArgb(255, 0x22, 0x1E, 0x1E)
                    };
                    break;
                case AppThemeName.Rose:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0xD8, 0x1B, 0x60),
                        AccentDark = Color.FromArgb(255, 0xC2, 0x18, 0x5B),
                        OnAccent = Colors.White,
                        FocusRing = Color.FromArgb(255, 0xEC, 0x40, 0x7A),
                        FocusBackground = Color.FromArgb(255, 0x3D, 0x1A, 0x2D),
                        Background = Color.FromArgb(255, 0x0D, 0x0D, 0x0D),
                        Elevated = Color.FromArgb(255, 0x1A, 0x1A, 0x1A),
                        Card = Color.FromArgb(255, 0x24, 0x1A, 0x1F),
                        Surface = Color.FromArgb(255, 0x1E, 0x1E, 0x1E)
                    };
                    break;
                case AppThemeName.White:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0xF5, 0xF5, 0xF5),
                        AccentDark = Color.FromArgb(255, 0xE0, 0xE0, 0xE0),
                        OnAccent = Color.FromArgb(255, 0x11, 0x11, 0x11),
                        FocusRing = Colors.White,
                        FocusBackground = Color.FromArgb(255, 0x30, 0x30, 0x30),
                        Background = Color.FromArgb(255, 0x0D, 0x0D, 0x0D),
                        Elevated = Color.FromArgb(255, 0x1A, 0x1A, 0x1A),
                        Card = Color.FromArgb(255, 0x22, 0x22, 0x22),
                        Surface = Color.FromArgb(255, 0x1E, 0x1E, 0x1E)
                    };
                    break;
                case AppThemeName.Gold:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0xF9, 0xA8, 0x25),
                        AccentDark = Color.FromArgb(255, 0xF5, 0x7F, 0x17),
                        OnAccent = Color.FromArgb(255, 0x11, 0x11, 0x11),
                        FocusRing = Color.FromArgb(255, 0xFF, 0xCA, 0x28),
                        FocusBackground = Color.FromArgb(255, 0x3D, 0x2F, 0x1A),
                        Background = Color.FromArgb(255, 0x0F, 0x0D, 0x0D),
                        Elevated = Color.FromArgb(255, 0x1E, 0x1A, 0x1A),
                        Card = Color.FromArgb(255, 0x24, 0x20, 0x1A),
                        Surface = Color.FromArgb(255, 0x22, 0x1E, 0x1E)
                    };
                    break;
                case AppThemeName.Jade:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0x00, 0xBF, 0xA5),
                        AccentDark = Color.FromArgb(255, 0x00, 0x89, 0x7B),
                        OnAccent = Colors.White,
                        FocusRing = Color.FromArgb(255, 0x1D, 0xE9, 0xB6),
                        FocusBackground = Color.FromArgb(255, 0x1A, 0x3D, 0x38),
                        Background = Color.FromArgb(255, 0x0D, 0x0F, 0x0E),
                        Elevated = Color.FromArgb(255, 0x1A, 0x1E, 0x1C),
                        Card = Color.FromArgb(255, 0x1A, 0x24, 0x21),
                        Surface = Color.FromArgb(255, 0x1E, 0x22, 0x20)
                    };
                    break;
                case AppThemeName.ArcticBlue:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0x4F, 0xC3, 0xF7),
                        AccentDark = Color.FromArgb(255, 0x03, 0x9B, 0xE5),
                        OnAccent = Color.FromArgb(255, 0x11, 0x11, 0x11),
                        FocusRing = Color.FromArgb(255, 0x81, 0xD4, 0xFA),
                        FocusBackground = Color.FromArgb(255, 0x1A, 0x2D, 0x3D),
                        Background = Color.FromArgb(255, 0x0D, 0x0F, 0x11),
                        Elevated = Color.FromArgb(255, 0x1A, 0x1E, 0x22),
                        Card = Color.FromArgb(255, 0x1A, 0x20, 0x26),
                        Surface = Color.FromArgb(255, 0x1E, 0x22, 0x26)
                    };
                    break;
                case AppThemeName.Graphite:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0x90, 0xA4, 0xAE),
                        AccentDark = Color.FromArgb(255, 0x60, 0x7D, 0x8B),
                        OnAccent = Color.FromArgb(255, 0x11, 0x11, 0x11),
                        FocusRing = Color.FromArgb(255, 0xB0, 0xBE, 0xC5),
                        FocusBackground = Color.FromArgb(255, 0x2D, 0x2D, 0x2D),
                        Background = Color.FromArgb(255, 0x0D, 0x0D, 0x0D),
                        Elevated = Color.FromArgb(255, 0x1A, 0x1A, 0x1A),
                        Card = Color.FromArgb(255, 0x20, 0x20, 0x20),
                        Surface = Color.FromArgb(255, 0x1E, 0x1E, 0x1E)
                    };
                    break;
                case AppThemeName.RoseGold:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0xF4, 0x8F, 0xB1),
                        AccentDark = Color.FromArgb(255, 0xAD, 0x14, 0x57),
                        OnAccent = Color.FromArgb(255, 0x11, 0x11, 0x11),
                        FocusRing = Color.FromArgb(255, 0xF8, 0xBB, 0xD0),
                        FocusBackground = Color.FromArgb(255, 0x3D, 0x1A, 0x24),
                        Background = Color.FromArgb(255, 0x0F, 0x0D, 0x0D),
                        Elevated = Color.FromArgb(255, 0x1E, 0x1A, 0x1A),
                        Card = Color.FromArgb(255, 0x24, 0x1A, 0x20),
                        Surface = Color.FromArgb(255, 0x22, 0x1E, 0x1E)
                    };
                    break;
                case AppThemeName.Crimson:
                default:
                    palette = new ThemePalette
                    {
                        Accent = Color.FromArgb(255, 0xE5, 0x39, 0x35),
                        AccentDark = Color.FromArgb(255, 0xC6, 0x28, 0x28),
                        OnAccent = Colors.White,
                        FocusRing = Color.FromArgb(255, 0xFF, 0x52, 0x52),
                        FocusBackground = Color.FromArgb(255, 0x3D, 0x1A, 0x1A),
                        Background = Color.FromArgb(255, 0x0D, 0x0D, 0x0D),
                        Elevated = Color.FromArgb(255, 0x1A, 0x1A, 0x1A),
                        Card = Color.FromArgb(255, 0x24, 0x1A, 0x1A),
                        Surface = Color.FromArgb(255, 0x1E, 0x1E, 0x1E)
                    };
                    break;
            }

            if (amoledMode)
            {
                palette.Background = Colors.Black;
            }

            return palette;
        }

        public static void ApplyTheme(AppThemeName theme, bool amoledMode)
        {
            var p = GetPalette(theme, amoledMode);
            var res = Application.Current.Resources;
            SetBrush(res, "NuvioBackgroundBrush", p.Background);
            SetBrush(res, "NuvioElevatedBrush", p.Elevated);
            SetBrush(res, "NuvioCardBrush", p.Card);
            SetBrush(res, "NuvioSurfaceBrush", p.Surface);
            SetBrush(res, "NuvioAccentBrush", p.Accent);
            SetBrush(res, "NuvioAccentDarkBrush", p.AccentDark);
            SetBrush(res, "NuvioOnAccentBrush", p.OnAccent);
            SetBrush(res, "NuvioFocusRingBrush", p.FocusRing);
            SetBrush(res, "NuvioFocusBackgroundBrush", p.FocusBackground);
            SetBrush(res, "SystemControlHighlightAccentBrush", p.Accent);
        }

        private static void SetBrush(ResourceDictionary res, string key, Color color)
        {
            if (res.ContainsKey(key) && res[key] is SolidColorBrush existing)
            {
                existing.Color = color;
            }
            else
            {
                res[key] = new SolidColorBrush(color);
            }
        }
    }
}
