using System;
using System.IO;
using System.Text;
using Windows.Storage;

namespace NuvioXbox.Services
{
    /// <summary>
    /// Lightweight, best-effort startup diagnostics for P2P playback.
    /// Writes to LocalState\p2p-startup.log so a slow start can be analysed
    /// after the fact without attaching a debugger to the Xbox.
    /// </summary>
    internal static class P2PDiagnostics
    {
        private static readonly object _lock = new object();
        private const long MaxLogBytes = 256 * 1024;

        public static void Log(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;

            try
            {
                string path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "p2p-startup.log");
                lock (_lock)
                {
                    try
                    {
                        var info = new FileInfo(path);
                        if (info.Exists && info.Length > MaxLogBytes)
                        {
                            File.Delete(path);
                        }
                    }
                    catch
                    {
                    }

                    File.AppendAllText(
                        path,
                        $"{DateTimeOffset.Now:HH:mm:ss.fff} {message}{Environment.NewLine}",
                        Encoding.UTF8);
                }
            }
            catch
            {
            }

            System.Diagnostics.Debug.WriteLine("[P2P] " + message);
        }
    }
}
