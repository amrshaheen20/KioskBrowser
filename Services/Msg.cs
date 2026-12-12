using System.Windows;

namespace KioskBrowser;

/// <summary>Drop-in for MessageBox.Show that shows the themed dialog.</summary>
public static class Msg
{
    public static MessageBoxResult Show(
        string text, string? title = null,
        MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None,
        MessageBoxResult defaultResult = MessageBoxResult.None)
        => Show(null, text, title, button, icon, defaultResult);

    public static MessageBoxResult Show(
        Window? owner, string text, string? title = null,
        MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        var app = Application.Current;
        if (app == null) return MessageBoxResult.None;

        if (!app.Dispatcher.CheckAccess())
            return app.Dispatcher.Invoke(() => Show(owner, text, title, button, icon, defaultResult));

        owner ??= app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? app.MainWindow;
        if (owner is { IsVisible: false }) owner = null;

        var dialog = new ModernMessageWindow(text, title ?? "Kiosk Browser", button, icon, defaultResult);
        if (owner != null && !ReferenceEquals(owner, dialog))
            dialog.Owner = owner;
        else
            dialog.Topmost = true;

        dialog.ShowDialog();
        return dialog.Result == MessageBoxResult.None
            ? (button == MessageBoxButton.OK ? MessageBoxResult.OK : MessageBoxResult.Cancel)
            : dialog.Result;
    }
}
