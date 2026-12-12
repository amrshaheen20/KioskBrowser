using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace KioskBrowser.Services;

public sealed class UpdateService
{
    private static readonly HttpClient Http = CreateHttpClient();
    private readonly UpdateConfiguration _configuration;

    public Version CurrentVersion { get; } = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);

    public UpdateService()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "update-config.json");
        if (!File.Exists(path))
            throw new FileNotFoundException("ملف إعدادات التحديث update-config.json غير موجود.", path);

        _configuration = JsonSerializer.Deserialize<UpdateConfiguration>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("ملف إعدادات التحديث غير صالح.");

        if (string.IsNullOrWhiteSpace(_configuration.Owner) ||
            string.IsNullOrWhiteSpace(_configuration.Repository) ||
            string.IsNullOrWhiteSpace(_configuration.Branch) ||
            string.IsNullOrWhiteSpace(_configuration.ManifestPath))
            throw new InvalidDataException("بيانات مستودع GitHub غير مكتملة في update-config.json.");
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KioskBrowser-Updater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    /// <summary>Human-readable outcome of the last CheckAsync call (why there is, or is not, an update).</summary>
    public string LastCheckInfo { get; private set; } = "";

    private static Version Normalize(Version v) =>
        new(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    public bool IsPlaceholderRepository => _configuration.Owner.Equals("your-username", StringComparison.OrdinalIgnoreCase);

    public string ManifestUrl =>
        $"https://raw.githubusercontent.com/{Uri.EscapeDataString(_configuration.Owner)}/{Uri.EscapeDataString(_configuration.Repository)}/{Uri.EscapeDataString(_configuration.Branch)}/{_configuration.ManifestPath.TrimStart('/')}";

    public async Task<UpdateManifest?> CheckAsync(CancellationToken cancellationToken = default)
    {
        var manifestUrl = ManifestUrl + "?_=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var response = await Http.GetAsync(manifestUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // Not "up to date": the manifest simply could not be found (wrong owner/repo/branch/path, or a private repository).
            LastCheckInfo = "لم يُعثر على ملف التحديث (404): " + ManifestUrl +
                            "\nتأكد أن المستودع عام (Public) وأن المالك والمستودع والفرع والمسار في update-config.json صحيحة وأن الملف مرفوع.";
            return null;
        }
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var manifest = JsonSerializer.Deserialize<UpdateManifest>(json, JsonOptions)
            ?? throw new InvalidDataException("ملف latest.json فارغ أو غير صالح.");

        if (!Version.TryParse(NormalizeVersion(manifest.Version), out var latest))
            throw new InvalidDataException("رقم الإصدار في latest.json غير صالح.");

        latest = Normalize(latest);
        var current = Normalize(CurrentVersion);
        LastCheckInfo = $"الإصدار الحالي: {current}\nأحدث إصدار منشور: {latest}\n({ManifestUrl})";
        if (latest <= current)
            return null;

        if (!Uri.TryCreate(manifest.DownloadUrl, UriKind.Absolute, out var downloadUri) ||
            downloadUri.Scheme != Uri.UriSchemeHttps ||
            !downloadUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("رابط التحديث يجب أن يكون رابط HTTPS لحزمة داخل GitHub Releases.");

        if (string.IsNullOrWhiteSpace(manifest.Sha256) || manifest.Sha256.Length != 64 || !manifest.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("قيمة SHA-256 في latest.json غير صحيحة.");

        manifest.ParsedVersion = latest;
        return manifest;
    }

    public async Task<string> DownloadAndVerifyAsync(UpdateManifest manifest, CancellationToken cancellationToken = default)
    {
        var updateDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KioskBrowser", "Updates");
        Directory.CreateDirectory(updateDirectory);

        var packagePath = Path.Combine(updateDirectory, $"KioskBrowser-{manifest.ParsedVersion}.zip");
        using (var response = await Http.GetAsync(manifest.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var output = new FileStream(packagePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            await input.CopyToAsync(output, cancellationToken);
        }

        var actualHash = await Task.Run(() => Compat.Sha256FileHex(packagePath), cancellationToken);
        if (!Compat.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(actualHash.ToLowerInvariant()),
            System.Text.Encoding.ASCII.GetBytes((manifest.Sha256 ?? "").Trim().ToLowerInvariant())))
        {
            File.Delete(packagePath);
            throw new InvalidDataException("فشل التحقق من سلامة التحديث: SHA-256 غير مطابق.");
        }

        return packagePath;
    }

    private const string SystemTaskName = "KioskUpdate";

    /// <summary>
    /// For a standard (non-admin) user: if the install folder is read-only and the SYSTEM update task exists
    /// (registered at install time), start it. The task downloads and verifies the update by itself.
    /// </summary>
    public bool TryStartSystemUpdate()
    {
        try
        {
            if (CanWriteToInstallDirectory(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)))
                return false;

            var schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            foreach (var args in new[] { $"/query /tn {SystemTaskName}", $"/run /tn {SystemTaskName}" })
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = schtasks,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (process == null) return false;
                process.WaitForExit(15000);
                if (!process.HasExited || process.ExitCode != 0) return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("System update task failed: " + ex.Message);
            return false;
        }
    }

    public Process StartInstaller(string packagePath)
    {
        var scriptPath = Path.Combine(AppContext.BaseDirectory, "Updater", "ApplyUpdate.ps1");
        if (!File.Exists(scriptPath))
            throw new FileNotFoundException("ملف تثبيت التحديث غير موجود.", scriptPath);

        var installDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var canWrite = CanWriteToInstallDirectory(installDirectory);

        var arguments = new[]
        {
            "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath,
            "-ParentPid", Compat.ProcessId.ToString(),
            "-PackagePath", packagePath,
            "-InstallDirectory", installDirectory,
            "-ExecutableName", "KioskBrowser.exe"
        };

        // Started by the supervisor: the updater also waits for it to exit and starts it again afterwards.
        if (int.TryParse(Environment.GetEnvironmentVariable(WatchdogService.PidVariable), out var watchdogPid))
            arguments = arguments.Concat(new[] { "-WatchdogPid", watchdogPid.ToString(), "-LaunchArguments", "--watchdog" }).ToArray();

        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell\\v1.0\\powershell.exe"),
            Arguments = string.Join(" ", arguments.Select(QuoteArgument)),
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            Verb = canWrite ? "open" : "runas",
            WorkingDirectory = installDirectory
        };

        return Process.Start(startInfo) ?? throw new InvalidOperationException("تعذر تشغيل أداة تثبيت التحديث.");
    }

    private static string QuoteArgument(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    private static bool CanWriteToInstallDirectory(string directory)
    {
        var probe = Path.Combine(directory, ".amr-update-write-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            File.Delete(probe);
            return true;
        }
        catch
        {
            try { if (File.Exists(probe)) File.Delete(probe); } catch { }
            return false;
        }
    }

    private static string NormalizeVersion(string value) =>
        (value ?? string.Empty).Trim().TrimStart('v', 'V');
}

public sealed class UpdateConfiguration
{
    public string Owner { get; set; } = "amrshaheen20";
    public string Repository { get; set; } = "KioskBrowser";
    public string Branch { get; set; } = "main";
    public string ManifestPath { get; set; } = "update/latest.json";
}

public sealed class UpdateManifest
{
    public string Version { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
    public Version ParsedVersion { get; set; } = new(0, 0);
}
