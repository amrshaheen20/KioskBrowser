using System.Runtime.CompilerServices;
using KioskBrowser.Services;

namespace KioskBrowser;

public static class Program
{
    /// <summary>Exit code the browser asks for (see <see cref="WatchdogService"/>); null = normal.</summary>
    public static int? RequestedExitCode { get; set; }

    [STAThread]
    public static int Main(string[] args)
    {
#if NETFRAMEWORK
        try
        {
            System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072 /* TLS 1.2 */ | (System.Net.SecurityProtocolType)12288 /* TLS 1.3 */;
        }
        catch { }
#endif
        StartupLog.Write($"Start v{typeof(Program).Assembly.GetName().Version} args=[{string.Join(" ", args)}] exe={Compat.ProcessPath} " +
                         $"os={Environment.OSVersion.Version} 64bit={Environment.Is64BitProcess} runtime={Environment.Version}");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            StartupLog.Write("UNHANDLED: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            StartupLog.Write("UNOBSERVED TASK: " + e.Exception);

        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            StartupLog.Write("FATAL: " + ex);
            StartupLog.ShowNative("تعذر تشغيل المتصفح:\n" + ex.Message + "\n\nالتفاصيل في الملف:\n" + StartupLog.FilePath);
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        // Supervisor mode: no WPF is loaded here, so the exe is not kept busy by UI libraries.
        if (args.Any(a => string.Equals(a, "--watchdog", StringComparison.OrdinalIgnoreCase)))
            return WatchdogService.Run();

        return RunBrowser();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunBrowser()
    {
        // One browser per Windows session. A second start (shell policy + startup entry + shortcut, ...)
        // would fight over the WebView2 profile folder and show an error, so it just exits.
        using var instance = new Mutex(true, @"Local\KioskBrowser.Instance", out var firstInstance);
        if (!firstInstance)
        {
            StartupLog.Write("Another browser instance is already running; this one exits.");
            if (!WatchdogService.IsSupervised)
                StartupLog.ShowNative("المتصفح يعمل بالفعل (ربما في الخلفية أو خلف نافذة أخرى).\nلو لا تراه: افتح Task Manager وأنهِ KioskBrowser.exe ثم شغّله من جديد.");
            return WatchdogService.IsSupervised ? WatchdogService.ExitAlreadyRunning : 0;
        }

        var app = new App();
        app.DispatcherUnhandledException += (_, e) => StartupLog.Write("UI EXCEPTION: " + e.Exception);
        app.InitializeComponent();
        StartupLog.Write("WPF started.");
        var code = app.Run();
        StartupLog.Write("Exit code " + (RequestedExitCode ?? code));
        return RequestedExitCode ?? code;
    }
}
