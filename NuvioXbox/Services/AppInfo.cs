using System;
using System.Net.Http;
using Windows.ApplicationModel;

namespace NuvioXbox.Services
{
    /// <summary>
    /// Shared app identity for outbound HTTP requests. Matches upstream
    /// NuvioTV's User-Agent ("NuvioTV/&lt;version&gt;") so addons, trackers and
    /// metadata providers see the same client name across platforms.
    /// </summary>
    internal static class AppInfo
    {
        private static string _version;
        private static string _userAgent;

        public static string Version
        {
            get
            {
                if (_version != null) return _version;
                try
                {
                    var v = Package.Current.Id.Version;
                    _version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
                }
                catch
                {
                    _version = "1.9.15.0";
                }
                return _version;
            }
        }

        public static string UserAgent => _userAgent ?? (_userAgent = "NuvioTV/" + Version);

        public static HttpClient CreateHttpClient(TimeSpan timeout)
        {
            var http = new HttpClient { Timeout = timeout };
            ApplyUserAgent(http);
            return http;
        }

        public static void ApplyUserAgent(HttpClient http)
        {
            if (http == null) return;
            try
            {
                http.DefaultRequestHeaders.UserAgent.Clear();
                http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            }
            catch
            {
            }
        }
    }
}
