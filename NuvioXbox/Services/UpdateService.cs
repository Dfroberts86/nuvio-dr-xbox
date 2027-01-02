using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.System;
using Windows.System.Profile;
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
        public string ReleaseBody { get; set; } = string.Empty;
        public string AssetName { get; set; } = string.Empty;
        public string AssetDownloadUrl { get; set; } = string.Empty;
        public string ChecksumDownloadUrl { get; set; } = string.Empty;
    }

    public static class UpdateService
    {
        private const string LatestReleaseApiUrl =
            "https://api.github.com/repos/Dfroberts86/nuvio-dr-xbox/releases/latest";

        private static readonly HttpClient _http = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(15));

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
                        info.ReleaseBody = (string)json["body"] ?? string.Empty;

                        var assets = json["assets"] as JArray;
                        if (assets != null)
                        {
                            foreach (var asset in assets.OfType<JObject>())
                            {
                                string assetName = asset.Value<string>("name") ?? string.Empty;
                                if (assetName.EndsWith(".msix", StringComparison.OrdinalIgnoreCase))
                                {
                                    info.AssetName = assetName;
                                    info.AssetDownloadUrl = asset.Value<string>("browser_download_url") ?? string.Empty;
                                }
                                else if (assetName.EndsWith(".msix.sha256", StringComparison.OrdinalIgnoreCase))
                                {
                                    info.ChecksumDownloadUrl = asset.Value<string>("browser_download_url") ?? string.Empty;
                                }
                            }
                        }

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

        public static bool IsPcDevice()
        {
            try
            {
                string family = AnalyticsInfo.VersionInfo.DeviceFamily ?? string.Empty;
                return string.Equals(family, "Windows.Desktop", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // Returns true if the user chose to act on the update (download/install
        // on PC, or opened the release page).
        public static async Task<bool> ShowUpdatePromptAsync(UpdateInfo info)
        {
            if (info == null || string.IsNullOrEmpty(info.ReleaseUrl)) return false;

            bool pc = IsPcDevice();
            string notes = SanitizeReleaseNotes(info.ReleaseBody);
            var content = new StringBuilder();
            content.Append($"{info.ReleaseName} ({info.LatestVersionText}) is available.\n");
            content.Append($"You have {CurrentVersionText}.");
            if (!string.IsNullOrWhiteSpace(notes))
            {
                content.Append($"\n\nWhat's new:\n{notes}");
            }
            content.Append(pc
                ? "\n\nUpdate Now downloads the release and opens the installer. Your sign-in and data are preserved."
                : "\n\nOpen Release Page downloads the MSIX to sideload in Device Portal / WinAppDeployCmd.");

            var dialog = new ContentDialog
            {
                Title = "Update available",
                Content = content.ToString(),
                PrimaryButtonText = pc ? "Update Now" : "Open Release Page",
                SecondaryButtonText = "Later"
            };

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return false;

            if (pc && await DownloadAndInstallAsync(info))
            {
                return true;
            }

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

        // PC only: download the release MSIX into LocalFolder\Updates and
        // open it with the OS installer (App Installer handles in-place
        // upgrade, preserving sign-in/data). Returns true if the installer
        // was launched.
        public static async Task<bool> DownloadAndInstallAsync(UpdateInfo info)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.AssetDownloadUrl)) return false;
            try
            {
                P2PDiagnostics.Log($"[update] downloading asset {info.AssetName}");
                var folder = await ApplicationData.Current.LocalFolder
                    .CreateFolderAsync("Updates", CreationCollisionOption.OpenIfExists);
                string fileName = string.IsNullOrWhiteSpace(info.AssetName) ? "NuvioXbox.msix" : info.AssetName;
                var tempFile = await folder.CreateFileAsync(fileName + ".tmp", CreationCollisionOption.ReplaceExisting);
                long downloaded = 0;
                using (var http = AppInfo.CreateHttpClient(TimeSpan.FromMinutes(10)))
                using (var response = await http.GetAsync(new Uri(info.AssetDownloadUrl), HttpCompletionOption.ResponseHeadersRead))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        P2PDiagnostics.Log($"[update] asset download HTTP {(int)response.StatusCode}");
                        return false;
                    }
                    using (var input = await response.Content.ReadAsStreamAsync())
                    using (var output = await tempFile.OpenStreamForWriteAsync())
                    {
                        byte[] buffer = new byte[81920];
                        int read;
                        while ((read = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                        {
                            await output.WriteAsync(buffer, 0, read);
                            downloaded += read;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(info.ChecksumDownloadUrl))
                {
                    using (var http = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(30)))
                    {
                        string checksumText = await http.GetStringAsync(info.ChecksumDownloadUrl);
                        string expected = (checksumText ?? string.Empty).Trim()
                            .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                            .FirstOrDefault() ?? string.Empty;
                        if (expected.Length != 64)
                        {
                            P2PDiagnostics.Log("[update] checksum file invalid");
                            return false;
                        }
                        string actual;
                        using (var stream = await tempFile.OpenStreamForReadAsync())
                        using (var sha = SHA256.Create())
                        {
                            actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
                        }
                        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        {
                            P2PDiagnostics.Log("[update] MSIX checksum mismatch");
                            return false;
                        }
                    }
                }

                var file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
                using (var input = await tempFile.OpenStreamForReadAsync())
                using (var output = await file.OpenStreamForWriteAsync())
                {
                    await input.CopyToAsync(output);
                }
                try { await tempFile.DeleteAsync(); } catch { }

                P2PDiagnostics.Log($"[update] downloaded {downloaded} bytes, launching installer");
                return await Launcher.LaunchFileAsync(file);
            }
            catch (Exception ex)
            {
                P2PDiagnostics.Log($"[update] download/install failed {ex.Message}");
                return false;
            }
        }

        private static string SanitizeReleaseNotes(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return string.Empty;
            try
            {
                string text = body.Replace("\r\n", "\n").Replace("\r", "\n");
                var sb = new StringBuilder();
                int blankRun = 0;
                foreach (string rawLine in text.Split('\n'))
                {
                    string line = rawLine.Trim();
                    // Strip markdown link/image syntax, keep link text.
                    while (true)
                    {
                        int open = line.IndexOf("](");
                        if (open < 0) break;
                        int close = line.IndexOf(')', open);
                        if (close < 0) break;
                        int start = line.LastIndexOf('[', open);
                        if (start < 0) break;
                        line = line.Substring(0, start) + line.Substring(start + 1, open - start - 1) +
                               line.Substring(close + 1);
                    }
                    bool bullet = line.StartsWith("- ", StringComparison.Ordinal) ||
                                  line.StartsWith("* ", StringComparison.Ordinal);
                    line = line.Replace("**", string.Empty)
                               .Replace("__", string.Empty)
                               .Replace("`", string.Empty)
                               .TrimStart('#', ' ', '*', '+')
                               .Trim();
                    if (bullet)
                        line = "* " + line.TrimStart('-', ' ').Trim();
                    if (line.Length == 0)
                    {
                        blankRun++;
                        if (blankRun > 1) continue;
                        sb.Append("\n");
                        continue;
                    }
                    blankRun = 0;
                    sb.Append(line).Append("\n");
                    if (sb.Length > 1200) break;
                }
                string result = sb.ToString().Trim();
                return result.Length > 1200 ? result.Substring(0, 1200).TrimEnd() + "..." : result;
            }
            catch { return string.Empty; }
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
