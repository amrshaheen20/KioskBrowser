using System.IO;
using System.Security.Cryptography;
using System.Text;
using MediaDevices;

namespace KioskBrowser.Services;

/// <summary>
/// Reads files from phones / cameras connected over MTP (they have no drive letter, so
/// System.IO cannot see them). Uses the Windows Portable Devices API through the
/// "MediaDevices" package. Files are copied to a local cache folder before they are opened.
/// </summary>
public static class MtpService
{
    public sealed record Device(string Id, string Name);
    public sealed record Entry(string Name, string FullPath, bool IsDirectory, long Size, DateTime? Date);

    private const int MaxEntries = 1500;
    private const long MaxDownloadBytes = 1L * 1024 * 1024 * 1024; // 1 GB

    public static string CacheDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KioskBrowser", "mtp-cache");

    public static bool IsInCache(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetFullPath(CacheDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static List<Device> ListDevices()
    {
        var result = new List<Device>();
        foreach (var d in MediaDevice.GetDevices())
        {
            var name = !string.IsNullOrWhiteSpace(d.FriendlyName) ? d.FriendlyName : d.Description;
            result.Add(new Device(d.DeviceId, string.IsNullOrWhiteSpace(name) ? "جهاز" : name));
        }
        return result;
    }

    private static MediaDevice Open(string deviceId)
    {
        var device = MediaDevice.GetDevices().FirstOrDefault(d => d.DeviceId == deviceId)
                     ?? throw new InvalidOperationException("الجهاز غير متصل.");
        device.Connect();
        return device;
    }

    /// <summary>Empty path = the storages of the phone (Internal storage, SD card...).</summary>
    public static List<Entry> List(string deviceId, string path, out bool truncated)
    {
        truncated = false;
        var list = new List<Entry>();
        var device = Open(deviceId);
        try
        {
            if (string.IsNullOrEmpty(path))
            {
                foreach (var drive in device.GetDrives() ?? Enumerable.Empty<MediaDriveInfo>())
                {
                    var root = drive.RootDirectory;
                    var name = string.IsNullOrWhiteSpace(drive.Name) ? root.Name : drive.Name;
                    list.Add(new Entry(name, root.FullName, true, 0, null));
                }
                return list;
            }

            var dir = device.GetDirectoryInfo(path);
            foreach (var d in dir.EnumerateDirectories())
            {
                if (list.Count >= MaxEntries) { truncated = true; break; }
                list.Add(new Entry(d.Name, d.FullName, true, 0, d.LastWriteTime));
            }
            foreach (var f in dir.EnumerateFiles())
            {
                if (list.Count >= MaxEntries) { truncated = true; break; }
                list.Add(new Entry(f.Name, f.FullName, false, (long)f.Length, f.LastWriteTime));
            }
            return list;
        }
        finally
        {
            try { device.Disconnect(); } catch { }
            device.Dispose();
        }
    }

    /// <summary>Copies one file from the phone to the cache and returns the local path.</summary>
    public static string Download(string deviceId, string path)
    {
        var device = Open(deviceId);
        try
        {
            var info = device.GetFileInfo(path);
            if ((long)info.Length > MaxDownloadBytes)
                throw new InvalidOperationException("الملف أكبر من 1 جيجابايت.");

            CleanOld();

            var hash = Compat.Sha256Hex(deviceId + "|" + path, 16);
            var folder = Path.Combine(CacheDir, hash);
            Directory.CreateDirectory(folder);

            var safeName = string.Concat(info.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var target = Path.Combine(folder, safeName);

            using (var stream = File.Create(target))
                device.DownloadFile(path, stream);

            return target;
        }
        finally
        {
            try { device.Disconnect(); } catch { }
            device.Dispose();
        }
    }

    private static void CleanOld()
    {
        try
        {
            if (!Directory.Exists(CacheDir)) return;
            foreach (var dir in Directory.GetDirectories(CacheDir))
            {
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > TimeSpan.FromHours(24))
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            }
        }
        catch { }
    }

    /// <summary>Deletes everything in the cache (called when the browser closes).</summary>
    public static void ClearCache()
    {
        try { if (Directory.Exists(CacheDir)) Directory.Delete(CacheDir, true); } catch { }
    }
}
