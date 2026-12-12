using System.IO;
using System.Text.Json;
using KioskBrowser.Models;

namespace KioskBrowser.Services;

public sealed class HistoryService
{
    private const int MaxEntries = 1000;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false, PropertyNameCaseInsensitive = true };
    private readonly List<HistoryEntry> _entries;

    public string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KioskBrowser", "history.json");

    public IReadOnlyList<HistoryEntry> Entries => _entries;

    public HistoryService()
    {
        _entries = Load();
    }

    private List<HistoryEntry> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<HistoryEntry>();
            return JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(FilePath), Options) ?? new List<HistoryEntry>();
        }
        catch
        {
            return new List<HistoryEntry>();
        }
    }

    public void Record(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(url)) return;

        var last = _entries.Count > 0 ? _entries[^1] : null;
        if (last != null && string.Equals(last.Url, url, StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(title)) last.Title = title;
            last.VisitedAt = DateTime.Now;
        }
        else
        {
            _entries.Add(new HistoryEntry { Url = url, Title = title ?? "", VisitedAt = DateTime.Now });
            if (_entries.Count > MaxEntries)
                _entries.RemoveRange(0, _entries.Count - MaxEntries);
        }

        Save();
    }

    public void UpdateTitle(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(title)) return;
        for (var i = _entries.Count - 1; i >= 0 && i >= _entries.Count - 5; i--)
        {
            if (string.Equals(_entries[i].Url, url, StringComparison.OrdinalIgnoreCase))
            {
                if (_entries[i].Title != title)
                {
                    _entries[i].Title = title;
                    Save();
                }
                return;
            }
        }
    }

    public void Clear()
    {
        _entries.Clear();
        Save();
    }

    // Saving after every page title change made YouTube-like sites stutter; save once things calm down.
    private System.Windows.Threading.DispatcherTimer? _saveTimer;

    private void Save()
    {
        _saveTimer ??= CreateTimer();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private System.Windows.Threading.DispatcherTimer CreateTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Flush();
        };
        return timer;
    }

    /// <summary>Writes the history now (also called when the browser closes).</summary>
    public void Flush()
    {
        _saveTimer?.Stop();
        try
        {
            var json = JsonSerializer.Serialize(_entries, Options);   // snapshot on the UI thread
            var path = FilePath;
            Task.Run(() =>
            {
                try
                {
                    lock (WriteLock)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        var temp = path + ".tmp";
                        File.WriteAllText(temp, json);
                        Compat.MoveOverwrite(temp, path);
                    }
                }
                catch
                {
                    // History is a convenience; never crash the browser because of it.
                }
            });
        }
        catch
        {
        }
    }

    private static readonly object WriteLock = new();
}
