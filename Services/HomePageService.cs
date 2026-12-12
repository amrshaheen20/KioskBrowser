using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Web;
using KioskBrowser.Models;

namespace KioskBrowser.Services;

/// <summary>
/// Builds the browser's built-in home page (https://amr.home/): search box, shortcuts
/// and a file browser for the files on this computer. Everything is generated locally;
/// nothing goes to the network.
/// </summary>
public static class HomePageService
{
    public const string Host = "amr.home";
    public const string HomeUrl = "https://amr.home/";
    private const int MaxEntries = 1500;

    public static bool IsHomeUri(Uri uri) =>
        (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) &&
        uri.IdnHost.Equals(Host, StringComparison.OrdinalIgnoreCase);

    public static bool IsHomeUrl(string? url) =>
        !string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsHomeUri(uri);

    public static string FolderUrl(string path) => HomeUrl + "?p=" + Uri.EscapeDataString(path);

    public static string OpenUrl(string path) => HomeUrl + "open?f=" + Uri.EscapeDataString(path);

    public static string MtpUrl(string deviceId = "", string path = "") =>
        HomeUrl + "?mtp=" + Uri.EscapeDataString(deviceId) + (path.Length > 0 ? "&mp=" + Uri.EscapeDataString(path) : "");

    public static string MtpOpenUrl(string deviceId, string path) =>
        HomeUrl + "mtpopen?m=" + Uri.EscapeDataString(deviceId) + "&f=" + Uri.EscapeDataString(path);

    public static bool IsMtpRequest(Uri uri) => HttpUtility.ParseQueryString(uri.Query)["mtp"] != null;

    public static bool TryGetMtpOpen(Uri uri, out string deviceId, out string path)
    {
        deviceId = path = "";
        if (!IsHomeUri(uri) || !uri.AbsolutePath.Equals("/mtpopen", StringComparison.OrdinalIgnoreCase))
            return false;
        var q = HttpUtility.ParseQueryString(uri.Query);
        deviceId = q["m"] ?? "";
        path = q["f"] ?? "";
        return deviceId.Length > 0 && path.Length > 0;
    }

    public static bool IsExtensionAllowed(BrowserSettings s, string fileName) =>
        IsSupportedExtension(s, Path.GetExtension(fileName).TrimStart('.'));

    /// <summary>True for https://amr.home/open?f=PATH (a click on a file in the home page).</summary>
    public static bool TryGetOpenPath(Uri uri, out string path)
    {
        path = "";
        if (!IsHomeUri(uri) || !uri.AbsolutePath.Equals("/open", StringComparison.OrdinalIgnoreCase))
            return false;

        var value = HttpUtility.ParseQueryString(uri.Query)["f"];
        if (string.IsNullOrWhiteSpace(value)) return false;

        path = value;
        return true;
    }

    public static bool IsAllowedFile(BrowserSettings s, Uri uri, out string reason)
    {
        reason = "";

        if (!s.ShowLocalFiles)
        {
            reason = "عرض ملفات الجهاز معطل بواسطة المسؤول.";
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeFile || uri.IsUnc)
        {
            reason = "مسار الملف غير مسموح.";
            return false;
        }

        string path;
        try { path = Path.GetFullPath(uri.LocalPath); }
        catch
        {
            reason = "مسار الملف غير صالح.";
            return false;
        }

        var ext = Path.GetExtension(path).TrimStart('.');
        if (!IsSupportedExtension(s, ext))
        {
            reason = $"هذا النوع من الملفات (.{ext}) لا يمكن فتحه داخل المتصفح.";
            return false;
        }

        if (!IsInsideRoots(s, path) && !(s.ShowMtpDevices && MtpService.IsInCache(path)))
        {
            reason = "هذا الملف خارج المجلدات المسموح بها.";
            return false;
        }

        if (!File.Exists(path))
        {
            reason = "الملف غير موجود.";
            return false;
        }

        return true;
    }

    private static bool IsSupportedExtension(BrowserSettings s, string ext) =>
        ext.Length > 0 &&
        (s.FileExtensions ?? new List<string>())
            .Any(x => string.Equals(x.Trim().TrimStart('.'), ext, StringComparison.OrdinalIgnoreCase));

