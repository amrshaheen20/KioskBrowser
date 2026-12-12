using System.Diagnostics;
using System.IO;

namespace KioskBrowser.Services;

public static class WebViewCleanup
{
    /// <summary>
    /// After the browser has exited, WebView2 helper processes that still use our profile folder are leftovers
    /// (crash / kill). They hold memory and the profile lock, so end them before the next start.
    /// </summary>
    public static void KillOrphans()
    {
        try
        {
            const string script =
                "Get-CimInstance Win32_Process -Filter \"Name='msedgewebview2.exe'\" | " +
                "Where-Object { $_.CommandLine -like '*KioskBrowser*WebView2*' } | " +
                "ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }";

            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script.Replace("\"", "\\\"") + "\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            process?.WaitForExit(20000);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Orphan cleanup failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Before the WebView2 environment is created: end helper processes left over from an earlier run.
    /// They keep the profile folder in use with the OLD options, and WebView2 then fails with
    /// 0x8007139F ("not in the correct state"). Skipped while another browser instance is really running.
    /// </summary>
    public static void KillOrphansBeforeStart()
    {
        try
        {
            if (Process.GetProcessesByName("msedgewebview2").Length == 0) return;

            _ = int.TryParse(Environment.GetEnvironmentVariable(WatchdogService.PidVariable), out var watchdogPid);
            var otherBrowser = Process.GetProcessesByName("KioskBrowser")
                .Any(p => p.Id != Compat.ProcessId && p.Id != watchdogPid);
            if (otherBrowser) return;

            KillOrphans();
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Pre-start cleanup failed: " + ex.Message);
        }
    }
}
