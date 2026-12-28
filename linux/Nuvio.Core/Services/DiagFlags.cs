using System;
using System.IO;
using Newtonsoft.Json.Linq;

namespace Nuvio.Core.Services
{
    /// <summary>Runtime diagnostic switches read from config/diag-flags.json.</summary>
    public static class DiagFlags
    {
        public static bool Loaded { get; private set; }
        public static bool LogAllImageEvents { get; private set; }

        public static void Load()
        {
            if (Loaded) return;
            Loaded = true;
            try
            {
                string path = Path.Combine(AppPaths.ConfigDir, "diag-flags.json");
                if (!File.Exists(path)) return;
                var obj = JObject.Parse(File.ReadAllText(path));
                LogAllImageEvents = obj.Value<bool?>("LogAllImageEvents") ?? false;
            }
            catch
            {
            }
        }

        public static string Describe() => $"loaded={Loaded} LogAllImageEvents={(LogAllImageEvents ? 1 : 0)}";
    }
}
