using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace Nuvio.Linux;

/// <summary>Loads the shared Nuvio DR brand assets copied from NuvioXbox/Assets at build/publish time.</summary>
public static class AppAssets
{
    private static Bitmap _mark;
    private static Bitmap _wordmark;
    private static bool _markTried;
    private static bool _wordmarkTried;

    public static Bitmap Mark => LoadBitmap(ref _mark, ref _markTried, "app_logo_mark.png");
    public static Bitmap Wordmark => LoadBitmap(ref _wordmark, ref _wordmarkTried, "app_logo_wordmark.png");

    private static Bitmap LoadBitmap(ref Bitmap slot, ref bool tried, string fileName)
    {
        if (tried) return slot;
        tried = true;
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
            if (File.Exists(path)) slot = new Bitmap(path);
        }
        catch
        {
        }
        return slot;
    }

    public static WindowIcon LoadWindowIcon()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "app_logo_mark.png");
            if (File.Exists(path)) return new WindowIcon(path);
        }
        catch
        {
        }
        return null;
    }
}
