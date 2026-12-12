using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace KioskBrowser.Services;

public sealed record ExtensionInfo(string Id, string Name, bool Enabled, object Handle)
{
    public string Display => $"{Name}   [{Id}]   {(Enabled ? "مفعّلة" : "معطّلة")}";
}

/// <summary>
/// WebView2 browser extensions (unpacked folders only). The WebView2 calls go through reflection so the project
/// still compiles, and reports a clear message, if the installed SDK/runtime does not have the extensions API.
/// </summary>
public static class ExtensionService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };
    private static readonly Regex IdRegex = new("[a-p]{32}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string ExtensionsRoot => Path.Combine(AppContext.BaseDirectory, "Extensions");

    public static bool ApiAvailable =>
        typeof(CoreWebView2EnvironmentOptions).GetProperty("AreBrowserExtensionsEnabled") != null &&
        typeof(CoreWebView2Profile).GetMethod("AddBrowserExtensionAsync") != null;

    /// <summary>Must be set before the WebView2 environment is created (needs a browser restart to change).</summary>
    public static void EnableInOptions(CoreWebView2EnvironmentOptions options)
    {
        var property = typeof(CoreWebView2EnvironmentOptions).GetProperty("AreBrowserExtensionsEnabled");
        property?.SetValue(options, true);
        EnabledAtStartup = property != null;
    }

    /// <summary>True when this run created the WebView2 environment with extensions switched on.</summary>
    public static bool EnabledAtStartup { get; private set; }

    /// <summary>WebView2 Runtime version (set after the environment is created); used in error messages.</summary>
    public static string RuntimeVersion { get; set; } = "?";

    private static async Task<object?> InvokeAsync(object target, string method, params object[] args)
    {
        var info = target.GetType().GetMethod(method)
                   ?? throw new NotSupportedException("إصدار WebView2 الحالي لا يدعم الإضافات.");
        object? result;
        try
        {
            result = info.Invoke(target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw ex.InnerException;
        }

        if (result is Task task)
        {
            await task;
            return task.GetType().GetProperty("Result")?.GetValue(task);
        }
        return result;
    }

    private static ExtensionInfo ToInfo(object handle)
    {
        var type = handle.GetType();
        return new ExtensionInfo(
            type.GetProperty("Id")?.GetValue(handle) as string ?? "",
            type.GetProperty("Name")?.GetValue(handle) as string ?? "(بدون اسم)",
            type.GetProperty("IsEnabled")?.GetValue(handle) as bool? ?? true,
            handle);
    }

    public static async Task<List<ExtensionInfo>> ListAsync(CoreWebView2Profile profile)
    {
        var list = new List<ExtensionInfo>();
        if (await InvokeAsync(profile, "GetBrowserExtensionsAsync") is IEnumerable items)
            foreach (var item in items)
                if (item != null) list.Add(ToInfo(item));
        return list;
    }

    public static async Task<ExtensionInfo> AddFromFolderAsync(CoreWebView2Profile profile, string folder)
    {
        if (!File.Exists(Path.Combine(folder, "manifest.json")))
            throw new FileNotFoundException("المجلد لا يحتوي manifest.json في أعلى مستوى.");
        if (!EnabledAtStartup)
            throw new InvalidOperationException("الإضافات غير مفعّلة في هذه الجلسة. فعّل ExtensionsEnabled في الإعدادات ثم أعد تشغيل المتصفح.");

        object? handle;
        try
        {
            handle = await InvokeAsync(profile, "AddBrowserExtensionAsync", folder);
        }
        catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == unchecked((int)0x80070032))
        {
            throw new InvalidOperationException(
                "رفض WebView2 الطلب (not supported). الأسباب المحتملة: " +
                $"إصدار WebView2 Runtime ({RuntimeVersion}) قديم - حدّثه من Microsoft؛ " +
                "أو الإضافة غير متوافقة (تحتاج manifest صالح من النوع V2/V3 بدون ميزات غير مدعومة)؛ " +
                "أو الأعلام الإضافية في AdditionalBrowserArguments تعارضت مع الإضافات.", ex);
        }

        if (handle == null)
            throw new InvalidOperationException("فشل تثبيت الإضافة.");
        var info = ToInfo(handle);
        RememberFolder(info.Id, folder);
        return info;
    }

    private static string MapPath => Path.Combine(ExtensionsRoot, "folders.json");

    private static Dictionary<string, string> LoadMap()
    {
        try
        {
            if (File.Exists(MapPath))
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(MapPath)) ?? new();
        }
        catch { }
        return new();
    }

    private static void RememberFolder(string id, string folder)
    {
        if (string.IsNullOrEmpty(id)) return;
        try
        {
            var map = LoadMap();
            map[id] = Path.GetFullPath(folder);
            Directory.CreateDirectory(ExtensionsRoot);
            File.WriteAllText(MapPath, System.Text.Json.JsonSerializer.Serialize(map));
        }
        catch { }
    }

    private static string? FindFolder(ExtensionInfo extension)
    {
        if (LoadMap().TryGetValue(extension.Id, out var mapped) && Directory.Exists(mapped)) return mapped;

        // Installed before the map existed: match by manifest name.
        try
        {
            foreach (var dir in Directory.GetDirectories(ExtensionsRoot))
            {
                var manifest = Path.Combine(dir, "manifest.json");
                if (!File.Exists(manifest)) continue;
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
                if (doc.RootElement.TryGetProperty("name", out var n) && n.GetString() == extension.Name) return dir;
            }
        }
        catch { }
        return null;
    }

    /// <summary>Address of the extension's popup (or options) page, or null if it has none.</summary>
    public static string? GetPopupUrl(ExtensionInfo extension)
    {
        if (string.IsNullOrEmpty(extension.Id)) return null;
        var folder = FindFolder(extension);
        if (folder == null) return null;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            var root = doc.RootElement;
            string? page = null;
            foreach (var key in new[] { "action", "browser_action", "page_action" })
                if (root.TryGetProperty(key, out var action) && action.ValueKind == System.Text.Json.JsonValueKind.Object &&
                    action.TryGetProperty("default_popup", out var popup) && popup.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    page = popup.GetString();
                    break;
                }

            if (page == null && root.TryGetProperty("options_ui", out var ui) && ui.TryGetProperty("page", out var optPage))
                page = optPage.GetString();
            if (page == null && root.TryGetProperty("options_page", out var opt))
                page = opt.GetString();

            return string.IsNullOrWhiteSpace(page) ? null : $"chrome-extension://{extension.Id}/{page.TrimStart('/')}";
        }
        catch
        {
            return null;
        }
    }

    public static Task RemoveAsync(ExtensionInfo extension) => InvokeAsync(extension.Handle, "RemoveAsync");

    public static Task SetEnabledAsync(ExtensionInfo extension, bool enabled) =>
        InvokeAsync(extension.Handle, "EnableAsync", enabled);

    /// <summary>
    /// Copies an unpacked extension into the app's Extensions folder (WebView2 keeps using the original path,
    /// and removes the extension if its files change) and installs it.
    /// </summary>
    public static async Task<ExtensionInfo> AddCopyOfFolderAsync(CoreWebView2Profile profile, string sourceFolder)
    {
        var name = new DirectoryInfo(sourceFolder).Name.TrimStart('_');
        if (name.Length == 0) name = "extension";
        var target = Path.Combine(ExtensionsRoot, name);
        if (Directory.Exists(target)) Directory.Delete(target, true);
        CopyDirectory(sourceFolder, target);
        return await AddFromFolderAsync(profile, target);
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    /// <summary>
    /// Downloads an extension from the Chrome Web Store or the Edge Add-ons store (a store link or the 32-letter ID),
    /// unpacks the CRX and installs it. Uses the stores' public CRX download addresses, which are unofficial.
    /// </summary>
    public static async Task<ExtensionInfo> InstallFromStoreAsync(CoreWebView2Profile profile, string linkOrId)
    {
        var matches = IdRegex.Matches(linkOrId ?? "");
        if (matches.Count == 0)
            throw new ArgumentException("لم أجد معرّف الإضافة (32 حرفاً من a إلى p) في النص.");
        var id = matches[^1].Value.ToLowerInvariant();

        var text = (linkOrId ?? "").ToLowerInvariant();
        var sources = new List<string>();
        var chrome = $"https://clients2.google.com/service/update2/crx?response=redirect&prodversion=131.0&acceptformat=crx2,crx3&x=id%3D{id}%26installsource%3Dondemand%26uc";
        var edge = $"https://edge.microsoft.com/extensionwebstorebase/v1/crx?response=redirect&x=id%3D{id}%26installsource%3Dondemand%26uc";
        if (text.Contains("microsoftedge.microsoft.com")) sources.Add(edge);
        else if (text.Contains("chrome")) sources.Add(chrome);
        else { sources.Add(chrome); sources.Add(edge); }

        byte[]? crx = null;
        foreach (var url in sources)
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync(url);
                if (bytes.Length > 16 && bytes[0] == 'C' && bytes[1] == 'r' && bytes[2] == '2' && bytes[3] == '4')
                {
                    crx = bytes;
                    break;
                }
            }
            catch (HttpRequestException) { }
        }

        if (crx == null)
            throw new InvalidOperationException("تعذر تنزيل الإضافة من المتجر (المعرّف غير صحيح أو الخدمة غير متاحة).");

        var target = Path.Combine(ExtensionsRoot, id);
        if (Directory.Exists(target)) Directory.Delete(target, true);
        Directory.CreateDirectory(target);
        Unpack(crx, target);
        return await AddFromFolderAsync(profile, target);
    }

    private static void Unpack(byte[] crx, string target)
    {
        var version = BitConverter.ToUInt32(crx, 4);
        int zipStart = version switch
        {
            3 => 12 + (int)BitConverter.ToUInt32(crx, 8),
            2 => 16 + (int)BitConverter.ToUInt32(crx, 8) + (int)BitConverter.ToUInt32(crx, 12),
            _ => throw new InvalidDataException("صيغة CRX غير معروفة.")
        };

        using var stream = new MemoryStream(crx, zipStart, crx.Length - zipStart);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;

        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.StartsWith("_metadata/", StringComparison.OrdinalIgnoreCase)) continue;

            var destination = Path.GetFullPath(Path.Combine(target, entry.FullName));
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("مسار غير آمن داخل ملف الإضافة.");

            if (entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, true);
        }
    }
}
