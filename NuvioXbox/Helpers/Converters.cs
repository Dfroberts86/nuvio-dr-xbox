using System;
using System.Collections.Generic;
using System.Diagnostics;
using NuvioXbox.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Media.Imaging;

namespace NuvioXbox.Helpers
{
    public static class ImageUrlHelper
    {
        public static string SanitizeHttpUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            string trimmed = url.Trim();
            if (trimmed.StartsWith("//")) trimmed = "https:" + trimmed;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                return uri.AbsoluteUri;
            return null;
        }
    }

    public sealed class SafeImageSourceConverter : IValueConverter
    {
        private const int MaxCachedTiles = 160;
        private static readonly object _cacheLock = new object();
        private static readonly Dictionary<string, BitmapImage> _tileCache = new Dictionary<string, BitmapImage>(StringComparer.Ordinal);
        private static readonly Dictionary<string, LinkedListNode<string>> _tileNodes = new Dictionary<string, LinkedListNode<string>>(StringComparer.Ordinal);
        private static readonly LinkedList<string> _tileOrder = new LinkedList<string>();

        /// <summary>
        /// Drops cached tile bitmaps (called when leaving a page or on background
        /// memory pressure so decoded pixels are not retained longer than needed).
        /// </summary>
        public static void ClearCache()
        {
            try
            {
                lock (_cacheLock)
                {
                    _tileCache.Clear();
                    _tileNodes.Clear();
                    _tileOrder.Clear();
                }
            }
            catch { }
        }

        public object Convert(object value, Type targetType, object parameter, string language)
        {
            string safe = ImageUrlHelper.SanitizeHttpUrl(value as string);
            if (safe == null) return null;
            try
            {
                int decodeWidth = 320;
                if (parameter is int p && p > 0) decodeWidth = p;
                else if (parameter is string ps && int.TryParse(ps, out int parsed) && parsed > 0) decodeWidth = parsed;

                if (DiagFlags.DisableTemplateImages) return null;
                if (DiagFlags.DisableEpisodeThumbs && decodeWidth == 192) return null;

                string cacheKey = decodeWidth + "|" + safe;
                lock (_cacheLock)
                {
                    if (_tileCache.TryGetValue(cacheKey, out var cached))
                    {
                        if (_tileNodes.TryGetValue(cacheKey, out var node))
                        {
                            _tileOrder.Remove(node);
                            _tileNodes[cacheKey] = _tileOrder.AddLast(cacheKey);
                        }
                        return cached;
                    }
                }

                var bmp = new BitmapImage
                {
                    DecodePixelType = DecodePixelType.Logical,
                    DecodePixelWidth = decodeWidth
                };

                bool logImage = P2PDiagnostics.VerboseImageLog;
                if (logImage)
                {
                    string logUrl = safe;
                    string tag = "tile-" + decodeWidth;
                    var sw = Stopwatch.StartNew();
                    bmp.ImageOpened += (s, e) =>
                    {
                        var b = s as BitmapImage;
                        P2PDiagnostics.LogImageEvent(tag, logUrl, true, b?.PixelWidth ?? 0, b?.PixelHeight ?? 0, sw.ElapsedMilliseconds, null);
                    };
                    bmp.ImageFailed += (s, e) =>
                    {
                        P2PDiagnostics.LogImageEvent(tag, logUrl, false, 0, 0, sw.ElapsedMilliseconds, e?.ErrorMessage);
                    };
                }

                bmp.UriSource = new Uri(safe, UriKind.Absolute);

                lock (_cacheLock)
                {
                    if (!_tileCache.ContainsKey(cacheKey))
                    {
                        _tileCache[cacheKey] = bmp;
                        _tileNodes[cacheKey] = _tileOrder.AddLast(cacheKey);
                        while (_tileOrder.Count > MaxCachedTiles)
                        {
                            string evict = _tileOrder.First.Value;
                            _tileOrder.RemoveFirst();
                            _tileNodes.Remove(evict);
                            _tileCache.Remove(evict);
                        }
                    }
                }
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            throw new NotSupportedException();
        }
    }

    public sealed class BoolToVisibilityConverter : IValueConverter
    {
        public bool Invert { get; set; }

        public object Convert(object value, Type targetType, object parameter, string language)
        {
            bool flag = value is bool b && b;
            if (Invert) flag = !flag;
            return flag ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            bool visible = value is Visibility v && v == Visibility.Visible;
            return Invert ? !visible : visible;
        }
    }

    public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            return !string.IsNullOrWhiteSpace(value as string) ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            throw new NotSupportedException();
        }
    }
}
