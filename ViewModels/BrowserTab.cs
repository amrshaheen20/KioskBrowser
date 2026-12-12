using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace KioskBrowser.ViewModels;

/// <summary>One browser tab: its own WebView2 plus the data the tab strip binds to.</summary>
public sealed class BrowserTab : INotifyPropertyChanged
{
    private string _title = "علامة تبويب جديدة";
    private ImageSource? _favicon;
    private bool _isLoading;
    private string? _blockedMessage;

    public BrowserTab(WebView2 browser) => Browser = browser;

    public WebView2 Browser { get; }

    public CoreWebView2? Core => Browser.CoreWebView2;

    public string Url { get; set; } = "";

    public string Title
    {
        get => _title;
        set => Set(ref _title, value);
    }

    public ImageSource? Favicon
    {
        get => _favicon;
        set => Set(ref _favicon, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        set => Set(ref _isLoading, value);
    }

    /// <summary>Non-null while the tab shows the "site blocked" page.</summary>
    public string? BlockedMessage
    {
        get => _blockedMessage;
        set => Set(ref _blockedMessage, value);
    }

    public bool IsBlocked => _blockedMessage != null;

    /// <summary>
    /// True when the block page covers a page that is still loaded (the navigation was cancelled), so "Back"
    /// should just remove the block page instead of going further back in the history.
    /// </summary>
    public bool DismissOnBack { get; set; }

    /// <summary>http:// address to try if the https:// guess for a typed address fails (only when AllowHttp is on).</summary>
    public string? HttpFallbackUrl { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
