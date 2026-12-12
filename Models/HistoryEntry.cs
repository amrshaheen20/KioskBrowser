using System.Text.Json.Serialization;

namespace KioskBrowser.Models;

public sealed class HistoryEntry
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime VisitedAt { get; set; } = DateTime.Now;

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Url : Title;

    [JsonIgnore]
    public string TimeText => VisitedAt.ToString("yyyy/MM/dd  HH:mm");
}
