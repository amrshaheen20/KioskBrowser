using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KioskBrowser.Models;
using KioskBrowser.Services;

namespace KioskBrowser;

public partial class HistoryWindow : Window
{
    private readonly HistoryService _history;
    private readonly Action<string> _open;
    private readonly Func<Window, bool> _authorizeClear;

    public HistoryWindow(HistoryService history, Action<string> open, Func<Window, bool> authorizeClear)
    {
        InitializeComponent();
        _history = history;
        _open = open;
        _authorizeClear = authorizeClear;
        Refresh();
    }

    private void Refresh()
    {
        if (_history == null) return;

        var query = SearchBox.Text.Trim();
        var items = _history.Entries
            .Where(e => query.Length == 0 ||
                        e.Url.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        e.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.VisitedAt)
            .Take(500)
            .ToList();

        HistoryList.ItemsSource = items;
        CountText.Text = items.Count == 0 ? "لا توجد عناصر في السجل." : $"{items.Count} عنصر";
    }

    private void OpenSelected()
    {
        if (HistoryList.SelectedItem is not HistoryEntry entry) return;
        _open(entry.Url);
        Close();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => Refresh();

    private void HistoryList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => OpenSelected();

    private void HistoryList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenSelected();
            e.Handled = true;
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        // Clearing history needs the administrator password so it can't be used to hide activity.
        if (!_authorizeClear(this)) return;

        _history.Clear();
        Refresh();
    }
}
