using System.Security.Cryptography;
using System.Text.RegularExpressions;
using KioskBrowser.Models;

namespace KioskBrowser.Services;

/// <summary>Admin PIN stored as PBKDF2-SHA256 (same format Set-AdminPassword.ps1 writes).</summary>
public static class AdminPinService
{
    public const int Iterations = 210_000;

    public static bool IsConfigured(BrowserSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.ClosePasswordSalt) &&
        !string.IsNullOrWhiteSpace(settings.ClosePasswordHash);

    public static bool IsValidFormat(string? pin) =>
        pin != null && Regex.IsMatch(pin, @"^\d{4,12}$");

    public static void SetPin(BrowserSettings settings, string pin)
    {
        var salt = Compat.RandomBytes(16);
        var hash = Compat.Pbkdf2(pin, salt, Iterations, 32);
        settings.ClosePasswordSalt = Convert.ToBase64String(salt);
        settings.ClosePasswordHash = Convert.ToBase64String(hash);
    }
}
