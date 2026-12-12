using System.Text;
using System.Windows;
using System.Windows.Controls;
using KioskBrowser.Models;
using KioskBrowser.Services;

namespace KioskBrowser;

/// <summary>Edits a working copy of the settings; the caller saves it when the dialog returns true.</summary>
public partial class SettingsWindow : Window
{
    // Types that can run code or launch programs must never be openable from the file browser.
    private static readonly HashSet<string> UnsafeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "html", "htm", "xhtml", "svg", "xml", "js", "mjs", "hta", "exe", "msi", "bat", "cmd", "com",
        "scr", "ps1", "vbs", "vbe", "wsf", "lnk", "dll", "jar", "reg", "url"
    };

    private readonly BrowserSettings _working;

    public SettingsWindow(BrowserSettings working)
    {
        InitializeComponent();
        _working = working;

        StartPageBox.Text = working.StartPage;
        MaxTabsBox.Text = working.MaxTabs.ToString();
        SelectChoice(ThemeBox, working.Theme, "Light");
        SelectChoice(ExitActionBox, working.ExitAction, "None");
        SyncUrlBox.Text = working.SyncUrl;
        SyncKeyBox.Text = working.SyncApiKey;
        SyncIntervalBox.Text = working.SyncIntervalSeconds.ToString();
        SyncUploadBox.IsChecked = working.SyncUploadHistory;
        ExtensionsEnabledBox.IsChecked = working.ExtensionsEnabled;
        FullscreenBox.IsChecked = working.Fullscreen;
        AlwaysOnTopBox.IsChecked = working.AlwaysOnTop;
        ShowAddressBarBox.IsChecked = working.ShowAddressBar;
        ShowBookmarksBarBox.IsChecked = working.ShowBookmarksBar;
        KeepHistoryBox.IsChecked = working.KeepHistory;
        RememberLoginsBox.IsChecked = working.RememberLogins;
        AllowHttpBox.IsChecked = working.AllowHttp;
        ShowSystemTrayBox.IsChecked = working.ShowSystemTray;
        RequirePinToCloseBox.IsChecked = working.RequirePinToClose;
        AllowDownloadsBox.IsChecked = working.AllowDownloads;
        AllowPopupsBox.IsChecked = working.AllowPopups;
        AllowExternalProtocolsBox.IsChecked = working.AllowExternalProtocols;
        AllowInsecureCertificatesBox.IsChecked = working.AllowInsecureCertificates;
        HideYouTubeShortsBox.IsChecked = working.HideYouTubeShorts;
        YouTubeHomeSearchOnlyBox.IsChecked = working.YouTubeHomeSearchOnly;
        UseCustomHomePageBox.IsChecked = working.UseCustomHomePage;
        ShowLocalFilesBox.IsChecked = working.ShowLocalFiles;
        ShowMtpDevicesBox.IsChecked = working.ShowMtpDevices;
        RootsBox.Text = string.Join(Environment.NewLine, working.LocalFileRoots ?? new List<string>());
        ExtensionsBox.Text = string.Join(", ", working.FileExtensions ?? new List<string>());
    }

    private static void SelectChoice(Panel panel, string? value, string fallback)
    {
        RadioButton? match = null, def = null;
        foreach (var radio in panel.Children.OfType<RadioButton>())
        {
            if ((string?)radio.Tag == value) match = radio;
            if ((string?)radio.Tag == fallback) def = radio;
        }
        var chosen = match ?? def ?? panel.Children.OfType<RadioButton>().FirstOrDefault();
        if (chosen != null) chosen.IsChecked = true;
    }

    private static string SelectedChoice(Panel panel, string fallback) =>
        panel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? fallback;

    private StackPanel[] Pages => new[] { PageGeneral, PageAppearance, PageSecurity, PageHome, PageYouTube, PageSync, PageExtensions, PageDiagnostics };

    private StackPanel? PageFor(object? nav) => nav switch
    {
        var n when ReferenceEquals(n, NavGeneral) => PageGeneral,
        var n when ReferenceEquals(n, NavAppearance) => PageAppearance,
        var n when ReferenceEquals(n, NavSecurity) => PageSecurity,
        var n when ReferenceEquals(n, NavHome) => PageHome,
        var n when ReferenceEquals(n, NavYouTube) => PageYouTube,
        var n when ReferenceEquals(n, NavSync) => PageSync,
        var n when ReferenceEquals(n, NavExtensions) => PageExtensions,
        var n when ReferenceEquals(n, NavDiagnostics) => PageDiagnostics,
        _ => null
    };

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageExtensions == null || NoResultsText == null) return; // still building the window
        if (SearchBox != null && SearchBox.Text.Length > 0) SearchBox.Clear(); // leaving search mode

        var target = PageFor(sender);
        foreach (var page in Pages)
            page.Visibility = ReferenceEquals(page, target) ? Visibility.Visible : Visibility.Collapsed;

        if (ReferenceEquals(target, PageDiagnostics) && DiagBox.Text.Length == 0) RefreshDiagnostics();
    }

    private void RefreshDiagnostics()
    {
        try { DiagBox.Text = DiagnosticsService.Build(); }
        catch (Exception ex) { DiagBox.Text = "تعذر جمع المعلومات: " + ex.Message; }
    }

    private void DiagRefresh_Click(object sender, RoutedEventArgs e) => RefreshDiagnostics();

    private void DiagCopy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(DiagBox.Text); } catch { }
    }

    private void DiagOpenFolder_Click(object sender, RoutedEventArgs e) => DiagnosticsService.OpenDataFolder();

    private void DiagClear_Click(object sender, RoutedEventArgs e)
    {
        var failed = DiagnosticsService.ClearLogs();
        RefreshDiagnostics();
        if (failed > 0) Msg.Show("تعذر حذف " + failed + " ملف (قيد الاستخدام).", "التشخيص", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (PageExtensions == null || NoResultsText == null) return;

        var query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            // Back to normal: every card visible, only the selected page shown.
            foreach (var page in Pages)
                foreach (UIElement child in page.Children)
                    child.Visibility = Visibility.Visible;

            var selected = NavPanel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true);
            var target = PageFor(selected);
            foreach (var page in Pages)
                page.Visibility = ReferenceEquals(page, target) ? Visibility.Visible : Visibility.Collapsed;
            NoResultsText.Visibility = Visibility.Collapsed;
            return;
        }

        var any = false;
        foreach (var page in Pages)
        {
            var pageHasMatch = false;
            for (var i = 1; i < page.Children.Count; i++)   // child 0 is the page title
            {
                var card = page.Children[i];
                var hit = CardText(card).Contains(query, StringComparison.CurrentCultureIgnoreCase);
                card.Visibility = hit ? Visibility.Visible : Visibility.Collapsed;
                pageHasMatch |= hit;
            }

            page.Children[0].Visibility = pageHasMatch ? Visibility.Visible : Visibility.Collapsed;
            page.Visibility = pageHasMatch ? Visibility.Visible : Visibility.Collapsed;
            any |= pageHasMatch;
        }

        NoResultsText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string CardText(DependencyObject root)
    {
        var text = new StringBuilder();

        void Walk(object? node)
        {
            switch (node)
            {
                case null:
                    return;
                case string s:
                    text.Append(s).Append(' ');
                    return;
                case TextBlock block:
                    text.Append(block.Text).Append(' ');
                    return;
            }

            if (node is FrameworkElement element && element.Tag is string tag)
                text.Append(tag).Append(' ');

            if (node is DependencyObject dependency)
                foreach (var child in LogicalTreeHelper.GetChildren(dependency))
                    Walk(child);
        }

        Walk(root);
        return text.ToString();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var startPage = StartPageBox.Text.Trim();
        if (!Uri.TryCreate(startPage, UriKind.Absolute, out var start) ||
            (start.Scheme != Uri.UriSchemeHttps && start.Scheme != Uri.UriSchemeHttp))
        {
            ErrorText.Text = "صفحة البداية يجب أن تكون رابطاً كاملاً يبدأ بـ https://";
            return;
        }

        if (!int.TryParse(MaxTabsBox.Text.Trim(), out var maxTabs) || maxTabs < 1 || maxTabs > 100)
        {
            ErrorText.Text = "عدد التبويبات يجب أن يكون بين 1 و 100.";
            return;
        }

        var syncUrl = SyncUrlBox.Text.Trim();
        if (syncUrl.Length > 0 &&
            (!Uri.TryCreate(syncUrl, UriKind.Absolute, out var sync) || sync.Scheme != Uri.UriSchemeHttps))
        {
            ErrorText.Text = "رابط المزامنة يجب أن يبدأ بـ https:// أو يُترك فارغاً.";
            return;
        }

        if (!int.TryParse(SyncIntervalBox.Text.Trim(), out var syncSeconds) || syncSeconds < 30 || syncSeconds > 3600)
        {
            ErrorText.Text = "فترة المزامنة بين 30 و 3600 ثانية.";
            return;
        }

        if (SyncUploadBox.IsChecked == true && (syncUrl.Length == 0 || SyncKeyBox.Text.Trim().Length == 0))
        {
            ErrorText.Text = "رفع السجل يحتاج رابط المزامنة ومفتاح API.";
            return;
        }

        var extensions = ExtensionsBox.Text
            .Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim().TrimStart('.').ToLowerInvariant())
            .Where(x => x.Length > 0)
            .Distinct()
            .ToList();

        var unsafeFound = extensions.Where(UnsafeExtensions.Contains).ToList();
        if (unsafeFound.Count > 0)
        {
            ErrorText.Text = "أنواع غير مسموحة لأنها تشغّل برامج أو سكربتات: " + string.Join(", ", unsafeFound);
            return;
        }

        _working.StartPage = startPage;
        _working.MaxTabs = maxTabs;
        _working.Theme = SelectedChoice(ThemeBox, "Light");
        _working.ExitAction = SelectedChoice(ExitActionBox, "None");
        _working.SyncUrl = syncUrl;
        _working.SyncApiKey = SyncKeyBox.Text.Trim();
        _working.SyncIntervalSeconds = syncSeconds;
        _working.SyncUploadHistory = SyncUploadBox.IsChecked == true;
        _working.ExtensionsEnabled = ExtensionsEnabledBox.IsChecked == true;
        _working.Fullscreen = FullscreenBox.IsChecked == true;
        _working.AlwaysOnTop = AlwaysOnTopBox.IsChecked == true;
        _working.ShowAddressBar = ShowAddressBarBox.IsChecked == true;
        _working.ShowBookmarksBar = ShowBookmarksBarBox.IsChecked == true;
        _working.KeepHistory = KeepHistoryBox.IsChecked == true;
        _working.RememberLogins = RememberLoginsBox.IsChecked == true;
        _working.AllowHttp = AllowHttpBox.IsChecked == true;
        _working.ShowSystemTray = ShowSystemTrayBox.IsChecked == true;
        _working.RequirePinToClose = RequirePinToCloseBox.IsChecked == true;
        _working.AllowDownloads = AllowDownloadsBox.IsChecked == true;
        _working.AllowPopups = AllowPopupsBox.IsChecked == true;
        _working.AllowExternalProtocols = AllowExternalProtocolsBox.IsChecked == true;
        _working.AllowInsecureCertificates = AllowInsecureCertificatesBox.IsChecked == true;
        _working.HideYouTubeShorts = HideYouTubeShortsBox.IsChecked == true;
        _working.YouTubeHomeSearchOnly = YouTubeHomeSearchOnlyBox.IsChecked == true;
        _working.UseCustomHomePage = UseCustomHomePageBox.IsChecked == true;
        _working.ShowLocalFiles = ShowLocalFilesBox.IsChecked == true;
        _working.ShowMtpDevices = ShowMtpDevicesBox.IsChecked == true;
        _working.LocalFileRoots = RootsBox.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToList();
        _working.FileExtensions = extensions;

        DialogResult = true;
    }
}
