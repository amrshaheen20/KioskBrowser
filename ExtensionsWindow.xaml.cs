using System.IO;
using System.Windows;
using KioskBrowser.Services;
using Microsoft.Web.WebView2.Core;

namespace KioskBrowser;

public partial class ExtensionsWindow : Window
{
    private readonly CoreWebView2Profile _profile;

    public ExtensionsWindow(CoreWebView2Profile profile)
    {
        InitializeComponent();
        _profile = profile;
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            ExtList.ItemsSource = await ExtensionService.ListAsync(_profile);
        }
        catch (Exception ex)
        {
            InfoText.Text = ex.Message;
        }
    }

    private async Task RunAsync(string working, Func<Task<string>> action)
    {
        IsEnabled = false;
        InfoText.Foreground = System.Windows.Media.Brushes.LightGray;
        InfoText.Text = working;
        try
        {
            InfoText.Text = await action();
            await RefreshAsync();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            InfoText.Text = "تعذر الكتابة في مجلد الإضافات. شغّل المتصفح كمسؤول.";
        }
        catch (Exception ex)
        {
            InfoText.Text = ex.Message;
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void Store_Click(object sender, RoutedEventArgs e) =>
        await RunAsync("جارٍ التنزيل والتثبيت...", async () =>
        {
            var ext = await ExtensionService.InstallFromStoreAsync(_profile, StoreBox.Text);
            StoreBox.Clear();
            return $"تم تثبيت: {ext.Name}. أعد تحميل الصفحات المفتوحة.";
        });

    private async void Folder_Click(object sender, RoutedEventArgs e)
    {
#if NETFRAMEWORK
        // .NET Framework has no folder picker in WPF: pick the extension's manifest.json instead.
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "اختر ملف manifest.json داخل مجلد الإضافة",
            Filter = "manifest.json|manifest.json",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        var folderName = Path.GetDirectoryName(dialog.FileName)!;
#else
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "اختر مجلد الإضافة (الذي فيه manifest.json)" };
        if (dialog.ShowDialog(this) != true) return;
        var folderName = dialog.FolderName;
#endif

        await RunAsync("جارٍ التثبيت...", async () =>
        {
            var ext = await ExtensionService.AddCopyOfFolderAsync(_profile, folderName);
            return $"تم تثبيت: {ext.Name}. أعد تحميل الصفحات المفتوحة.";
        });
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (ExtList.SelectedItem is not ExtensionInfo ext) { InfoText.Text = "اختر إضافة أولاً."; return; }
        await RunAsync("جارٍ الإزالة...", async () =>
        {
            await ExtensionService.RemoveAsync(ext);
            return $"تمت إزالة: {ext.Name}";
        });
    }

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (ExtList.SelectedItem is not ExtensionInfo ext) { InfoText.Text = "اختر إضافة أولاً."; return; }
        await RunAsync("...", async () =>
        {
            await ExtensionService.SetEnabledAsync(ext, !ext.Enabled);
            return ext.Enabled ? $"تم تعطيل: {ext.Name}" : $"تم تفعيل: {ext.Name}";
        });
    }
}
