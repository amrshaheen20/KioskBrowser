using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using KioskBrowser.Models;

namespace KioskBrowser.Services;

/// <summary>
/// Talks to the Google Apps Script web app: downloads block rules (domains / title words, including
/// "un-block" overrides) and, only when enabled in the settings, uploads the browsing history.
/// Every call is best-effort and runs in the background; a failure never stops the browser.
/// </summary>
public sealed class SyncService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed record HistoryUpload(string Timestamp, string Url, string Title);

    private sealed class RulesResponse
    {
        public bool Success { get; set; }
        public List<string>? Domains { get; set; }
        public List<string>? Allowed { get; set; }
        public List<string>? Keywords { get; set; }
        public List<string>? RemovedKeywords { get; set; }
    }

    private readonly BrowserSettings _settings;
    private readonly string _cachePath;
    private readonly object _lock = new();
    private readonly List<HistoryUpload> _queue = [];

    public string DeviceId { get; } = Environment.MachineName;
    public string LastMessage { get; private set; } = "";

    public SyncService(BrowserSettings settings)
    {
        _settings = settings;
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KioskBrowser");
        _cachePath = Path.Combine(dir, "remote-rules.json");
    }

    public bool IsConfigured =>
        Uri.TryCreate(_settings.SyncUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>Fast, offline: applies the last rules received (so blocking works before the network answers).</summary>
    public void LoadCache()
    {
        try
        {
            if (!IsConfigured || !File.Exists(_cachePath)) return;
            var rules = JsonSerializer.Deserialize<RulesResponse>(File.ReadAllText(_cachePath), JsonOptions);
            if (rules != null) Apply(rules);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged cache is simply ignored; the next successful download replaces it.
        }
    }

    /// <summary>Downloads the rules. Returns true when they were received and applied.</summary>
    public async Task<bool> RefreshRulesAsync(CancellationToken ct = default)
    {
        if (!IsConfigured) return false;

        try
        {
            var url = _settings.SyncUrl + (_settings.SyncUrl.Contains('?') ? "&" : "?") + "action=getRules";
            var json = await Http.GetStringAsync(url, ct);
            var rules = JsonSerializer.Deserialize<RulesResponse>(json, JsonOptions);

            // An old script version (no "getRules") or an error page: keep what we already have.
            if (rules is not { Success: true } || rules.Domains == null)
            {
                LastMessage = "رد المزامنة غير مفهوم (تأكد من نشر آخر نسخة من Code.gs).";
                return false;
            }

            Apply(rules);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
                File.WriteAllText(_cachePath, json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            LastMessage = "تمت مزامنة القواعد";
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            LastMessage = "تعذرت مزامنة القواعد: " + ex.Message;
            return false;
        }
    }

    private void Apply(RulesResponse rules)
    {
        _settings.RemoteBlockedDomains = SettingsService.NormalizeRules(rules.Domains);
        _settings.RemoteAllowedDomains = SettingsService.NormalizeRules(rules.Allowed);
        _settings.RemoteBlockedTitleKeywords = SettingsService.NormalizeKeywords(rules.Keywords);
        _settings.RemoteRemovedTitleKeywords = SettingsService.NormalizeKeywords(rules.RemovedKeywords);
    }

    public void EnqueueHistory(string url, string title)
    {
        if (!IsConfigured || !_settings.SyncUploadHistory) return;
        lock (_lock)
        {
            if (_queue.Count > 0 && _queue[^1].Url == url) return;
            _queue.Add(new HistoryUpload(DateTime.UtcNow.ToString("o"), url, title ?? ""));
            if (_queue.Count > 1000) _queue.RemoveRange(0, _queue.Count - 1000);
        }
    }

    /// <summary>SPA pages are queued before their title is known; fill it in when it arrives.</summary>
    public void UpdateQueuedTitle(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        lock (_lock)
        {
            for (var i = _queue.Count - 1; i >= Math.Max(0, _queue.Count - 5); i--)
                if (_queue[i].Url == url && _queue[i].Title.Length == 0)
                {
                    _queue[i] = _queue[i] with { Title = title };
                    return;
                }
        }
    }

    public async Task FlushAsync(CancellationToken ct = default)
    {
        if (!IsConfigured || !_settings.SyncUploadHistory) return;

        List<HistoryUpload> batch;
        lock (_lock)
        {
            batch = [.. _queue];
            _queue.Clear();
        }

        try
        {
            await PostAsync(new { action = "heartbeat", deviceId = DeviceId }, ct);
            if (batch.Count > 0)
            {
                await PostAsync(new
                {
                    action = "history",
                    deviceId = DeviceId,
                    records = batch.Select(r => new { timestamp = r.Timestamp, url = r.Url, title = r.Title })
                }, ct);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            lock (_lock) _queue.InsertRange(0, batch);   // try again at the next tick
            LastMessage = "تعذر رفع السجل: " + ex.Message;
        }
    }

    private async Task PostAsync(object payload, CancellationToken ct)
    {
        // The key travels inside the same JSON object as the action fields.
        var fields = JsonSerializer.SerializeToElement(payload).EnumerateObject()
            .ToDictionary(p => p.Name, p => (object?)p.Value.Clone());
        fields["key"] = _settings.SyncApiKey;
        var body = JsonSerializer.Serialize(fields);

        using var content = new StringContent(body, Encoding.UTF8, "text/plain");
        using var response = await Http.PostAsync(_settings.SyncUrl, content, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException(
                doc.RootElement.TryGetProperty("error", out var err) ? err.GetString() ?? "error" : "رد غير متوقع");
    }
}