    private static string NormalizeDir(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static bool IsInsideRoots(BrowserSettings s, string path)
    {
        var roots = (s.LocalFileRoots ?? new List<string>()).Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
        if (roots.Count == 0) return true;

        string full;
        try { full = NormalizeDir(path); }
        catch { return false; }

        foreach (var root in roots)
        {
            try
            {
                var normalizedRoot = NormalizeDir(root);
                if (full.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch
            {
                // Ignore a malformed root entry.
            }
        }

        return false;
    }

    public static string Render(BrowserSettings s, Uri request, IReadOnlyList<Bookmark> bookmarks)
    {
        var folder = HttpUtility.ParseQueryString(request.Query)["p"];
        var sb = new StringBuilder(20 * 1024);

        sb.Append("<!DOCTYPE html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\">")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
          .Append("<title>الصفحة الرئيسية</title>")
          .Append("<link rel=\"icon\" href=\"data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 32 32'%3E%3Crect width='32' height='32' rx='8' fill='%234f46e5'/%3E%3Ctext x='16' y='23' font-size='20' text-anchor='middle' fill='white' font-family='Segoe UI' font-weight='700'%3EA%3C/text%3E%3C/svg%3E\">")
          .Append("<style>").Append(PageCss).Append("</style></head><body>");

        AppendHero(sb, bookmarks);

        sb.Append("<main>");
        if (!s.ShowLocalFiles)
            AppendNotice(sb, "folder", "عرض ملفات الجهاز معطل بواسطة المسؤول.");
        else if (HttpUtility.ParseQueryString(request.Query)["mtp"] != null)
            AppendMtp(sb, s, request);
        else if (string.IsNullOrWhiteSpace(folder))
            AppendPlaces(sb, s);
        else
            AppendFolder(sb, s, folder);
        sb.Append("</main>");

        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        sb
            .Append("<footer>")
          .Append("<div class=\"ver\">Kiosk Browser · الإصدار ").Append(E(version)).Append("</div></footer>");

        sb.Append("<script>").Append(PageScript).Append("</script></body></html>");
        return sb.ToString();
    }

    private static void AppendHero(StringBuilder sb, IReadOnlyList<Bookmark> bookmarks)
    {
        sb.Append("<header class=\"hero\">")
          .Append("<div class=\"hero-in\">")
          .Append("<div class=\"brand\">Kiosk Browser</div>")
          .Append("<div class=\"clock\" id=\"clock\"></div>")
          .Append("<h1 id=\"greet\"></h1><div class=\"date\" id=\"date\"></div>")
          .Append("<form class=\"search\" id=\"sform\" action=\"https://www.google.com/search\" method=\"get\">")
          .Append("<span class=\"si\">").Append(Svg("search", 18)).Append("</span>")
          .Append("<input name=\"q\" autocomplete=\"off\" placeholder=\"ابحث أو اكتب عنواناً\" autofocus>")
          .Append("<button type=\"submit\">بحث</button></form>")
          .Append("<nav class=\"shortcuts\">");

        AppendShortcut(sb, "Google", "https://www.google.com/", "#4285F4");
        AppendShortcut(sb, "YouTube", "https://www.youtube.com/", "#EF4444");
        AppendShortcut(sb, "Wikipedia", "https://ar.wikipedia.org/", "#6B7280");

        var colors = new[] { "#10B981", "#F59E0B", "#8B5CF6", "#EC4899", "#06B6D4", "#84CC16" };
        var index = 0;
        foreach (var b in bookmarks.Take(10))
        {
            if (!Uri.TryCreate(b.Url, UriKind.Absolute, out _)) continue;
            AppendShortcut(sb, string.IsNullOrWhiteSpace(b.Title) ? b.Url : b.Title, b.Url, colors[index++ % colors.Length]);
        }

        sb.Append("</nav></div></header>");
    }

    // The site's own icon (https://host/favicon.ico); if it is missing, Google's icon service; if that fails too,
    // the coloured letter underneath stays visible.
    private static string FaviconImg(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
            return "";

        var own = u.GetLeftPart(UriPartial.Authority) + "/favicon.ico";
        var service = "https://www.google.com/s2/favicons?sz=64&domain=" + Uri.EscapeDataString(u.Host);
        return "<img alt=\"\" src=\"" + E(own) + "\" data-alt=\"" + E(service) + "\"" +
               " onload=\"if(this.naturalWidth<2){this.onerror()}else{this.parentNode.className='sc-i has-icon'}\"" +
               " onerror=\"var a=this.getAttribute('data-alt');if(a){this.removeAttribute('data-alt');this.src=a}else{this.remove()}\">";
    }

    private static void AppendShortcut(StringBuilder sb, string title, string url, string color)
    {
        var shortTitle = title.Length > 18 ? title.Substring(0, 17) + "…" : title;
        var letter = shortTitle.Trim().Length > 0 ? shortTitle.Trim().Substring(0, 1).ToUpperInvariant() : "•";

        sb.Append("<a class=\"sc\" href=\"").Append(E(url)).Append("\" title=\"").Append(E(title)).Append("\">")
          .Append("<span class=\"sc-i\" style=\"background:").Append(color).Append("\"><b>").Append(E(letter)).Append("</b>")
          .Append(FaviconImg(url)).Append("</span>")
          .Append("<span class=\"sc-t\">").Append(E(shortTitle)).Append("</span></a>");
    }

    private static void AppendNotice(StringBuilder sb, string icon, string message)
    {
        sb.Append("<section class=\"card notice\"><div class=\"big\">").Append(Svg(icon, 40)).Append("</div><p>")
          .Append(E(message)).Append("</p><a class=\"btn\" href=\"").Append(HomeUrl).Append("\">العودة إلى الرئيسية</a></section>");
    }

    private static void AppendPlaces(StringBuilder sb, BrowserSettings s)
    {
        var places = new List<(string Icon, string Name, string Path, string Color)>();

        void Add(string icon, string name, string? path, string color)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path) && IsInsideRoots(s, path))
                    places.Add((icon, name, path, color));
            }
            catch
            {
                // Skip unreadable places.
            }
        }

