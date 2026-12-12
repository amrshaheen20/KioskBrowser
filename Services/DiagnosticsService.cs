using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace KioskBrowser.Services;

/// <summary>Builds the text of the "التشخيص" page: versions, watchdog state, recent crashes, log locations.</summary>
public static class DiagnosticsService
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KioskBrowser");

    public static string WatchdogLog => Path.Combine(DataDir, "watchdog.log");

    public static string Build()
    {
        var sb = new StringBuilder();
        void Line(string label, string value) => sb.Append(label.PadRight(22)).Append(": ").AppendLine(value);

        sb.AppendLine("=== الإصدارات ===");
        Line("المتصفح", Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "?");
        Line(".NET", RuntimeInformation.FrameworkDescription);
        Line("Windows", RuntimeInformation.OSDescription + " / " + RuntimeInformation.OSArchitecture);
        Line("WebView2 (قيد التشغيل)", ExtensionService.RuntimeVersion);
        Line("WebView2 (المثبّت)", WebView2Installed());
        Line("المستخدم", Environment.UserDomainName + "\\" + Environment.UserName);
        Line("مجلد البرنامج", AppContext.BaseDirectory);
        Line("مجلد البرنامج للكتابة", CanWrite(AppContext.BaseDirectory) ? "نعم" : "لا (قراءة فقط)");

        sb.AppendLine().AppendLine("=== العملية ===");
        Line("رقم العملية", Compat.ProcessId.ToString());
        try { Line("بدأت", Process.GetCurrentProcess().StartTime.ToString("yyyy-MM-dd HH:mm:ss")); } catch { }
        try { Line("الذاكرة المستخدمة", (Process.GetCurrentProcess().WorkingSet64 / 1024 / 1024) + " MB"); } catch { }
        Line("تحت إشراف watchdog", WatchdogService.IsSupervised ? "نعم" : "لا");
        Line("watchdog يعمل الآن", WatchdogRunning() ? "نعم" : "لا");

        sb.AppendLine().AppendLine("=== الأعطال (watchdog) ===");
        var crashes = ReadLines(WatchdogLog, 400).Where(l => l.Contains("ended unexpectedly") || l.Contains("not responding") || l.Contains("Could not start")).ToList();
        var today = DateTime.Now.Date;
        var last24 = crashes.Count(l => TryStamp(l, out var t) && DateTime.Now - t < TimeSpan.FromHours(24));
        Line("أعطال آخر 24 ساعة", last24.ToString());
        Line("آخر عطل", crashes.Count > 0 ? crashes[^1] : "لا يوجد");

        sb.AppendLine().AppendLine("=== المسارات ===");
        Line("مجلد البيانات", DataDir);
        Line("startup.log", FileInfoText(StartupLog.FilePath));
        Line("watchdog.log", FileInfoText(WatchdogLog));
        Line("ملف الإعدادات", FileInfoText(Path.Combine(AppContext.BaseDirectory, "browser-settings.json")));
        Line("كاش الهاتف (MTP)", MtpService.CacheDir);

        sb.AppendLine().AppendLine("=== آخر سطور startup.log ===");
        foreach (var l in ReadLines(StartupLog.FilePath, 15)) sb.AppendLine(l);

        sb.AppendLine().AppendLine("=== آخر سطور watchdog.log ===");
        foreach (var l in ReadLines(WatchdogLog, 15)) sb.AppendLine(l);

        return sb.ToString();
    }

    public static void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + DataDir + "\"") { UseShellExecute = true });
        }
        catch { }
    }

    /// <summary>Deletes the log files; returns how many could not be deleted.</summary>
    public static int ClearLogs()
    {
        var failed = 0;
        foreach (var f in new[] { StartupLog.FilePath, WatchdogLog })
        {
            try { if (File.Exists(f)) File.Delete(f); }
            catch { failed++; }
        }
        return failed;
    }

    private static string WebView2Installed()
    {
        try { return CoreWebView2Environment.GetAvailableBrowserVersionString() ?? "غير مثبّت"; }
        catch (Exception ex) { return "غير معروف (" + ex.Message + ")"; }
    }

    private static bool WatchdogRunning()
    {
        try
        {
            if (Mutex.TryOpenExisting(@"Local\KioskBrowser.Watchdog", out var m)) { m.Dispose(); return true; }
        }
        catch { }
        return false;
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    private static string FileInfoText(string path)
    {
        try
        {
            if (!File.Exists(path)) return path + "  (غير موجود)";
            var fi = new FileInfo(path);
            return $"{path}  ({fi.Length / 1024.0:0.#} KB)";
        }
        catch { return path; }
    }

    private static List<string> ReadLines(string path, int last)
    {
        try
        {
            if (!File.Exists(path)) return new List<string>();
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            var queue = new Queue<string>();
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                queue.Enqueue(line);
                if (queue.Count > last) queue.Dequeue();
            }
            return queue.ToList();
        }
        catch { return new List<string>(); }
    }

    // Log lines start with "[2026-12-10T13:51:00]".
    private static bool TryStamp(string line, out DateTime time)
    {
        time = default;
        if (line.Length < 21 || line[0] != '[') return false;
        return DateTime.TryParse(line.Substring(1, 19), out time);
    }
}
