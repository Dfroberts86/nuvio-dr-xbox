using System;
using System.IO;

namespace Nuvio.Core.Services
{
    /// <summary>
    /// Applies owner-only (0600/0700) permissions to sensitive files/dirs on
    /// Unix so tokens in config files aren't world-readable.
    /// </summary>
    internal static class SecureFiles
    {
        public static void EnsurePrivateDirectory(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                {
                    File.SetUnixFileMode(path,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }
            catch
            {
            }
        }

        public static void EnsurePrivateFile(string path)
        {
            try
            {
                if (File.Exists(path) && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
                {
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
            }
            catch
            {
            }
        }
    }
}
