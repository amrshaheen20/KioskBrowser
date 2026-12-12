using System.IO;
using System.Runtime.InteropServices;

namespace KioskBrowser.Services;

/// <summary>Writes %LOCALAPPDATA%\KioskBrowser\startup.log and can show a plain Windows message
/// (works even when WPF could not start, e.g. a crash during start-up).</summary>
public static class StartupLog
{
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KioskBrowser", "startup.log");

    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 256 * 1024) File.Delete(FilePath);
            File.AppendAllText(FilePath, $"[{DateTime.Now:s}] [pid {Compat.ProcessId}] {message}{Environment.NewLine}");
        }
        catch
        {
            // logging must never be the reason the browser fails
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public static void ShowNative(string text)
    {
        try { MessageBoxW(IntPtr.Zero, text, "Kiosk Browser", 0x10 /* MB_ICONERROR */ | 0x00010000 /* MB_SETFOREGROUND */); }
        catch { }
    }
}
