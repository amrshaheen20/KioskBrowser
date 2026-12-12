using System.IO;
using System.Text.Json;
using KioskBrowser.Models;

namespace KioskBrowser.Services;

public sealed class BookmarksService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KioskBrowser", "bookmarks.json");

    public List<Bookmark> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<Bookmark>();
            return JsonSerializer.Deserialize<List<Bookmark>>(File.ReadAllText(FilePath), Options) ?? new List<Bookmark>();
        }
        catch
        {
            return new List<Bookmark>();
        }
    }

    public void Save(IEnumerable<Bookmark> items)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(items.ToList(), Options));
            Compat.MoveOverwrite(temp, FilePath);
        }
        catch
        {
            // Bookmarks are a convenience; never crash the browser because of them.
        }
    }
}
