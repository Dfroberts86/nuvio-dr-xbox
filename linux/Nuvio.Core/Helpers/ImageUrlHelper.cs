using System;

namespace Nuvio.Core.Helpers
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
}
