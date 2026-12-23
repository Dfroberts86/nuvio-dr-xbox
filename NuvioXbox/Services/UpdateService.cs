using System;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.System;
using Windows.UI.Xaml.Controls;
using Newtonsoft.Json.Linq;

namespace NuvioXbox.Services
{
    public sealed class UpdateInfo
    {
        public bool IsUpdateAvailable { get; set; }
        public string LatestVersionText { get; set; } = string.Empty;
        public string ReleaseName { get; set; } = string.Empty;
        public string ReleaseUrl { get; set; } = string.Empty;
    }

    public static class UpdateService
    {
        private const string LatestReleaseApiUrl =
            "https://api.github.com/repos/Dfroberts86/nuvio-dr-xbox/releases/latest";

        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

        static UpdateService()
        {
            try { _http.DefaultRequestHeaders.UserAgent.ParseAdd("NuvioXbox-Updater"); }
            catch { }
        }

        public static Version CurrentVersion
        {
            get
            {
                try
                {
                    var v = Package.Current.Id.Version;
                    return new Version(v.Major, v.Minor, v.Build, v.Revision);
                }
                catch { return new Version(0, 0, 0, 0); }
            }
        }

        public static string CurrentVersionText => FormatVersion(CurrentVersion);

        public static string FormatVersion(Version v)
        {
            return v == null ? string.Empty : $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
        }

        public static async Task<UpdateInfo> CheckAsync()
        {
            var info = new UpdateInfo();
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl))
                {
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    using (var response = await _http.SendAsync(request))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            P2PDiagnostics.Log($"[update] check failed HTTP {(int)response.StatusCode}");
                            return info;
                        }

                        var json = JObject.Parse(await response.Content.ReadAsStringAsync());
                        string tag = (string)json["tag_name"] ?? string.Empty;
                        info.ReleaseName = (string)json["name"] ?? tag;
                        info.ReleaseUrl = (string)json["html_url"] ?? string.Empty;

                        var latest = ParseVersion(tag);
                        info.LatestVersionText = latest != null
                            ? FormatVersion(latest)
                            : tag.TrimStart('v', 'V');
                        info.IsUpdateAvailable = latest != null && latest > CurrentVersion;

                        P2PDiagnostics.Log(
                            $"[update] latest={tag} current={CurrentVersionText} available={info.IsUpdateAvailable}");
                    }
                }
            }
            catch (Exception ex)
            {
                P2PDiagnostics.Log($"[update] check error {ex.Message}");
            }
            return info;
        }

        // Returns true if the user chose to open the release page.
        public static async Task<bool> ShowUpdatePromptAsync(UpdateInfo info)
        {
            if (info == null || string.IsNullOrEmpty(info.ReleaseUrl)) return false;

            var dialog = new ContentDialog
            {
                Title = "Update available",
                Content = $"{info.ReleaseName} ({info.LatestVersionText}) is available.\n" +
                          $"You have {CurrentVersionText}.\n\n" +
                          "Open the release page to download the new MSIX and sideload it (Xbox Dev Mode).",
                PrimaryButtonText = "Open Release Page",
                SecondaryButtonText = "Later"
            };

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return false;

            try
            {
                return await Launcher.LaunchUriAsync(new Uri(info.ReleaseUrl));
            }
            catch (Exception ex)
            {
                P2PDiagnostics.Log($"[update] launch release page failed {ex.Message}");
                return false;
            }
        }

        private static Version ParseVersion(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;

            string text = tag.Trim().TrimStart('v', 'V');
            int dash = text.IndexOf('-');
            if (dash >= 0) text = text.Substring(0, dash);

            var parts = text.Split('.');
            if (parts.Length == 0) return null;

            var numbers = new int[4];
            for (int i = 0; i < parts.Length && i < 4; i++)
            {
                if (!int.TryParse(parts[i], out numbers[i])) return null;
            }
            return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
        }
    }
}
