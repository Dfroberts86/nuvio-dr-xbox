using System;
using System.IO;
using System.Text;
using Windows.Data.Json;
using Windows.Storage;

namespace NuvioXbox.Services
{
    /// <summary>
    /// Runtime diagnostic switches for the Knightfall / subtitle investigation.
    /// Read once from LocalState\diag-flags.json during app launch. Missing file
    /// or missing key means false. Edit the JSON file (for example through the
    /// Xbox Device Portal file API) and relaunch the app -- no rebuild needed.
    ///
    /// Example:
    /// {
    ///   "SkipHomeContent": false,
    ///   "SkipUpdateCheck": false,
    ///   "DisableHomeCache": false,
    ///   "KeepHomeVisualsOnLeave": false,
    ///   "KeepDetailVisualsOnLeave": false,
    ///   "DisableDetailImages": false,
    ///   "DisableEpisodeThumbs": false,
    ///   "DisableTemplateImages": false,
    ///   "DisableHeroImage": false,
    ///   "LogAllImageEvents": false
    /// }
    /// </summary>
    internal static class DiagFlags
    {
        public static bool Loaded { get; private set; }

        /// <summary>Home OnNavigatedTo does nothing except focus: blank Home for the return test.</summary>
        public static bool SkipHomeContent { get; private set; }

        /// <summary>Skip the GitHub update check/prompt when Home is navigated to.</summary>
        public static bool SkipUpdateCheck { get; private set; }

        /// <summary>Disable Home's NavigationCacheMode=Required so Detail->Home creates a fresh page.</summary>
        public static bool DisableHomeCache { get; private set; }

        /// <summary>Home OnNavigatedFrom keeps catalog/CW ItemsSource and hero image alive.</summary>
        public static bool KeepHomeVisualsOnLeave { get; private set; }

        /// <summary>DetailPage OnNavigatedFrom keeps lists and poster/backdrop images alive.</summary>
        public static bool KeepDetailVisualsOnLeave { get; private set; }

        /// <summary>DetailPage.SetImage renders no poster/backdrop (preview or full meta).</summary>
        public static bool DisableDetailImages { get; private set; }

        /// <summary>Skip episode thumbnails (SafeImageSourceConverter parameter 192).</summary>
        public static bool DisableEpisodeThumbs { get; private set; }

        /// <summary>All SafeImageSourceConverter tiles render nothing.</summary>
        public static bool DisableTemplateImages { get; private set; }

        /// <summary>Home hero backdrop image is not loaded.</summary>
        public static bool DisableHeroImage { get; private set; }

        /// <summary>Keep verbose image logging enabled for the whole session.</summary>
        public static bool LogAllImageEvents { get; private set; }

        public static void Load()
        {
            if (Loaded) return;
            Loaded = true;
            try
            {
                string path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "diag-flags.json");
                if (!File.Exists(path)) return;

                string text = File.ReadAllText(path, Encoding.UTF8);
                if (!JsonObject.TryParse(text, out JsonObject obj) || obj == null) return;

                SkipHomeContent = ReadBool(obj, "SkipHomeContent");
                SkipUpdateCheck = ReadBool(obj, "SkipUpdateCheck");
                DisableHomeCache = ReadBool(obj, "DisableHomeCache");
                KeepHomeVisualsOnLeave = ReadBool(obj, "KeepHomeVisualsOnLeave");
                KeepDetailVisualsOnLeave = ReadBool(obj, "KeepDetailVisualsOnLeave");
                DisableDetailImages = ReadBool(obj, "DisableDetailImages");
                DisableEpisodeThumbs = ReadBool(obj, "DisableEpisodeThumbs");
                DisableTemplateImages = ReadBool(obj, "DisableTemplateImages");
                DisableHeroImage = ReadBool(obj, "DisableHeroImage");
                LogAllImageEvents = ReadBool(obj, "LogAllImageEvents");
            }
            catch
            {
            }
        }

        public static string Describe()
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append("loaded=").Append(Loaded);
                Append(sb, "SkipHomeContent", SkipHomeContent);
                Append(sb, "SkipUpdateCheck", SkipUpdateCheck);
                Append(sb, "DisableHomeCache", DisableHomeCache);
                Append(sb, "KeepHomeVisualsOnLeave", KeepHomeVisualsOnLeave);
                Append(sb, "KeepDetailVisualsOnLeave", KeepDetailVisualsOnLeave);
                Append(sb, "DisableDetailImages", DisableDetailImages);
                Append(sb, "DisableEpisodeThumbs", DisableEpisodeThumbs);
                Append(sb, "DisableTemplateImages", DisableTemplateImages);
                Append(sb, "DisableHeroImage", DisableHeroImage);
                Append(sb, "LogAllImageEvents", LogAllImageEvents);
                return sb.ToString();
            }
            catch
            {
                return "(describe failed)";
            }
        }

        private static void Append(StringBuilder sb, string name, bool value)
        {
            sb.Append(' ').Append(name).Append('=').Append(value ? '1' : '0');
        }

        private static bool ReadBool(JsonObject obj, string key)
        {
            try
            {
                if (!obj.ContainsKey(key)) return false;
                var value = obj[key];
                if (value == null || value.ValueType != JsonValueType.Boolean) return false;
                return value.GetBoolean();
            }
            catch
            {
                return false;
            }
        }
    }
}
