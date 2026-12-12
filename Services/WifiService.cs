using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace KioskBrowser.Services;

public sealed record WifiNetwork(string Ssid, int Signal, bool Saved)
{
    public string Display => $"{Ssid}    {Signal}%{(Saved ? "    ✓ محفوظة" : "")}";
}

public sealed record WifiStatus(bool HasAdapter, string? Ssid, int Signal);

/// <summary>
/// Wi-Fi through netsh. Only the keywords that are the same in every Windows language are parsed
/// (the SSID label, percentages and GUIDs), so it also works on Arabic Windows.
/// </summary>
public static class WifiService
{
    private static readonly Encoding OutputEncoding = CreateEncoding();

    private static Encoding CreateEncoding()
    {
        try
        {
#if !NETFRAMEWORK
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.UTF8;
        }
    }

    private static Task<(int Code, string Output)> NetshAsync(string arguments) => Task.Run(() =>
    {
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "netsh.exe"),
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = OutputEncoding
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(15000);
        return (process.HasExited ? process.ExitCode : -1, output);
    });

    private static readonly Regex SsidLine = new(@"^\s*SSID\s*:\s*(?<s>.+?)\s*$", RegexOptions.Multiline);
    private static readonly Regex NetworkHeader = new(@"^\s*SSID\s+\d+\s*:\s*(?<s>.*?)\s*$", RegexOptions.Multiline);
    private static readonly Regex Percent = new(@"(\d{1,3})\s*%");
    private static readonly Regex Guid = new(@"[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}");

    public static async Task<WifiStatus> GetStatusAsync()
    {
        try
        {
            var (_, output) = await NetshAsync("wlan show interfaces");
            if (!Guid.IsMatch(output)) return new WifiStatus(false, null, 0);

            var ssid = SsidLine.Match(output);
            if (!ssid.Success) return new WifiStatus(true, null, 0);

            var signal = Percent.Match(output);
            return new WifiStatus(true, ssid.Groups["s"].Value, signal.Success ? int.Parse(signal.Groups[1].Value) : 0);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new WifiStatus(false, null, 0);
        }
    }

    private static async Task<HashSet<string>> SavedProfilesAsync()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var (_, output) = await NetshAsync("wlan show profiles");
        foreach (Match m in Regex.Matches(output, @"^[^:\r\n]*:\s*(?<n>\S.*?)\s*$", RegexOptions.Multiline))
            names.Add(m.Groups["n"].Value);
        return names;
    }

    public static async Task<List<WifiNetwork>> ScanAsync()
    {
        var saved = await SavedProfilesAsync();
        var (_, output) = await NetshAsync("wlan show networks mode=bssid");

        var best = new Dictionary<string, int>(StringComparer.Ordinal);
        string? current = null;
        foreach (var line in output.Split('\n'))
        {
            var header = NetworkHeader.Match(line);
            if (header.Success)
            {
                current = header.Groups["s"].Value;
                if (current.Length > 0 && !best.ContainsKey(current)) best[current] = 0;
                continue;
            }

            if (current is { Length: > 0 } && !line.TrimStart().StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
            {
                var p = Percent.Match(line);
                if (p.Success) best[current] = Math.Max(best[current], int.Parse(p.Groups[1].Value));
            }
        }

        return best
            .Select(kv => new WifiNetwork(kv.Key, kv.Value, saved.Contains(kv.Key)))
            .OrderByDescending(n => n.Signal)
            .ToList();
    }

    public static bool IsSafeName(string ssid) => !string.IsNullOrWhiteSpace(ssid) && !ssid.Contains('"');

    public static async Task<bool> ConnectSavedAsync(string ssid)
    {
        if (!IsSafeName(ssid)) return false;
        var (code, _) = await NetshAsync($"wlan connect name=\"{ssid}\" ssid=\"{ssid}\"");
        return code == 0;
    }

    /// <summary>password == null means an open network.</summary>
    public static async Task<bool> ConnectNewAsync(string ssid, string? password)
    {
        if (!IsSafeName(ssid)) return false;

        var file = Path.Combine(Path.GetTempPath(), "amr-wifi-" + System.Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            File.WriteAllText(file, BuildProfile(ssid, password), new UTF8Encoding(false));
            var (code, _) = await NetshAsync($"wlan add profile filename=\"{file}\" user=current");
            if (code != 0) return false;
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }   // it contains the password
        }

        return await ConnectSavedAsync(ssid);
    }

    public static async Task DeleteProfileAsync(string ssid)
    {
        if (IsSafeName(ssid)) await NetshAsync($"wlan delete profile name=\"{ssid}\"");
    }

    public static Task DisconnectAsync() => NetshAsync("wlan disconnect");

    private static string BuildProfile(string ssid, string? password)
    {
        var name = SecurityElement.Escape(ssid);
        var security = password == null
            ? "<authEncryption><authentication>open</authentication><encryption>none</encryption><useOneX>false</useOneX></authEncryption>"
            : "<authEncryption><authentication>WPA2PSK</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption>" +
              "<sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>" +
              SecurityElement.Escape(password) + "</keyMaterial></sharedKey>";

        return "<?xml version=\"1.0\"?>" +
               "<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\">" +
               $"<name>{name}</name><SSIDConfig><SSID><name>{name}</name></SSID></SSIDConfig>" +
               "<connectionType>ESS</connectionType><connectionMode>auto</connectionMode>" +
               $"<MSM><security>{security}</security></MSM></WLANProfile>";
    }
}
