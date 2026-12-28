using System;
using System.Net.Http;
using System.Reflection;

namespace Nuvio.Core.Services
{
    /// <summary>Shared app identity for outbound HTTP requests (same User-Agent as NuvioTV).</summary>
    public static class AppInfo
    {
        private static string _version;

        public static string Version
        {
            get
            {
                if (_version != null) return _version;
                try
                {
                    var asm = Assembly.GetExecutingAssembly();
                    var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                    if (!string.IsNullOrWhiteSpace(info))
                    {
                        int plus = info.IndexOf('+');
                        _version = plus > 0 ? info.Substring(0, plus) : info;
                    }
                    else
                    {
                        _version = asm.GetName().Version?.ToString(3) ?? "1.9.17";
                    }
                }
                catch
                {
                    _version = "1.9.17";
                }
                return _version;
            }
        }

        public static string UserAgent => "NuvioTV/" + Version;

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