        var roots = (s.LocalFileRoots ?? new List<string>()).Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
        if (roots.Count > 0)
        {
            foreach (var root in roots)
            {
                string name;
                try { name = new DirectoryInfo(NormalizeDir(root)).Name; }
                catch { continue; }
                Add("folder", name, root, "");
            }
        }
        else
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Add("docs", "المستندات", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "");
            Add("desktop", "سطح المكتب", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "");
            Add("download", "التنزيلات", string.IsNullOrEmpty(profile) ? null : Path.Combine(profile, "Downloads"), "");
            Add("pictures", "الصور", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "");
            Add("video", "الفيديو", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "");
            Add("music", "الموسيقى", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "");
        }

        sb.Append("<section class=\"card\"><h2>ملفاتي</h2>")
          .Append("<div class=\"grid\">");

        foreach (var place in places)
        {
            sb.Append("<a class=\"tile\" href=\"").Append(E(FolderUrl(place.Path))).Append("\">")
              .Append("<span class=\"ti\">").Append(Svg(place.Icon, 28)).Append("</span><span class=\"tn\">").Append(E(place.Name)).Append("</span></a>");
        }

        if (s.ShowMtpDevices)
            sb.Append("<a class=\"tile\" href=\"").Append(E(MtpUrl())).Append("\">")
              .Append("<span class=\"ti\">").Append(Svg("phone", 28)).Append("</span><span class=\"tn\">الهاتف (MTP)</span></a>");

        sb.Append("</div></section>");

        if (roots.Count > 0) return;

        var drives = new List<DriveInfo>();
        try
        {
            drives = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable)
                .ToList();
        }
        catch
        {
            // Drive enumeration can fail on locked-down machines.
        }

        if (drives.Count == 0) return;

        sb.Append("<section class=\"card\"><h2>الأقراص</h2><div class=\"grid drives\">");
        foreach (var drive in drives)
        {
            try
            {
                if (!drive.IsReady) continue;

                var total = drive.TotalSize;
                var free = drive.AvailableFreeSpace;
                var usedPercent = total > 0 ? (int)Math.Round((total - free) * 100.0 / total) : 0;

                string label;
                try { label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "القرص المحلي" : drive.VolumeLabel; }
                catch { label = "القرص"; }

                var letter = drive.Name.TrimEnd('\\', '/');
                var removable = drive.DriveType == DriveType.Removable;

                sb.Append("<a class=\"drive\" href=\"").Append(E(FolderUrl(drive.Name))).Append("\">")
                  .Append("<span class=\"ti\">").Append(Svg(removable ? "usb" : "drive", 26)).Append("</span>")
                  .Append("<div class=\"di\"><div class=\"tn\">").Append(E(label)).Append(" (").Append(E(letter)).Append(")</div>")
                  .Append("<div class=\"bar\"><i style=\"width:").Append(usedPercent).Append("%\"></i></div>")
                  .Append("<div class=\"sub\">").Append(E(FormatSize(free))).Append(" متاحة من ").Append(E(FormatSize(total))).Append("</div></div></a>");
            }
            catch
            {
                // Skip a drive that fails to answer.
            }
        }
        sb.Append("</div></section>");
    }

    private static void AppendFolder(StringBuilder sb, BrowserSettings s, string folder)
    {
        string full;
        try { full = Path.GetFullPath(folder); }
        catch
        {
            AppendNotice(sb, "alert", "المسار غير صالح.");
            return;
        }

        if (!IsInsideRoots(s, full))
        {
            AppendNotice(sb, "lock", "هذا المكان غير مسموح بالوصول إليه.");
            return;
        }

        if (!Directory.Exists(full))
        {
            AppendNotice(sb, "search", "المجلد غير موجود.");
            return;
        }

        var dirs = new List<DirectoryInfo>();
        var files = new List<FileInfo>();
        var truncated = false;
        string? error = null;

        try
        {
            var info = new DirectoryInfo(full);
            foreach (var d in info.EnumerateDirectories())
            {
                if ((d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (dirs.Count >= MaxEntries) { truncated = true; break; }
                dirs.Add(d);
            }

            foreach (var f in info.EnumerateFiles())
            {
                if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (files.Count >= MaxEntries) { truncated = true; break; }
                files.Add(f);
            }
        }
        catch (UnauthorizedAccessException)
        {
            error = "لا توجد صلاحية لقراءة هذا المجلد.";
        }
        catch (IOException ex)
        {
            error = "تعذر قراءة المجلد: " + ex.Message;
        }

        // Breadcrumbs + up button
        var crumbs = new List<DirectoryInfo>();
        for (var d = new DirectoryInfo(full); d != null; d = d.Parent) crumbs.Add(d);
        crumbs.Reverse();

        var parent = Directory.GetParent(full);
        var upUrl = parent != null && IsInsideRoots(s, parent.FullName) ? FolderUrl(parent.FullName) : HomeUrl;

        sb.Append("<section class=\"card\"><div class=\"toolbar\">")
          .Append("<a class=\"btn ghost\" href=\"").Append(E(upUrl)).Append("\">للأعلى</a>")
          .Append("<nav class=\"crumbs\"><a href=\"").Append(HomeUrl).Append("\">الرئيسية</a>");

        foreach (var crumb in crumbs)
        {
            var name = string.IsNullOrEmpty(crumb.Name) ? crumb.FullName : crumb.Name;
            sb.Append("<span class=\"sep\">‹</span>");
            if (IsInsideRoots(s, crumb.FullName))
                sb.Append("<a href=\"").Append(E(FolderUrl(crumb.FullName))).Append("\">").Append(E(name)).Append("</a>");
            else
                sb.Append("<span class=\"dim\">").Append(E(name)).Append("</span>");
        }

        sb.Append("</nav><input id=\"filter\" class=\"filter\" placeholder=\"تصفية الأسماء...\" autocomplete=\"off\"></div>");

        if (error != null)
        {
            sb.Append("<p class=\"err\">").Append(E(error)).Append("</p></section>");
            return;
        }

        sb.Append("<div class=\"count\">")
          .Append(dirs.Count).Append(" مجلد · ").Append(files.Count).Append(" ملف")
          .Append(truncated ? " (تم عرض أول " + MaxEntries + " عنصر فقط)" : "")
          .Append("</div><div class=\"list\">");

        foreach (var d in dirs.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            sb.Append("<a class=\"row\" data-name=\"").Append(E(d.Name.ToLowerInvariant())).Append("\" href=\"").Append(E(FolderUrl(d.FullName))).Append("\">")
              .Append("<span class=\"ri\">").Append(Svg("folder", 20)).Append("</span><span class=\"rn\">").Append(E(d.Name)).Append("</span>")
              .Append("<span class=\"rs\">مجلد</span><span class=\"rd\">").Append(Date(d.LastWriteTime)).Append("</span></a>");
        }

        foreach (var f in files.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var ext = f.Extension.TrimStart('.').ToLowerInvariant();
            var supported = IsSupportedExtension(s, ext);
            var nameKey = E(f.Name.ToLowerInvariant());

            if (supported)
            {
                sb.Append("<a class=\"row\" data-name=\"").Append(nameKey).Append("\" href=\"").Append(E(OpenUrl(f.FullName))).Append("\">");
            }
            else
            {
                sb.Append("<div class=\"row off\" data-name=\"").Append(nameKey).Append("\" title=\"هذا النوع لا يُفتح داخل المتصفح\">");
            }

            sb.Append("<span class=\"ri\">").Append(IconFor(ext)).Append("</span><span class=\"rn\">").Append(E(f.Name)).Append("</span>")
              .Append("<span class=\"rs\">").Append(E(SafeSize(f))).Append("</span><span class=\"rd\">").Append(Date(f.LastWriteTime)).Append("</span>")
              .Append(supported ? "</a>" : "</div>");
        }

        sb.Append("</div>");
        if (dirs.Count == 0 && files.Count == 0)
            sb.Append("<p class=\"empty\" style=\"display:block\">هذا المجلد فارغ.</p>");
        else
            sb.Append("<p class=\"empty\" id=\"empty\">لا توجد نتائج مطابقة.</p>");
        sb.Append("</section>");
    }

    private static void AppendMtp(StringBuilder sb, BrowserSettings s, Uri request)
    {
        if (!s.ShowMtpDevices)
        {
            AppendNotice(sb, "phone", "عرض الهاتف (MTP) معطل بواسطة المسؤول.");
            return;
        }

        var q = HttpUtility.ParseQueryString(request.Query);
        var deviceId = q["mtp"] ?? "";
        var path = q["mp"] ?? "";

        sb.Append("<section class=\"card\"><div class=\"toolbar\">");
        string upUrl;
        if (deviceId.Length == 0) upUrl = HomeUrl;
        else if (path.Length == 0) upUrl = MtpUrl();
        else
        {
            var i = path.LastIndexOf('\\');
            upUrl = i > 0 ? MtpUrl(deviceId, path[..i]) : MtpUrl(deviceId);
        }
        sb.Append("<a class=\"btn ghost\" href=\"").Append(E(upUrl)).Append("\">للأعلى</a>")
          .Append("<nav class=\"crumbs\"><a href=\"").Append(HomeUrl).Append("\">الرئيسية</a><span class=\"sep\">‹</span>")
          .Append("<a href=\"").Append(E(MtpUrl())).Append("\">الهاتف</a>");
        if (path.Length > 0)
            sb.Append("<span class=\"sep\">‹</span><span class=\"dim\">").Append(E(path.Replace('\\', '/'))).Append("</span>");
        sb.Append("</nav><input id=\"filter\" class=\"filter\" placeholder=\"تصفية الأسماء...\" autocomplete=\"off\"></div>");

        try
        {
            if (deviceId.Length == 0)
            {
                var devices = MtpService.ListDevices();
                if (devices.Count == 0)
                {
                    sb.Append("<p class=\"empty\" style=\"display:block\">لا يوجد هاتف متصل. وصّل الهاتف بكابل USB، افتح قفل الشاشة، واختر وضع «نقل الملفات (File transfer)» من إشعار USB.</p></section>");
                    return;
                }
                sb.Append("<div class=\"list\">");
                foreach (var d in devices)
                    sb.Append("<a class=\"row\" data-name=\"").Append(E(d.Name.ToLowerInvariant())).Append("\" href=\"").Append(E(MtpUrl(d.Id))).Append("\">")
                      .Append("<span class=\"ri\">").Append(Svg("phone", 20)).Append("</span><span class=\"rn\">").Append(E(d.Name)).Append("</span><span class=\"rs\">جهاز</span><span class=\"rd\"></span></a>");
                sb.Append("</div></section>");
                return;
            }

            var entries = MtpService.List(deviceId, path, out var truncated);
            sb.Append("<div class=\"count\">")
              .Append(entries.Count(e => e.IsDirectory)).Append(" مجلد · ").Append(entries.Count(e => !e.IsDirectory)).Append(" ملف")
              .Append(truncated ? " (تم عرض أول " + MaxEntries + " عنصر فقط)" : "").Append("</div><div class=\"list\">");

            foreach (var e in entries.Where(e => e.IsDirectory).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
                sb.Append("<a class=\"row\" data-name=\"").Append(E(e.Name.ToLowerInvariant())).Append("\" href=\"").Append(E(MtpUrl(deviceId, e.FullPath))).Append("\">")
                  .Append("<span class=\"ri\">").Append(Svg(path.Length == 0 ? "drive" : "folder", 20)).Append("</span><span class=\"rn\">").Append(E(e.Name)).Append("</span>")
                  .Append("<span class=\"rs\">").Append(path.Length == 0 ? "تخزين" : "مجلد").Append("</span><span class=\"rd\">")
                  .Append(e.Date.HasValue ? Date(e.Date.Value) : "").Append("</span></a>");

            foreach (var e in entries.Where(e => !e.IsDirectory).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var ext = Path.GetExtension(e.Name).TrimStart('.').ToLowerInvariant();
                var supported = IsSupportedExtension(s, ext);
                var key = E(e.Name.ToLowerInvariant());
                if (supported)
                    sb.Append("<a class=\"row\" data-name=\"").Append(key).Append("\" href=\"").Append(E(MtpOpenUrl(deviceId, e.FullPath))).Append("\">");
                else
                    sb.Append("<div class=\"row off\" data-name=\"").Append(key).Append("\" title=\"هذا النوع لا يُفتح داخل المتصفح\">");
                sb.Append("<span class=\"ri\">").Append(IconFor(ext)).Append("</span><span class=\"rn\">").Append(E(e.Name)).Append("</span>")
                  .Append("<span class=\"rs\">").Append(E(FormatSize(e.Size))).Append("</span><span class=\"rd\">")
                  .Append(e.Date.HasValue ? Date(e.Date.Value) : "").Append("</span>").Append(supported ? "</a>" : "</div>");
            }

            sb.Append("</div>");
            if (entries.Count == 0)
                sb.Append("<p class=\"empty\" style=\"display:block\">هذا المجلد فارغ.</p>");
            else
                sb.Append("<p class=\"empty\" id=\"empty\">لا توجد نتائج مطابقة.</p>");
        }
        catch (Exception ex)
        {
            sb.Append("<p class=\"err\">تعذر القراءة من الهاتف: ").Append(E(ex.Message))
              .Append("<br>تأكد أن الهاتف مفتوح القفل وفي وضع نقل الملفات، وأن تطبيقات أخرى (مثل مستكشف الملفات) لا تستخدمه.</p>");
        }
        sb.Append("</section>");
    }

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? "");

    private static string Date(DateTime value) => value.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);

    private static string SafeSize(FileInfo f)
    {
        try { return FormatSize(f.Length); }
        catch { return ""; }
    }

    private static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var i = 0;
        while (value >= 1024 && i < units.Length - 1)
        {
            value /= 1024;
            i++;
        }

        return i == 0
            ? bytes.ToString(CultureInfo.InvariantCulture) + " B"
            : value.ToString("0.#", CultureInfo.InvariantCulture) + " " + units[i];
    }

    private static readonly Dictionary<string, string> IconPaths = new()
    {
        ["folder"] = "<path d='M3 6.5A1.5 1.5 0 0 1 4.5 5h4l2 2.5h9A1.5 1.5 0 0 1 21 9v8.5a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z'/>",
        ["file"] = "<path d='M6 3h8l4 4v14H6z'/><path d='M14 3v4h4'/>",
        ["text"] = "<path d='M6 3h8l4 4v14H6z'/><path d='M14 3v4h4M9 12h6M9 16h6'/>",
        ["image"] = "<rect x='3.5' y='5' width='17' height='14' rx='1.5'/><circle cx='9' cy='10' r='1.5'/><path d='m4 18 5-5 3 3 3-3 5 5'/>",
        ["video"] = "<rect x='3' y='6' width='13' height='12' rx='1.5'/><path d='m16 10.5 5-3v9l-5-3z'/>",
        ["music"] = "<path d='M9 18V6l10-2v12'/><circle cx='6.5' cy='18' r='2.5'/><circle cx='16.5' cy='16' r='2.5'/>",
        ["archive"] = "<path d='M4 7h16v13H4zM3 4h18v3H3z'/><path d='M10 12h4'/>",
        ["code"] = "<path d='m9 8-4 4 4 4M15 8l4 4-4 4'/>",
        ["drive"] = "<rect x='3' y='13' width='18' height='7' rx='1.5'/><path d='M3 13l2.5-7h13L21 13M7 16.5h.01'/>",
        ["usb"] = "<path d='M12 3v14M12 17a2 2 0 1 0 0 4 2 2 0 0 0 0-4zM12 9l4-2v3M12 12l-4-2V8'/>",
        ["phone"] = "<rect x='7' y='3' width='10' height='18' rx='2'/><path d='M11 18h2'/>",
        ["home"] = "<path d='m4 11 8-7 8 7M6 10v10h12V10'/>",
        ["search"] = "<circle cx='11' cy='11' r='6'/><path d='m20 20-4.5-4.5'/>",
        ["lock"] = "<rect x='5' y='11' width='14' height='9' rx='1.5'/><path d='M8 11V8a4 4 0 0 1 8 0v3'/>",
        ["alert"] = "<path d='M12 4 3 19h18z'/><path d='M12 10v4M12 17h.01'/>",
        ["docs"] = "<path d='M6 3h8l4 4v14H6z'/><path d='M14 3v4h4M9 13h6M9 17h4'/>",
        ["desktop"] = "<rect x='3' y='4' width='18' height='12' rx='1.5'/><path d='M9 20h6M12 16v4'/>",
        ["download"] = "<path d='M12 4v11m0 0-4-4m4 4 4-4M5 20h14'/>",
        ["pictures"] = "<rect x='3.5' y='5' width='17' height='14' rx='1.5'/><circle cx='9' cy='10' r='1.5'/><path d='m4 18 5-5 3 3 3-3 5 5'/>",
    };

    private static string Svg(string name, int size = 22) =>
        "<svg viewBox=\"0 0 24 24\" width=\"" + size + "\" height=\"" + size +
        "\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.6\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\">" +
        (IconPaths.TryGetValue(name, out var path) ? path : IconPaths["file"]) + "</svg>";

    private static string IconFor(string ext) => Svg(ext switch
    {
        "png" or "jpg" or "jpeg" or "gif" or "webp" or "bmp" or "ico" => "image",
        "mp4" or "webm" or "mkv" or "avi" or "mov" => "video",
        "mp3" or "wav" or "ogg" or "m4a" or "flac" => "music",
        "txt" or "log" or "md" or "doc" or "docx" or "xls" or "xlsx" or "csv" or "ppt" or "pptx" => "text",
        "zip" or "rar" or "7z" => "archive",
        "exe" or "msi" or "bat" or "cmd" => "code",
        _ => "file"
    }, 20);

    private const string PageCss = """
        :root{--bg:#f6f6f4;--card:#ffffff;--text:#202124;--muted:#6f7378;--line:#e3e3df;--accent:#2f5fd0;--hover:#f0f0ec}
        @media (prefers-color-scheme:dark){:root{--bg:#1b1c1e;--card:#242528;--text:#e8e8e6;--muted:#9a9da1;--line:#38393d;--hover:#2d2e32;--accent:#7ea2f4}}
        *{box-sizing:border-box}
        html,body{margin:0}
        body{font-family:"Segoe UI","Tahoma",sans-serif;background:var(--bg);color:var(--text);min-height:100vh;line-height:1.5}
        a{color:inherit;text-decoration:none}
        svg{flex:none}
        .hero{text-align:center;padding:44px 20px 20px}
        .hero-in{max-width:640px;margin:0 auto}
        .brand{font-size:13px;color:var(--muted);letter-spacing:.3px}
        .clock{font-size:44px;font-weight:300;margin-top:8px;line-height:1.1}
        .hero h1{margin:4px 0 0;font-size:18px;font-weight:500}
        .date{color:var(--muted);font-size:13px;margin-bottom:22px}
        .search{display:flex;align-items:center;background:var(--card);border:1px solid var(--line);border-radius:10px;padding:2px 4px 2px 10px}
        .search:focus-within{border-color:var(--accent)}
        .search .si{display:flex;padding-inline:10px 2px;color:var(--muted)}
        .search input{flex:1;border:0;outline:0;font-size:15px;padding:11px 6px;background:transparent;color:var(--text);font-family:inherit;min-width:0}
        .search button{border:0;background:var(--accent);color:#fff;font-size:14px;font-family:inherit;padding:8px 18px;border-radius:7px;cursor:pointer}
        .search button:hover{opacity:.9}
        .shortcuts{display:flex;flex-wrap:wrap;justify-content:center;gap:4px;margin-top:20px}
        .sc{display:flex;flex-direction:column;align-items:center;gap:6px;width:84px;padding:10px 4px;border-radius:10px}
        .sc:hover{background:var(--hover)}
        .sc-i{display:grid;place-items:center;width:46px;height:46px;border-radius:50%;font-weight:700;font-size:20px;color:#fff;box-shadow:0 6px 14px rgba(0,0,0,.22)}
        .sc-i{position:relative;overflow:hidden}
        .sc-i img{position:absolute;inset:0;width:100%;height:100%;object-fit:contain;padding:9px;background:#fff;border-radius:50%;opacity:0}
        .sc-i.has-icon img{opacity:1}
        .sc-i.has-icon b{visibility:hidden}
        .sc-t{font-size:12px;color:var(--text);max-width:80px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        main{max-width:960px;margin:0 auto;padding:8px 18px 12px}
        .card{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:18px;margin-bottom:14px}
        .card h2{margin:0 0 2px;font-size:15px;font-weight:600}
        .sub{color:var(--muted);font-size:12px;margin:0}
        .grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(140px,1fr));gap:8px;margin-top:12px}
        .grid.drives{grid-template-columns:repeat(auto-fill,minmax(240px,1fr))}
        .tile{display:flex;align-items:center;gap:10px;padding:11px 12px;border-radius:8px;border:1px solid var(--line)}
        .tile:hover{background:var(--hover)}
        .ti{display:flex;color:var(--muted)}
        .tn{font-size:14px}
        .drive{display:flex;align-items:center;gap:12px;padding:12px;border-radius:8px;border:1px solid var(--line)}
        .drive:hover{background:var(--hover)}
        .di{flex:1;min-width:0}
        .bar{height:4px;border-radius:2px;background:var(--line);margin:7px 0 5px;overflow:hidden}
        .bar i{display:block;height:100%;background:var(--accent)}
        .toolbar{display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin-bottom:10px}
        .btn{display:inline-block;background:var(--accent);color:#fff;padding:6px 14px;border-radius:7px;font-size:13px}
        .btn.ghost{background:transparent;color:var(--text);border:1px solid var(--line)}
        .btn.ghost:hover{background:var(--hover)}
        .crumbs{display:flex;flex-wrap:wrap;align-items:center;gap:2px;font-size:13px;flex:1;min-width:200px}
        .crumbs a{padding:3px 6px;border-radius:6px}
        .crumbs a:hover{background:var(--hover)}
        .sep,.dim{color:var(--muted)}
        .filter{border:1px solid var(--line);background:var(--bg);color:var(--text);padding:6px 12px;border-radius:7px;font-family:inherit;font-size:13px;outline:0;min-width:170px}
        .filter:focus{border-color:var(--accent)}
        .count{color:var(--muted);font-size:12px;margin:2px 2px 6px}
        .list{display:flex;flex-direction:column}
        .row{display:grid;grid-template-columns:30px 1fr 90px 130px;align-items:center;gap:8px;padding:7px 8px;border-radius:6px;font-size:14px;border-bottom:1px solid var(--line)}
        .row:last-child{border-bottom:0}
        a.row:hover{background:var(--hover)}
        .row.off{opacity:.45;cursor:not-allowed}
        .ri{display:flex;justify-content:center;color:var(--muted)}
        .rn{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;direction:auto}
        .rs,.rd{color:var(--muted);font-size:12px;direction:ltr;text-align:end}
        .empty{display:none;text-align:center;color:var(--muted);padding:22px 0 6px}
        .err{color:#c0392b}
        .notice{text-align:center;padding:30px 18px}
        .notice .big{color:var(--muted);display:flex;justify-content:center;margin-bottom:6px}
        .notice p{margin:6px 0 14px}
        footer{text-align:center;padding:14px 12px 26px;color:var(--muted);font-size:12px}
        @media (max-width:640px){.row{grid-template-columns:28px 1fr 80px}.rd{display:none}.clock{font-size:36px}}
        """;

    private const string PageScript = """
        (function () {
          var g = document.getElementById('greet'), c = document.getElementById('clock'), d = document.getElementById('date');
          function tick() {
            var n = new Date(), h = n.getHours();
            if (g) g.textContent = h < 12 ? 'صباح الخير' : h < 18 ? 'مساء الخير' : 'مساء النور';
            if (c) c.textContent = n.toLocaleTimeString('ar-EG', { hour: '2-digit', minute: '2-digit' });
            if (d) d.textContent = n.toLocaleDateString('ar-EG', { weekday: 'long', year: 'numeric', month: 'long', day: 'numeric' });
          }
          tick();
          setInterval(tick, 15000);

          var form = document.getElementById('sform');
          if (form) form.addEventListener('submit', function (e) {
            var v = form.q.value.trim();
            if (v && v.indexOf(' ') < 0 && /^[^\s\/]+\.[^\s]{2,}/.test(v)) {
              e.preventDefault();
              location.href = /^https?:\/\//i.test(v) ? v : 'https://' + v;
            }
          });

          var f = document.getElementById('filter');
          if (f) {
            f.addEventListener('input', function () {
              var q = f.value.trim().toLowerCase(), shown = 0;
              document.querySelectorAll('.row').forEach(function (r) {
                var ok = !q || (r.getAttribute('data-name') || '').indexOf(q) >= 0;
                r.style.display = ok ? '' : 'none';
                if (ok) shown++;
              });
              var em = document.getElementById('empty');
              if (em) em.style.display = shown ? 'none' : 'block';
            });
          }
        })();
        """;
}
