using System.IO;
using System.Text.RegularExpressions;
using KioskBrowser.Models;

namespace KioskBrowser.Services;

public sealed class UrlPolicy
{
    private readonly BrowserSettings _settings;

    public UrlPolicy(BrowserSettings settings) => _settings = settings;

    /// <summary>Ids of the installed extensions; only their own chrome-extension:// pages may be opened.</summary>
    public static HashSet<string> ExtensionIds { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool TryNormalizeAddress(string input, out Uri? uri, out string error)
    {
        uri = null;
        error = "";

        var value = (input ?? "").Trim();
        if (value.Length == 0)
        {
            error = "اكتب عنوان موقع أولاً.";
            return false;
        }

        // A Windows path typed in the address bar: folders open in the home page's file browser,
        // files go through the normal file policy below.
        if (Regex.IsMatch(value, @"^[A-Za-z]:[\\/]"))
        {
            try
            {
                value = Directory.Exists(value)
                    ? HomePageService.FolderUrl(Path.GetFullPath(value))
                    : new Uri(value).AbsoluteUri;
            }
            catch
            {
                error = "مسار الملف غير صالح.";
                return false;
            }
        }
        else if (!value.Contains("://", StringComparison.Ordinal))
        {
            if (value.Contains(' ') || (!value.Contains('.') && value != "localhost"))
                value = "https://www.google.com/search?q=" + Uri.EscapeDataString(value);
            else
            {
                // Typed without a scheme: devices on the local network (192.168.x.x, printers,
                // routers, *.local) are almost always http-only, so use http for them when allowed.
                var hostPart = value.Split('/', '?', '#')[0];
                var hostOnly = hostPart.Contains(':') && !hostPart.StartsWith('[')
                    ? hostPart[..hostPart.LastIndexOf(':')]
                    : hostPart;
                var localTarget = System.Net.IPAddress.TryParse(hostOnly, out _) ||
                                  hostOnly.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                                  hostOnly.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                                  hostOnly.EndsWith(".lan", StringComparison.OrdinalIgnoreCase);
                value = (_settings.AllowHttp && localTarget ? "http://" : "https://") + value;
            }
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed))
        {
            error = "عنوان الموقع غير صالح.";
            return false;
        }

        if (parsed.Scheme == Uri.UriSchemeFile || parsed.Scheme == "chrome-extension")
        {
            uri = parsed;
            return IsAllowed(parsed, out error);
        }

        if (parsed.Scheme != Uri.UriSchemeHttps &&
            !(parsed.Scheme == Uri.UriSchemeHttp && _settings.AllowHttp))
        {
            error = "المسموح به هو HTTPS فقط. يمكن للمسؤول تفعيل HTTP من ملف الإعدادات.";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            error = "العناوين التي تحتوي على بيانات تسجيل دخول غير مسموحة.";
            return false;
        }

        uri = parsed;
        return IsAllowed(parsed, out error);
    }

    public bool IsAllowed(Uri uri, out string reason)
    {
        reason = "";

        // The built-in home page and allowed local files.
        if (HomePageService.IsHomeUri(uri))
            return true;

        if (uri.Scheme == "chrome-extension")
        {
            if (ExtensionIds.Contains(uri.Host)) return true;
            reason = "صفحة إضافة غير مثبتة.";
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeFile)
            return HomePageService.IsAllowedFile(_settings, uri, out reason);

        if (uri.Scheme != Uri.UriSchemeHttps &&
            !(uri.Scheme == Uri.UriSchemeHttp && _settings.AllowHttp))
        {
            reason = "تم منع بروتوكول الاتصال.";
            return false;
        }

        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0)
        {
            reason = "اسم المضيف غير صالح.";
            return false;
        }

        var path = uri.AbsolutePath;

        foreach (var entry in EffectiveBlockedRules())
        {
            if (!TryParseRule(entry, out var domain, out var rulePath)) continue;

            if (host != domain && !host.EndsWith("." + domain, StringComparison.Ordinal))
                continue;

            if (rulePath.Length == 0)
            {
                reason = $"هذا الموقع محظور: {domain}";
                return false;
            }

            if (path.Equals(rulePath, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(rulePath + "/", StringComparison.OrdinalIgnoreCase))
            {
                reason = $"هذا القسم محظور: {domain}{rulePath}";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Blocklist entry formats: "facebook.com" (whole site + subdomains) or
    /// "youtube.com/playables" (only that section and everything under it).
    /// A leading "www." is ignored so the rule also covers m.youtube.com etc.
    /// </summary>
    public static bool TryParseRule(string? entry, out string domain, out string path)
    {
        domain = "";
        path = "";

        var value = (entry ?? "").Trim();
        if (value.Length == 0) return false;

        if (!value.Contains("://", StringComparison.Ordinal))
            value = "https://" + value.TrimStart('.');

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        if (host.Length == 0 || (!host.Contains('.') && host != "localhost")) return false;

        var p = uri.AbsolutePath.TrimEnd('/');
        domain = host;
        path = p == "/" ? "" : p;
        return true;
    }

    /// <summary>Normalized text stored in the JSON file, or false when the input is not a valid rule.</summary>
    public static bool TryNormalizeRule(string? input, out string rule)
    {
        rule = "";
        if (!TryParseRule(input, out var domain, out var path)) return false;
        rule = (domain + path).ToLowerInvariant();
        return true;
    }

    /// <summary>Local rules plus server rules, minus whatever the server explicitly un-blocked.</summary>
    private IEnumerable<string> EffectiveBlockedRules()
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in _settings.RemoteAllowedDomains)
            if (TryNormalizeRule(a, out var rule)) allowed.Add(rule);

        foreach (var entry in _settings.BlockedDomains.Concat(_settings.RemoteBlockedDomains))
            if (TryNormalizeRule(entry, out var rule) && !allowed.Contains(rule))
                yield return rule;
    }

    private IEnumerable<string> EffectiveKeywords()
    {
        var removed = new HashSet<string>(
            _settings.RemoteRemovedTitleKeywords.Select(x => (x ?? "").Trim()),
            StringComparer.OrdinalIgnoreCase);

        return (_settings.BlockedTitleKeywords ?? []).Concat(_settings.RemoteBlockedTitleKeywords)
            .Where(x => !string.IsNullOrWhiteSpace(x) && !removed.Contains(x.Trim()));
    }

    /// <summary>True when the page title contains a blocked keyword (at the start of a word, case-insensitive).</summary>
    public bool IsTitleBlocked(string? title, out string keyword)
    {
        keyword = "";
        if (string.IsNullOrWhiteSpace(title)) return false;

        foreach (var entry in EffectiveKeywords())
        {
            var word = (entry ?? "").Trim();
            if (word.Length == 0) continue;

            if (Regex.IsMatch(title, @"(?<![\p{L}\p{N}])" + Regex.Escape(word), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                keyword = word;
                return true;
            }
        }

        return false;
    }

    /// <summary>Rules that target a section of a site (used to hide links inside pages).</summary>
    public IEnumerable<(string Domain, string Path)> PathRules()
    {
        foreach (var entry in EffectiveBlockedRules())
            if (TryParseRule(entry, out var domain, out var path) && path.Length > 0)
                yield return (domain, path);
    }
}
