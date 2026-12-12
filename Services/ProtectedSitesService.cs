using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using KioskBrowser.Models;

namespace KioskBrowser.Services;

public sealed class ProtectedSitesService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KioskBrowser", "protected-sites.json");

    public List<ProtectedSite> Load()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        if (!File.Exists(FilePath)) return [];
        return JsonSerializer.Deserialize<List<ProtectedSite>>(File.ReadAllText(FilePath), Options) ?? [];
    }

    public void Save(List<ProtectedSite> sites)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(sites, Options));
        Compat.MoveOverwrite(temp, FilePath);
    }

    public static bool TryNormalizeDomain(string input, out string domain)
    {
        domain = "";
        input = (input ?? "").Trim();
        if (!input.Contains("://", StringComparison.Ordinal)) input = "https://" + input;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && uri.Scheme != "http") ||
            string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
            return false;
        domain = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        return domain.Length > 0 && !domain.Contains('/');
    }

    public static bool Matches(ProtectedSite site, Uri uri)
    {
        if (!site.Enabled || !TryNormalizeDomain(site.Domain, out var domain)) return false;
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        return host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
    }

    public static void SetPassword(ProtectedSite site, string password)
    {
        var salt = Compat.RandomBytes(16);
        var hash = Compat.Pbkdf2(password, salt, 210_000, 32);
        site.Salt = Convert.ToBase64String(salt);
        site.PasswordHash = Convert.ToBase64String(hash);
    }

    public static bool VerifyPassword(ProtectedSite site, string password)
    {
        try
        {
            var salt = Convert.FromBase64String(site.Salt);
            var expected = Convert.FromBase64String(site.PasswordHash);
            if (salt.Length != 16 || expected.Length != 32) return false;
            var actual = Compat.Pbkdf2(password, salt, 210_000, 32);
            return Compat.FixedTimeEquals(actual, expected);
        }
        catch { return false; }
    }
}
