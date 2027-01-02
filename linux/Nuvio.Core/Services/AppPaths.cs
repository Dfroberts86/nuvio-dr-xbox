using System;
using System.IO;

namespace Nuvio.Core.Services
{
    /// <summary>
    /// XDG-compliant storage locations for the Linux/desktop port. Keeps the
    /// same file names as the UWP app so a migrated Nuvio folder works as-is.
    /// </summary>
    public static class AppPaths
    {
        static AppPaths()
        {
            try { EnsureCreated(); } catch { }
        }

        private static string Home =>
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        private static string Xdg(string envVar, string fallbackRelative)
        {
            string value = Environment.GetEnvironmentVariable(envVar);
            if (!string.IsNullOrWhiteSpace(value)) return value;
            return Path.Combine(Home, fallbackRelative);
        }

        public static string ConfigDir => Path.Combine(Xdg("XDG_CONFIG_HOME", ".config"), "nuvio");
        public static string DataDir => Path.Combine(Xdg("XDG_DATA_HOME", Path.Combine(".local", "share")), "nuvio");
        public static string CacheDir => Path.Combine(Xdg("XDG_CACHE_HOME", ".cache"), "nuvio");
        public static string StateDir => Path.Combine(Xdg("XDG_STATE_HOME", Path.Combine(".local", "state")), "nuvio");

        public static void EnsureCreated()
        {
            SecureFiles.EnsurePrivateDirectory(ConfigDir);
            SecureFiles.EnsurePrivateDirectory(DataDir);
            SecureFiles.EnsurePrivateDirectory(CacheDir);
            SecureFiles.EnsurePrivateDirectory(StateDir);
        }
    }
}
