using System.IO;
using System.Windows;
using KioskBrowser.Models;
using KioskBrowser.Services;

namespace KioskBrowser;

public partial class BlockedSitesWindow : Window
{
    private sealed record RuleRow(string Rule, string Kind);

    private readonly SettingsService _service;
    private readonly BrowserSettings _settings;

    public BlockedSitesWindow(SettingsService service, BrowserSettings settings)
    {
        InitializeComponent();
        _service = service;
        _settings = settings;
        Refresh();
        Loaded += (_, _) => RuleBox.Focus();
    }

    private void Refresh()
    {
        RulesList.ItemsSource = _settings.BlockedDomains
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Select(x => new RuleRow(x, x.Contains('/') ? "فرع من موقع" : "موقع كامل"))
            .ToList();
    }

    /// <summary>Applies the change to the live list and writes the JSON file; rolls back if it can't be saved.</summary>
    private bool Commit(List<string> updated)
    {
        var previous = _settings.BlockedDomains;
        _settings.BlockedDomains = updated;
        try
        {
            _service.Save(_settings);
            Refresh();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            _settings.BlockedDomains = previous;
            InfoText.Text = "تعذر حفظ الملف. شغّل المتصفح كمسؤول أو امنح صلاحية الكتابة على مجلد البرنامج.";
            return false;
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (!UrlPolicy.TryNormalizeRule(RuleBox.Text, out var rule))
        {
            InfoText.Text = "اكتب نطاقاً صحيحاً مثل facebook.com أو فرعاً مثل youtube.com/playables";
            return;
        }

        if (_settings.BlockedDomains.Contains(rule, StringComparer.OrdinalIgnoreCase))
        {
            InfoText.Text = "هذا الحظر مضاف بالفعل.";
            return;
        }

        if (Commit([.. _settings.BlockedDomains, rule]))
        {
            RuleBox.Clear();
            InfoText.Text = "";
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var selected = RulesList.SelectedItems.OfType<RuleRow>().Select(r => r.Rule).ToList();
        if (selected.Count == 0)
        {
            InfoText.Text = "اختر عنصراً من القائمة أولاً.";
            return;
        }

        if (Commit(_settings.BlockedDomains
                .Where(x => !selected.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList()))
            InfoText.Text = "";
    }
}
