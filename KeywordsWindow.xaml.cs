using System.IO;
using System.Windows;
using KioskBrowser.Models;
using KioskBrowser.Services;

namespace KioskBrowser;

public partial class KeywordsWindow : Window
{
    private readonly SettingsService _service;
    private readonly BrowserSettings _settings;

    public KeywordsWindow(SettingsService service, BrowserSettings settings)
    {
        InitializeComponent();
        _service = service;
        _settings = settings;
        Refresh();
        Loaded += (_, _) => WordBox.Focus();
    }

    private void Refresh() =>
        WordsList.ItemsSource = _settings.BlockedTitleKeywords
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

    private bool Commit(List<string> updated)
    {
        var previous = _settings.BlockedTitleKeywords;
        _settings.BlockedTitleKeywords = updated;
        try
        {
            _service.Save(_settings);
            Refresh();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            _settings.BlockedTitleKeywords = previous;
            InfoText.Text = "تعذر حفظ الملف. شغّل المتصفح كمسؤول أو امنح صلاحية الكتابة على مجلد البرنامج.";
            return false;
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var word = WordBox.Text.Trim().ToLowerInvariant();
        if (word.Length < 2)
        {
            InfoText.Text = "اكتب كلمة من حرفين على الأقل.";
            return;
        }

        if (_settings.BlockedTitleKeywords.Contains(word, StringComparer.OrdinalIgnoreCase))
        {
            InfoText.Text = "هذه الكلمة مضافة بالفعل.";
            return;
        }

        if (Commit([.. _settings.BlockedTitleKeywords, word]))
        {
            WordBox.Clear();
            InfoText.Text = "";
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var selected = WordsList.SelectedItems.OfType<string>().ToList();
        if (selected.Count == 0)
        {
            InfoText.Text = "اختر كلمة من القائمة أولاً.";
            return;
        }

        if (Commit(_settings.BlockedTitleKeywords
                .Where(x => !selected.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList()))
            InfoText.Text = "";
    }
}
