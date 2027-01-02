using System;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Nuvio.Core.Services
{
    public sealed class UpdateInfo
    {
        public bool IsUpdateAvailable { get; set; }
        public string LatestVersionText { get; set; } = string.Empty;
        public string ReleaseName { get; set; } = string.Empty;
        public string ReleaseUrl { get; set; } = string.Empty;
        public string ReleaseBody { get; set; } = string.Empty;
        public string LinuxAssetName { get; set; } = string.Empty;
        public string LinuxAssetDownloadUrl { get; set; } = string.Empty;
        public string LinuxChecksumUrl { get; set; } = string.Empty;
        public long LinuxAssetSize { get; set; }
        public bool HasLinuxAsset => !string.IsNullOrWhiteSpace(LinuxAssetDownloadUrl);
    }

    /// <summary>Checks the project's GitHub latest release and performs self-updates on Linux.</summary>
    public static class UpdateService
    {
        private const string LatestReleaseApiUrl =
            "https://api.github.com/repos/Dfroberts86/nuvio-dr-xbox/releases/latest";
        private const string LinuxAssetSuffix = "-Linux-x64.tar.gz";

        private static readonly HttpClient Http = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(15));

        public static Version CurrentVersion
        {
            get
            {
                try { return ParseVersion(AppInfo.Version) ?? new Version(0, 0, 0, 0); }
                catch { return new Version(0, 0, 0, 0); }
            }
        }

        public static string CurrentVersionText => AppInfo.Version;

        public static async Task<UpdateInfo> CheckAsync()
        {
            var info = new UpdateInfo();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var response = await Http.SendAsync(request);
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

                if (json["assets"] is JArray assets)
                {
                    foreach (var asset in assets.OfType<JObject>())
                    {
                        string assetName = asset.Value<string>("name") ?? string.Empty;
                        string downloadUrl = asset.Value<string>("browser_download_url") ?? string.Empty;
                        long size = asset.Value<long?>("size") ?? 0;
                        if (assetName.EndsWith(LinuxAssetSuffix, StringComparison.OrdinalIgnoreCase))
                        {
                            info.LinuxAssetName = assetName;
                            info.LinuxAssetDownloadUrl = downloadUrl;
                            info.LinuxAssetSize = size;
                        }
                        else if (assetName.EndsWith(LinuxAssetSuffix + ".sha256", StringComparison.OrdinalIgnoreCase))
                        {
                            info.LinuxChecksumUrl = downloadUrl;
                        }
                    }
                }

                var latest = ParseVersion(tag);
                string latestText = string.IsNullOrWhiteSpace(tag) ? string.Empty : tag.Trim().TrimStart('v', 'V');
                if (latest == null && !string.IsNullOrWhiteSpace(latestText))
                    latest = ParseVersion(latestText);
                info.LatestVersionText = string.IsNullOrWhiteSpace(latestText)
                    ? (latest != null ? FormatVersion(latest) : string.Empty)
                    : latestText;
                info.IsUpdateAvailable = latest != null && latest > CurrentVersion;

                P2PDiagnostics.Log(
                    $"[update] latest={tag} current={CurrentVersionText} available={info.IsUpdateAvailable} linuxAsset={info.LinuxAssetName}");
            }
            catch (Exception ex)
            {
                P2PDiagnostics.Log($"[update] check error {ex.Message}");
            }
            return info;
        }

        /// <summary>
        /// Downloads the Linux release archive, verifies its optional SHA-256 checksum,
        /// extracts it and replaces the files in the current installation directory.
        /// Returns true when the files on disk have been updated (caller should restart).
        /// </summary>
        public static async Task<bool> DownloadAndInstallAsync(UpdateInfo info, Action<string> onStatus = null)
        {
            if (info == null || !info.HasLinuxAsset) return false;
            string baseDir = NormalizeDir(AppContext.BaseDirectory);
            EnsureInstallWritable(baseDir);

            string workDir = Path.Combine(Path.GetTempPath(), "nuvio-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            try
            {
                string archivePath = Path.Combine(workDir, "nuvio-update.tar.gz");
                onStatus?.Invoke("Downloading update...");
                using (var http = AppInfo.CreateHttpClient(TimeSpan.FromMinutes(10)))
                using (var response = await http.GetAsync(info.LinuxAssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    long total = response.Content.Headers.ContentLength ?? info.LinuxAssetSize;
                    using var input = await response.Content.ReadAsStreamAsync();
                    using var output = File.Create(archivePath);
                    byte[] buffer = new byte[81920];
                    long done = 0;
                    int lastPercent = -1;
                    var sw = Stopwatch.StartNew();
                    int read;
                    while ((read = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await output.WriteAsync(buffer, 0, read);
                        done += read;
                        int percent = total > 0 ? (int)Math.Min(100, done * 100 / total) : -1;
                        if (percent != lastPercent && (percent < 0 || percent == 100 || sw.ElapsedMilliseconds >= 250))
                        {
                            lastPercent = percent;
                            onStatus?.Invoke(percent >= 0
                                ? $"Downloading update... {percent}%"
                                : $"Downloading update... {done / (1024 * 1024)} MB");
                            sw.Restart();
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(info.LinuxChecksumUrl))
                {
                    onStatus?.Invoke("Verifying update...");
                    using var http = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(30));
                    string checksumText = await http.GetStringAsync(info.LinuxChecksumUrl);
                    string expected = (checksumText ?? string.Empty).Trim()
                        .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .FirstOrDefault() ?? string.Empty;
                    if (expected.Length != 64)
                        throw new InvalidDataException("Update checksum file is invalid.");
                    using var verifyStream = File.OpenRead(archivePath);
                    string actual = Convert.ToHexString(SHA256.HashData(verifyStream));
                    if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Update download did not match the published SHA-256 checksum.");
                }

                onStatus?.Invoke("Extracting update...");
                string extractDir = Path.Combine(workDir, "extracted");
                Directory.CreateDirectory(extractDir);
                string extractRoot = NormalizeDir(extractDir) + Path.DirectorySeparatorChar;
                using (var archiveStream = File.OpenRead(archivePath))
                using (var gzip = new GZipStream(archiveStream, CompressionMode.Decompress))
                using (var reader = new TarReader(gzip))
                {
                    TarEntry entry;
                    while ((entry = reader.GetNextEntry()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(entry.Name)) continue;
                        string normalized = entry.Name.Replace('\\', '/').TrimStart('/');
                        string[] parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length == 0) continue;
                        if (parts.Any(p => p == ".." || p == "."))
                            throw new InvalidDataException("Update archive contains an unsafe path.");
                        string target = Path.GetFullPath(Path.Combine(extractDir, Path.Combine(parts)));
                        if (!target.StartsWith(extractRoot, StringComparison.Ordinal))
                            throw new InvalidDataException("Update archive contains an unsafe path.");

                        if (entry.EntryType == TarEntryType.Directory)
                        {
                            Directory.CreateDirectory(target);
                            continue;
                        }
                        if (entry.DataStream == null) continue;
                        string parent = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        using var outStream = File.Create(target);
                        await entry.DataStream.CopyToAsync(outStream);
                    }
                }

                string stagedRoot = null;
                if (File.Exists(Path.Combine(extractDir, "nuvio"))) stagedRoot = extractDir;
                else
                {
                    foreach (string dir in Directory.GetDirectories(extractDir))
                    {
                        if (File.Exists(Path.Combine(dir, "nuvio")))
                        {
                            stagedRoot = dir;
                            break;
                        }
                    }
                }
                if (stagedRoot == null)
                    throw new InvalidDataException("Update archive does not contain a Nuvio executable.");

                onStatus?.Invoke("Installing update...");
                // Atomic-ish swap: stage the full new tree next to the install,
                // rename old -> backup, new -> install, then drop the backup.
                // Interruption leaves either the old or the new tree intact, and
                // a failed swap rolls back to the backup.
                string parentDir = Path.GetDirectoryName(baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? baseDir;
                string installName = Path.GetFileName(baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(installName)) installName = "nuvio";
                string backupDir = Path.Combine(parentDir, "." + installName + ".backup-" + Guid.NewGuid().ToString("N"));
                string newDir = Path.Combine(parentDir, "." + installName + ".new-" + Guid.NewGuid().ToString("N"));
                try
                {
                    CopyDirectory(stagedRoot, newDir);
                    try { Directory.Move(baseDir, backupDir); }
                    catch (Exception ex) { throw new InvalidOperationException("Could not back up current installation for update.", ex); }
                    try
                    {
                        Directory.Move(newDir, baseDir);
                    }
                    catch
                    {
                        try { Directory.Move(backupDir, baseDir); } catch { }
                        throw;
                    }
                    try { Directory.Delete(backupDir, recursive: true); } catch { }
                }
                finally
                {
                    try { if (Directory.Exists(newDir)) Directory.Delete(newDir, recursive: true); } catch { }
                }

                string appExe = Path.Combine(baseDir, "nuvio");
                if (!OperatingSystem.IsWindows() && File.Exists(appExe))
                {
                    try
                    {
                        File.SetUnixFileMode(appExe,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    }
                    catch
                    {
                    }
                }

                onStatus?.Invoke("Update installed.");
                P2PDiagnostics.Log($"[update] installed {info.LatestVersionText} into {baseDir}");
                return true;
            }
            finally
            {
                try { Directory.Delete(workDir, true); } catch { }
            }
        }

        private static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string dest = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, dest, overwrite: true);
            }
            foreach (string dir in Directory.GetDirectories(sourceDir))
            {
                CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
            }
        }

        private static void EnsureInstallWritable(string baseDir)
        {
            try
            {
                string probe = Path.Combine(baseDir, ".nuvio-update-write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch
            {
                throw new InvalidOperationException(
                    "This Nuvio installation is in a read-only or system-protected folder. Update it with your package manager, or download the release from GitHub.");
            }
        }

        private static string NormalizeDir(string path)
        {
            return (path ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>Launches the updated Nuvio executable and exits the running instance.</summary>
        public static void RestartApp()
        {
            try
            {
                string baseDir = NormalizeDir(AppContext.BaseDirectory);
                string exe = Path.Combine(baseDir, "nuvio");
                if (File.Exists(exe))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exe,
                        WorkingDirectory = baseDir,
                        UseShellExecute = false
                    });
                }
                else
                {
                    string dll = Path.Combine(baseDir, "nuvio.dll");
                    if (File.Exists(dll))
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = "dotnet",
                            WorkingDirectory = baseDir,
                            UseShellExecute = false
                        };
                        psi.ArgumentList.Add(dll);
                        Process.Start(psi);
                    }
                }
            }
            catch (Exception ex)
            {
                P2PDiagnostics.Log($"[update] restart failed {ex.Message}");
            }
            Environment.Exit(0);
        }

        public static string FormatVersion(Version v)
        {
            if (v == null) return string.Empty;
            return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}.{Math.Max(0, v.Revision)}";
        }

        public static Version ParseVersion(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            string text = tag.Trim().TrimStart('v', 'V');
            int dash = text.IndexOf('-');
            if (dash >= 0) text = text.Substring(0, dash);
            int plus = text.IndexOf('+');
            if (plus >= 0) text = text.Substring(0, plus);
            var parts = text.Split('.');
            if (parts.Length == 0) return null;

            var numbers = new int[4];
            for (int i = 0; i < parts.Length && i < 4; i++)
            {
                if (!int.TryParse(parts[i], out numbers[i])) return null;
            }
            return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
        }

        public static string SanitizeReleaseNotes(string body)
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
                    while (true)
                    {
                        int open = line.IndexOf("](", StringComparison.Ordinal);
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
                        sb.Append('\n');
                        continue;
                    }
                    blankRun = 0;
                    sb.Append(line).Append('\n');
                    if (sb.Length > 1400) break;
                }
                string result = sb.ToString().Trim();
                return result.Length > 1400 ? result.Substring(0, 1400).TrimEnd() + "..." : result;
            }
            catch
            {
                return string.Empty;
            }
        }

        public static async Task<bool> OpenReleasePageAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return false;
            try
            {
                if (OperatingSystem.IsLinux())
                {
                    var psi = new ProcessStartInfo("xdg-open")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    psi.ArgumentList.Add(uri.AbsoluteUri);
                    Process.Start(psi);
                }
                else
                {
                    Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                }
                await Task.CompletedTask;
                return true;
            }
            catch (Exception ex)
            {
                P2PDiagnostics.Log($"[update] open release page failed {ex.Message}");
                return false;
            }
        }
    }
}
