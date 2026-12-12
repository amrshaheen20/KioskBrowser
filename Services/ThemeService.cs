using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace KioskBrowser.Services;

/// <summary>Swaps the colour brushes the main window uses (DynamicResource) between light and dark.</summary>
public static class ThemeService
{
    private static readonly Dictionary<string, (string Light, string Dark)> Palette = new()
    {
        ["ChromeBg"] = ("#FFFFFF", "#202124"),
        ["ChromeText"] = ("#202124", "#E8EAED"),
        ["ChromeText2"] = ("#3C4043", "#BDC1C6"),
        ["ChromeMuted"] = ("#5F6368", "#9AA0A6"),
        ["ChromeBorder"] = ("#DADCE0", "#3C4043"),
        ["Accent"] = ("#1A73E8", "#8AB4F8"),
        ["FieldBg"] = ("#F1F3F4", "#35363A"),
        ["PanelBg"] = ("#F8F9FA", "#292A2D"),
        ["Hover"] = ("#E3E5E8", "#3C4043"),
        ["Pressed"] = ("#CDD0D5", "#4A4C50"),
        ["TabHover"] = ("#E9EBEE", "#3C4043"),
        ["TitleBarBg"] = ("#DEE1E6", "#35363A"),
        ["WinBorder"] = ("#9AA0A6", "#5F6368"),
        ["DangerText"] = ("#991B1B", "#F28B82")
    };

    /// <summary>"Light", "Dark" or "System" (follow Windows).</summary>
    public static string Normalize(string? theme) =>
        string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase) ? "Dark"
        : string.Equals(theme, "System", StringComparison.OrdinalIgnoreCase) ? "System"
        : "Light";

    public static bool IsDark(string? theme) => Normalize(theme) switch
    {
        "Dark" => true,
        "System" => SystemUsesDarkMode(),
        _ => false
    };

    public static void Apply(string? theme)
    {
        var dark = IsDark(theme);
        foreach (var (key, colors) in Palette)
        {
            var color = (Color)ColorConverter.ConvertFromString(dark ? colors.Dark : colors.Light);
            Application.Current.Resources[key] = new SolidColorBrush(color);
        }
    }

    private static bool SystemUsesDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch
        {
            return false;
        }
    }
}
