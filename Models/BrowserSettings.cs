using System.Text.Json.Serialization;

namespace KioskBrowser.Models;

public sealed class BrowserSettings
{
    public string StartPage { get; set; } = "https://www.google.com/";
    public bool Fullscreen { get; set; } = true;
    public bool ShowAddressBar { get; set; } = true;
    public bool AllowHttp { get; set; } = false;
    public bool ShowSystemTray { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = false;

    /// <summary>false: closing the browser needs no PIN; it runs the ExitAction at once (and the watchdog keeps running).</summary>
    public bool RequirePinToClose { get; set; } = true;
    public bool AllowDownloads { get; set; } = false;
    public bool AllowPopups { get; set; } = false;
    public bool AllowExternalProtocols { get; set; } = false;
    public bool AllowInsecureCertificates { get; set; } = false;

    // Hide Shorts UI on YouTube while keeping the rest of YouTube available.
    public bool HideYouTubeShorts { get; set; } = true;

    // YouTube home page shows only the logo and the search box (no feed, chips or sidebar).
    public bool YouTubeHomeSearchOnly { get; set; } = true;

    // Tabs / browsing features (new).
    public int MaxTabs { get; set; } = 20;
    public bool KeepHistory { get; set; } = true;
    public bool ShowBookmarksBar { get; set; } = true;

    // Keep users signed in between runs (keeps session cookies for 30 days and lets the browser offer to save passwords).
    public bool RememberLogins { get; set; } = true;

    // Built-in home page (https://amr.home/) with a file browser for this computer.
    // When false, the Home button / new tabs use StartPage instead.
    public bool UseCustomHomePage { get; set; } = true;

    // Let the home page list the files on this computer and open the allowed types.
    public bool ShowLocalFiles { get; set; } = true;

    // Let the home page browse a phone connected over USB (MTP). Needs ShowLocalFiles.
    public bool ShowMtpDevices { get; set; } = true;

    // Empty = the whole computer. Otherwise only these folders (and their sub-folders) are reachable.
    public List<string> LocalFileRoots { get; set; } = [];

    // File types that may be opened inside the browser (no scripts, no executables, no HTML).
    public List<string> FileExtensions { get; set; } =
    [
        "pdf", "png", "jpg", "jpeg", "gif", "webp", "bmp",
        "txt", "mp4", "webm", "mp3", "wav", "ogg", "m4a"
    ];

    // PBKDF2-SHA256 credentials used only for the protected browser-exit shortcut.
    public string ClosePasswordSalt { get; set; } = "";
    public string ClosePasswordHash { get; set; } = "";

    // Blocklist mode. Each entry is either a site ("facebook.com": the host and all its subdomains)
    // or a section of a site ("youtube.com/playables": only that path and everything under it).
    public List<string> BlockedDomains { get; set; } =
    [
        "facebook.com",
        "tiktok.com",
        "youtube.com/playables"
    ];

    // Pages whose title contains one of these words are blocked (games, proxies, VPNs...).
    // A word matches at the start of any word in the title: "play" matches "Play", "Player", "Playlist" but not "Display".
    public List<string> BlockedTitleKeywords { get; set; } =
    [
        "play", "game", "proxy", "vpn", "unblock", "بروكسي", "ألعاب", "العاب", "لعبة"
    ];

    // What happens after the administrator closes the browser with the PIN:
    // "None" (just close), "Shutdown" (shut the computer down) or "RestartBrowser" (close and start it again).
    public string ExitAction { get; set; } = "None";

    // Look of the browser window and of web pages that support it: "Light", "Dark" or "System".
    public string Theme { get; set; } = "Light";

    // Browser extensions (unpacked, managed by the administrator from the menu). Off by default;
    // changing it needs a browser restart because WebView2 reads it when it starts.
    public bool ExtensionsEnabled { get; set; } = false;

    // ── Remote sync (Google Apps Script web app, see GoogleAppsScript/Code.gs) ──
    // Empty SyncUrl = no sync at all. Rules (blocked sites / words) are downloaded in the background.
    public string SyncUrl { get; set; } = "";
    public string SyncApiKey { get; set; } = "";
    public int SyncIntervalSeconds { get; set; } = 120;

    // Uploading the browsing history is OFF until the administrator turns it on.
    public bool SyncUploadHistory { get; set; } = false;

    // Rules received from the server (kept in a cache file, never written to this JSON file).
    [JsonIgnore] public List<string> RemoteBlockedDomains { get; set; } = [];
    [JsonIgnore] public List<string> RemoteAllowedDomains { get; set; } = [];
    [JsonIgnore] public List<string> RemoteBlockedTitleKeywords { get; set; } = [];
    [JsonIgnore] public List<string> RemoteRemovedTitleKeywords { get; set; } = [];

    /// <summary>Copies every setting from another instance (keeps this object, which other services hold).</summary>
    public void CopyFrom(BrowserSettings other)
    {
        foreach (var property in typeof(BrowserSettings).GetProperties())
            if (property.CanWrite && !Attribute.IsDefined(property, typeof(JsonIgnoreAttribute)))
                property.SetValue(this, property.GetValue(other));
    }
}
