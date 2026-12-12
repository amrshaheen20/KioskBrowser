using System.Diagnostics;
using System.IO;

namespace KioskBrowser.Services;

/// <summary>
/// Supervisor: starts the browser and starts it again if it crashes or hangs.
/// Stops when the browser exits normally (admin PIN close) or hands over to the updater.
/// </summary>
public static class WatchdogService
{
    public const int ExitUpdateStarted = 42;   // installer launched: supervisor must exit so files can be replaced
    public const int ExitRestartRequested = 43; // "restart the browser" exit action
    public const int ExitAlreadyRunning = 44;   // another browser instance owns the session; wait and try later

    public const string PidVariable = "AMR_WATCHDOG_PID";

    private static readonly TimeSpan HangLimit = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(2);
    private const int FastCrashLimit = 5;

    /// <summary>True when this browser process was started by the supervisor.</summary>
    public static bool IsSupervised =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PidVariable));

    public static int Run()
    {
        using var mutex = new Mutex(true, @"Local\KioskBrowser.Watchdog", out var first);
        if (!first) return 0; // a supervisor is already running in this session

        var exe = Compat.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return 1;

        var crashes = new Queue<DateTime>();

        while (true)
        {
            var started = DateTime.UtcNow;
            int code;
            try
            {
                code = RunOnce(exe);
            }
            catch (Exception ex)
            {
                Log("Could not start the browser: " + ex.Message);
                code = -1;
            }

            WebViewCleanup.KillOrphans();

            if (code == 0)
            {
                Log("Browser closed normally; supervisor stops.");
                return 0;
            }

            if (code == ExitUpdateStarted)
            {
                Log("Update started; supervisor stops (the updater starts it again).");
                return 0;
            }

            if (code == ExitAlreadyRunning)
            {
                Log("Another browser instance is running; waiting.");
                Thread.Sleep(10000);
                continue;
            }

            if (code == ExitRestartRequested)
            {
                Log("Restart requested by the browser.");
                Thread.Sleep(1500);
                continue;
            }

            // Crash / kill / hang.
            var now = DateTime.UtcNow;
            crashes.Enqueue(now);
            while (crashes.Count > 0 && now - crashes.Peek() > CrashWindow) crashes.Dequeue();

            var ranFor = now - started;
            var delay = crashes.Count >= FastCrashLimit ? TimeSpan.FromSeconds(30) : TimeSpan.FromSeconds(2);
            Log($"Browser ended unexpectedly (exit code {code}, ran {ranFor.TotalSeconds:0}s). Restart in {delay.TotalSeconds:0}s.");
            Thread.Sleep(delay);
        }
    }

    private static int RunOnce(string exe)
    {
        var info = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false
        };
        info.EnvironmentVariables[PidVariable] = Compat.ProcessId.ToString();

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Process.Start returned null.");

        DateTime? unresponsiveSince = null;
        while (!process.WaitForExit(5000))
        {
            bool responding;
            try
            {
                process.Refresh();
                responding = process.MainWindowHandle == IntPtr.Zero || process.Responding;
            }
            catch
            {
                continue;
            }

            if (responding)
            {
                unresponsiveSince = null;
                continue;
            }

            unresponsiveSince ??= DateTime.UtcNow;
            if (DateTime.UtcNow - unresponsiveSince.Value >= HangLimit)
            {
                Log("Browser is not responding; killing it.");
                try { Compat.KillTree(process); } catch { }
                process.WaitForExit(10000);
                return -2;
            }
        }

        return process.ExitCode;
    }

    private static void Log(string message)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KioskBrowser");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "watchdog.log");
            if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024)
                File.Delete(path);
            File.AppendAllText(path, $"[{DateTime.Now:s}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never stop the supervisor.
        }
    }
}
