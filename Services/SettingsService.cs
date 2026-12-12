using System.IO;
using System.Text.Json;
using KioskBrowser.Models;

namespace KioskBrowser.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public string SettingsPath { get; }

    public SettingsService()
    {
        // External administrator-managed configuration.
        // For production, consider moving this to ProgramData and applying ACLs.
        SettingsPath = Path.Combine(AppContext.BaseDirectory, "browser-settings.json");
    }

    public BrowserSettings Load()
    {
        if (!File.Exists(SettingsPath))
        {
            var defaults = new BrowserSettings();
            Save(defaults);
            return defaults;
        }

        try
        {
            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<BrowserSettings>(json, JsonOptions)
                           ?? new BrowserSettings();

            settings.BlockedDomains = NormalizeRules(settings.BlockedDomains);
            settings.BlockedTitleKeywords = NormalizeKeywords(settings.BlockedTitleKeywords);
            settings.Theme = ThemeService.Normalize(settings.Theme);
            settings.ExitAction = settings.ExitAction?.Trim() switch
            {
                var a when string.Equals(a, "Shutdown", StringComparison.OrdinalIgnoreCase) => "Shutdown",
                var a when string.Equals(a, "RestartBrowser", StringComparison.OrdinalIgnoreCase) => "RestartBrowser",
                _ => "None"
            };

            return settings;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"تعذر قراءة ملف الإعدادات: {SettingsPath}{Environment.NewLine}{ex.Message}", ex);
        }
    }

    public static List<string> NormalizeRules(IEnumerable<string>? rules) =>
        (rules ?? [])
            .Select(x => UrlPolicy.TryNormalizeRule(x, out var rule) ? rule : "")
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static List<string> NormalizeKeywords(IEnumerable<string>? words) =>
        (words ?? [])
            .Select(x => (x ?? "").Trim().ToLowerInvariant())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Writes the settings file (atomic replace). Throws if the folder is not writable.</summary>
    public void Save(BrowserSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
        Compat.MoveOverwrite(temp, SettingsPath);
    }

    public static BrowserSettings Clone(BrowserSettings settings) =>
        JsonSerializer.Deserialize<BrowserSettings>(JsonSerializer.Serialize(settings, JsonOptions), JsonOptions)!;
}
