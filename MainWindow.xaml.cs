using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KioskBrowser.Models;
using KioskBrowser.Services;
using KioskBrowser.ViewModels;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace KioskBrowser;

public partial class MainWindow : Window
{
    private readonly SettingsService _settingsService = new();
    private readonly ProtectedSitesService _protectedSitesService = new();
    private readonly BookmarksService _bookmarksService = new();
    private readonly HistoryService _history = new();
    private SyncService _sync = null!;
    private DispatcherTimer? _syncTimer;
    private bool _syncRunning;
    private readonly UpdateService _updateService = new();

    private readonly HashSet<string> _authorizedProtectedHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<BrowserTab> _tabs = new();
    private readonly ObservableCollection<Bookmark> _bookmarks = new();
    private readonly Stack<string> _closedTabs = new();

    private CoreWebView2Environment? _environment;
    private BrowserTab? _active;
    private BrowserSettings _settings = new();
    private UrlPolicy _policy = null!;

    private bool _ready;
    private bool _allowClose;
    private bool _updateInProgress;
    private bool _protectedPromptActive;
    private bool _bookmarksBarEnabled = true;
    private bool _htmlFullscreen;
    private bool _suppressSuggest;
    // Set only when the administrator closed the browser with the PIN; update/startup failures never trigger it.
    private bool _exitActionAllowed;
    private bool _cookiesFlushed;
    private DispatcherTimer? _cookieTimer;
    private WindowState _stateBeforeHtmlFullscreen = WindowState.Normal;

    private string _statusMessage = "جاهز";
    private string _hoverText = "";
    private string _typedText = "";
    private string _lastCombo = "";
    private long _lastComboTick;

    /// <summary>Where the Home button, new tabs and startup go.</summary>
    private string HomeAddress => _settings.UseCustomHomePage ? HomePageService.HomeUrl : _settings.StartPage;

    private static readonly double[] ZoomSteps =
        { 0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0, 5.0 };

    private static readonly HashSet<string> AllowedContextItems = new(StringComparer.OrdinalIgnoreCase)
    {
        "back", "forward", "reload", "copy", "cut", "paste", "pasteAsPlainText", "selectAll",
        "undo", "redo", "copyLinkLocation", "copyImage", "openLinkInNewWindow"
    };

    private static readonly SolidColorBrush StarOnBrush = new(Color.FromRgb(0x1A, 0x73, 0xE8));
    private static readonly SolidColorBrush StarOffBrush = new(Color.FromRgb(0x5F, 0x63, 0x68));
    private static readonly SolidColorBrush WarnBrush = new(Color.FromRgb(0xB0, 0x60, 0x00));

    // Chromium swallows keyboard shortcuts before WPF sees them, so the page
    // reports them to the host. Combos are written as ctrl+alt+shift+key.
    private const string ShortcutScript = """
        (() => {
            if (window.__amrKeys) return;
            window.__amrKeys = true;

            const send = m => { try { window.chrome.webview.postMessage(m); } catch (e) {} };

            const SET = new Set([
                'ctrl+t', 'ctrl+shift+t', 'ctrl+w', 'ctrl+l', 'ctrl+f', 'ctrl+d', 'ctrl+h',
                'ctrl+r', 'ctrl+shift+r', 'f5', 'ctrl+f5', 'f3', 'shift+f3', 'f6', 'alt+d',
                'ctrl+tab', 'ctrl+shift+tab', 'ctrl+pagedown', 'ctrl+pageup',
                'ctrl+plus', 'ctrl+shift+plus', 'ctrl+minus', 'ctrl+0',
                'alt+left', 'alt+right', 'alt+home',
                'ctrl+shift+b', 'ctrl+shift+q',
                'ctrl+n', 'ctrl+o', 'ctrl+s', 'ctrl+p', 'ctrl+j', 'ctrl+u',
                'f11', 'f12', 'ctrl+shift+i', 'ctrl+shift+j',
                'ctrl+1', 'ctrl+2', 'ctrl+3', 'ctrl+4', 'ctrl+5', 'ctrl+6', 'ctrl+7', 'ctrl+8', 'ctrl+9'
            ]);

            const norm = k => {
                if (k === '=' || k === '+') return 'plus';
                if (k === '-' || k === '_') return 'minus';
                if (k === 'ArrowLeft') return 'left';
                if (k === 'ArrowRight') return 'right';
                return k.toLowerCase();
            };

            window.addEventListener('keydown', e => {
                if (!e.key || e.isComposing) return;
                const combo = (e.ctrlKey ? 'ctrl+' : '') + (e.altKey ? 'alt+' : '') +
                              (e.shiftKey ? 'shift+' : '') + norm(e.key);
                if (SET.has(combo)) {
                    e.preventDefault();
                    e.stopPropagation();
                    send('amrkey:' + combo);
                }
            }, true);

            // A non-passive wheel listener makes every scroll wait for the page's main thread, so it is only
            // attached while Ctrl is held (that is the only time it is needed).
            const onWheel = e => {
                if (e.ctrlKey) {
                    e.preventDefault();
                    send(e.deltaY < 0 ? 'amrzoom:in' : 'amrzoom:out');
                }
            };
            let wheelOn = false;
            const setWheel = on => {
                if (on === wheelOn) return;
                wheelOn = on;
                if (on) window.addEventListener('wheel', onWheel, { passive: false, capture: true });
                else window.removeEventListener('wheel', onWheel, { capture: true });
            };
            window.addEventListener('keydown', e => { if (e.key === 'Control') setWheel(true); }, true);
            window.addEventListener('keyup', e => { if (e.key === 'Control') setWheel(false); }, true);
            window.addEventListener('blur', () => setWheel(false));
        })();
        """;

    private const string YouTubeShortsGuardScript = """
        (() => {
            // Only YouTube needs this; on every other site it would just burn CPU.
            if (!/(^|\.)youtube\.com$/i.test(location.hostname)) return;
            if (window.__amrShortsGuard) return;
            window.__amrShortsGuard = true;

            function isShorts(url) {
                try {
                    const u = new URL(url, location.href);
                    return (
                        /(^|\.)youtube\.com$/i.test(u.hostname) &&
                        /^\/shorts(?:\/|$)/i.test(u.pathname)
                    );
                } catch {
                    return false;
                }
            }

            const originalPushState = history.pushState;
            history.pushState = function (state, unused, url) {
                if (url != null && isShorts(url)) {
                    console.warn("[Kiosk] YouTube Shorts navigation blocked.");
                    return;
                }
                return originalPushState.apply(this, arguments);
            };

            const originalReplaceState = history.replaceState;
            history.replaceState = function (state, unused, url) {
                if (url != null && isShorts(url)) {
                    console.warn("[Kiosk] YouTube Shorts navigation blocked.");
                    return;
                }
                return originalReplaceState.apply(this, arguments);
            };

            document.addEventListener("click", event => {
                const anchor = event.composedPath()
                    .find(element => element instanceof HTMLAnchorElement);
                if (anchor && isShorts(anchor.href)) {
                    event.preventDefault();
                    event.stopImmediatePropagation();
                }
            }, true);

            // YouTube changes its markup often, so Shorts are hidden in three independent ways:
            // CSS rules, a sweep for Shorts links / Shorts-named elements, and a sweep for
            // shelves whose title is "Shorts".
            const STYLE_ID = "amr-shorts-style";
            const CSS = `
                a[href*="/shorts/"],
                a[href="/shorts"],
                ytd-reel-shelf-renderer,
                ytd-shorts,
                ytd-reel-video-renderer,
                ytd-reel-item-renderer,
                ytm-shorts-lockup-view-model,
                ytm-shorts-lockup-view-model-v2,
                shorts-lockup-view-model,
                [class*="shortsLockup" i],
                ytd-rich-shelf-renderer[is-shorts],
                grid-shelf-view-model:has(a[href*="/shorts/"]),
                grid-shelf-view-model:has(ytm-shorts-lockup-view-model),
                grid-shelf-view-model:has(ytm-shorts-lockup-view-model-v2),
                grid-shelf-view-model:has(shorts-lockup-view-model),
                ytd-rich-shelf-renderer:has(a[href*="/shorts/"]),
                ytd-shelf-renderer:has(ytd-reel-item-renderer),
                ytd-rich-section-renderer:has(a[href*="/shorts/"]),
                ytd-rich-section-renderer:has(ytd-reel-shelf-renderer),
                ytd-rich-item-renderer:has(a[href*="/shorts/"]),
                ytd-video-renderer:has(a[href*="/shorts/"]),
                ytd-compact-video-renderer:has(a[href*="/shorts/"]),
                ytd-grid-video-renderer:has(a[href*="/shorts/"]),
                yt-lockup-view-model:has(a[href*="/shorts/"]),
                ytd-guide-entry-renderer:has(a[href^="/shorts"]),
                ytd-mini-guide-entry-renderer:has(a[href^="/shorts"]),
                yt-tab-shape[tab-title="Shorts"] {
                    display: none !important;
                }
            `;

            const SHELVES = "grid-shelf-view-model,ytd-reel-shelf-renderer,ytd-rich-shelf-renderer,ytd-rich-section-renderer,ytd-shelf-renderer";
            const CARDS = "ytd-video-renderer,ytd-compact-video-renderer,ytd-grid-video-renderer,ytd-rich-item-renderer,yt-lockup-view-model,ytm-shorts-lockup-view-model,ytm-shorts-lockup-view-model-v2,shorts-lockup-view-model";

            function hide(el) {
                if (el) el.style.setProperty("display", "none", "important");
            }

            function installStyle() {
                if (document.getElementById(STYLE_ID)) return;
                const style = document.createElement("style");
                style.id = STYLE_ID;
                style.textContent = CSS;
                (document.head || document.documentElement).appendChild(style);
            }

            function sweep() {
                if (!document.documentElement) return;
                installStyle();

                document.querySelectorAll('a[href*="/shorts"]').forEach(a => {
                    hide(a.closest(SHELVES) || a.closest(CARDS));
                });

                document.querySelectorAll('ytm-shorts-lockup-view-model, ytm-shorts-lockup-view-model-v2, shorts-lockup-view-model, ytd-reel-item-renderer, [is-shorts], [class*="shortsLockup" i]').forEach(el => {
                    hide(el.closest(SHELVES) || el);
                });

                document.querySelectorAll("yt-section-header-view-model, ytd-shelf-renderer #title, ytd-rich-shelf-renderer #title, h2").forEach(h => {
                    const text = (h.textContent || "").replace(/\s+/g, " ").trim();
                    if (/^shorts$/i.test(text)) hide(h.closest(SHELVES));
                });
            }

            function start() {
                // At document-creation time the page may not have a root element yet.
                if (!document.documentElement) {
                    requestAnimationFrame(start);
                    return;
                }

                sweep();

                let pending = false;
                new MutationObserver(() => {
                    if (pending) return;
                    pending = true;
                    setTimeout(() => { pending = false; sweep(); }, 200);
                }).observe(document.documentElement, { childList: true, subtree: true });

                setInterval(sweep, 3000);   // safety net; the MutationObserver does the real work
            }

            start();
        })();
        """;

    // Hides links to blocked sections ("host/path" rules from BlockedDomains) and swallows clicks on them.
    // Real enforcement is UrlPolicy (navigation, SPA address changes, document requests); this is the UI layer.
    private const string BlockedPathsScript = """
        (() => {
            const RULES = __RULES__;
            if (!RULES.length || window.__amrPathGuard) return;

            const hostMatches = (host, d) => host === d || host.endsWith('.' + d);
            const here = location.hostname.toLowerCase().replace(/\.$/, '');
            const rules = RULES.filter(r => hostMatches(here, r.d));
            if (!rules.length) return;
            window.__amrPathGuard = true;

            function isBlocked(url) {
                try {
                    const u = new URL(url, location.href);
                    if (u.protocol !== 'https:' && u.protocol !== 'http:') return false;
                    const host = u.hostname.toLowerCase().replace(/\.$/, '');
                    const path = u.pathname.replace(/\/+$/, '').toLowerCase();
                    return RULES.some(r => hostMatches(host, r.d) &&
                        (path === r.p || path.startsWith(r.p + '/')));
                } catch (e) {
                    return false;
                }
            }

            document.addEventListener('click', event => {
                const anchor = event.composedPath().find(el => el instanceof HTMLAnchorElement);
                if (anchor && isBlocked(anchor.href)) {
                    event.preventDefault();
                    event.stopImmediatePropagation();
                }
            }, true);

            const CONTAINERS = [
                'ytd-guide-entry-renderer', 'ytd-mini-guide-entry-renderer', 'ytd-rich-item-renderer',
                'ytd-rich-shelf-renderer', 'ytd-rich-section-renderer', 'ytd-video-renderer',
                'ytd-compact-video-renderer', 'ytd-grid-video-renderer', 'yt-lockup-view-model',
                'grid-shelf-view-model'
            ];
            const selectors = [];
            for (const r of rules) {
                for (const link of ['a[href^="' + r.p + '"]', 'a[href*="' + r.d + r.p + '"]']) {
                    selectors.push(link);
                    for (const c of CONTAINERS) selectors.push(c + ':has(' + link + ')');
                }
            }

            function installStyle() {
                if (document.getElementById('amr-blocked-paths')) return;
                const style = document.createElement('style');
                style.id = 'amr-blocked-paths';
                style.textContent = selectors.join(',\n') + ' { display: none !important; }';
                (document.head || document.documentElement).appendChild(style);
            }

            function start() {
                if (!document.documentElement) { requestAnimationFrame(start); return; }
                installStyle();
                // SPA sites may replace <head>; make sure the rule survives.
                new MutationObserver(installStyle).observe(document.documentElement, { childList: true });
            }
            start();
        })();
        """;

    // On the YouTube home page keep only the logo and the search box.
    private const string YouTubeHomeMinimalScript = """
        (() => {
            const host = location.hostname.toLowerCase();
            if (host !== 'youtube.com' && !host.endsWith('.youtube.com')) return;
            if (window.__amrYtHome) return;
            window.__amrYtHome = true;

            const ATTR = 'data-amr-yt-home';
            const css = `
                html[${ATTR}] ytd-browse,
                html[${ATTR}] ytd-mini-guide-renderer,
                html[${ATTR}] tp-yt-app-drawer,
                html[${ATTR}] ytd-masthead #guide-button,
                html[${ATTR}] ytd-masthead #end,
                html[${ATTR}] #chips-wrapper,
                html[${ATTR}] ytd-feed-filter-chip-bar-renderer {
                    display: none !important;
                }
                html[${ATTR}] ytd-page-manager { margin-left: 0 !important; }
            `;

            function install() {
                if (document.getElementById('amr-yt-home-style')) return;
                const style = document.createElement('style');
                style.id = 'amr-yt-home-style';
                style.textContent = css;
                (document.head || document.documentElement).appendChild(style);
            }

            function update() {
                install();
                const isHome = location.pathname === '/' || location.pathname === '';
                document.documentElement.toggleAttribute(ATTR, isHome);
            }

            update();
            window.addEventListener('yt-navigate-start', update);
            window.addEventListener('yt-navigate-finish', update);
            window.addEventListener('popstate', update);
            setInterval(update, 2000);
        })();
        """;

    public MainWindow()
    {
        InitializeComponent();
        // Windows sign-out / shutdown must never be blocked by the browser's close protection.
        Application.Current.SessionEnding += (_, _) => _allowClose = true;
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _settings = _settingsService.Load();
            _policy = new UrlPolicy(_settings);
            _sync = new SyncService(_settings);
            ThemeService.Apply(_settings.Theme);

            TabStrip.ItemsSource = _tabs;

            foreach (var bookmark in _bookmarksService.Load())
                _bookmarks.Add(bookmark);
            BookmarksBar.ItemsSource = _bookmarks;
            _bookmarks.CollectionChanged += (_, _) => UpdateBookmarksBarVisibility();

            _bookmarksBarEnabled = _settings.ShowBookmarksBar;
            MenuBookmarksBar.IsChecked = _bookmarksBarEnabled;
            UpdateBookmarksBarVisibility();

            // Mandatory update check: when a newer release is published, it is installed
            // automatically before the browser is allowed to start.
            if (await CheckForUpdatesAndApplyAsync())
                return;

            // First run on a new computer: the admin PIN must be created before anything else.
            if (!EnsureAdminPin())
            {
                _allowClose = true;
                Close();
                return;
            }

            if (!_settings.ShowAddressBar)
                OmniBorder.Visibility = Visibility.Collapsed;

            ApplyKioskWindowMode();

            var userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KioskBrowser", "WebView2");
            Directory.CreateDirectory(userData);

            CoreWebView2EnvironmentOptions? environmentOptions = null;
            if (_settings.AllowHttp || (_settings.ExtensionsEnabled && ExtensionService.ApiAvailable))
            {
                environmentOptions = new CoreWebView2EnvironmentOptions();
                // Edge silently upgrades http:// to https:// and shows a warning page when that fails;
                // with AllowHttp on, switch that off so http-only sites open normally.
                // Extra browser arguments can clash with the extensions feature flags, so with extensions on
                // we skip them (typed addresses still fall back from https to http).
                if (_settings.AllowHttp && !(_settings.ExtensionsEnabled && ExtensionService.ApiAvailable))
                    environmentOptions.AdditionalBrowserArguments =
                        "--disable-features=HttpsUpgrades,HttpsFirstBalancedModeAutoEnable,HttpsFirstModeV2";
                if (_settings.ExtensionsEnabled && ExtensionService.ApiAvailable)
                    ExtensionService.EnableInOptions(environmentOptions);
            }

            await Task.Run(WebViewCleanup.KillOrphansBeforeStart);

            _environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: userData,
                options: environmentOptions);

            ExtensionService.RuntimeVersion = _environment.BrowserVersionString;
            _sync.LoadCache();   // last known server rules, applied before the first page loads
            _ready = true;
            SystemTray.Visibility = _settings.ShowSystemTray ? Visibility.Visible : Visibility.Collapsed;

            if (_settings.RememberLogins)
            {
                // Keep "session" cookies alive between runs so users stay signed in.
                _cookieTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
                _cookieTimer.Tick += async (_, _) => await PersistSessionCookiesAsync();
                _cookieTimer.Start();
            }

            await CreateTabAsync(HomeAddress);
            StartSync();
            _ = RefreshExtensionsButtonAsync();
        }
        catch (Exception ex)
        {
            SetStatus("خطأ في بدء المتصفح");
            Program.RequestedExitCode = 1;   // lets the supervisor try again
            Msg.Show(
                "تعذر تشغيل المتصفح أو قراءة الإعدادات.\n\n" + ex.Message,
                "Kiosk Browser", MessageBoxButton.OK, MessageBoxImage.Error);
            _allowClose = true;
            Close();
        }
    }

    private void ApplyKioskWindowMode()
    {
        Topmost = _settings.AlwaysOnTop;
        if (!_settings.Fullscreen) return;

        // Kiosk mode: always maximized, no minimize / maximize / resize.
        WindowState = WindowState.Maximized;
        ResizeMode = ResizeMode.NoResize;
        MinimizeButton.Visibility = Visibility.Collapsed;
        MaximizeButton.Visibility = Visibility.Collapsed;
    }

    private async Task<bool> CheckForUpdatesAndApplyAsync()
    {
        if (_updateInProgress) return false;
        _updateInProgress = true;
        try
        {
            if (_updateService.IsPlaceholderRepository)
            {
                SetStatus("نظام التحديث جاهز؛ غيّر your-username في update-config.json بعد إنشاء مستودع GitHub.");
                return false;
            }

            SetStatus("جارٍ التحقق من التحديثات...");
            UpdateManifest? update;
            try
            {
                update = await _updateService.CheckAsync();
            }
            catch (HttpRequestException ex)
            {
                SetStatus("تعذر الاتصال بخادم التحديث؛ سيستمر التشغيل بالإصدار الحالي.");
                Debug.WriteLine("Update check failed: " + ex.Message);
                return false;
            }
            catch (TaskCanceledException ex)
            {
                SetStatus("انتهت مهلة التحقق من التحديثات؛ سيستمر التشغيل بالإصدار الحالي.");
                Debug.WriteLine("Update check timed out: " + ex.Message);
                return false;
            }

            if (update == null)
            {
                SetStatus(string.IsNullOrEmpty(_updateService.LastCheckInfo)
                    ? $"المتصفح محدث - الإصدار {_updateService.CurrentVersion}"
                    : _updateService.LastCheckInfo);
                return false;
            }

            // Standard kiosk user: the SYSTEM task installs the update, then starts the browser again.
            if (_updateService.TryStartSystemUpdate())
            {
                SetStatus($"جارٍ تثبيت التحديث {update.ParsedVersion}...");
                Program.RequestedExitCode = WatchdogService.ExitUpdateStarted;
                _allowClose = true;
                Close();
                return true;
            }

            SetStatus($"تم العثور على تحديث إجباري {update.ParsedVersion}؛ جارٍ التنزيل...");
            var packagePath = await _updateService.DownloadAndVerifyAsync(update);
            SetStatus("اكتمل التنزيل والتحقق؛ جارٍ تثبيت التحديث...");
            try
            {
                _updateService.StartInstaller(packagePath);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // No permission to write to the install folder and the administrator prompt was declined/unavailable
                // (typical for a standard kiosk user). Keep running the current version instead of locking the kiosk.
                SetStatus($"يوجد تحديث {update.ParsedVersion} لكن تثبيته يحتاج صلاحية مسؤول؛ يستمر التشغيل بالإصدار الحالي.");
                Debug.WriteLine("Update install not permitted: " + ex.Message);
                return false;
            }

            Program.RequestedExitCode = WatchdogService.ExitUpdateStarted;
            _allowClose = true;
            Close();
            return true;
        }
        finally
        {
            _updateInProgress = false;
        }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var started = await CheckForUpdatesAndApplyAsync();
            if (!started && !_updateInProgress)
                Msg.Show(_statusMessage, "تحديث KioskBrowser", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            SetStatus("فشل التحديث الإجباري");
            Program.RequestedExitCode = 1;
            Msg.Show(
                "تم العثور على تحديث ولكن تعذر تثبيته. لن يتم تشغيل النسخة القديمة من خلال فحص التحديث هذا.\n\n" + ex.Message,
                "تعذر تثبيت التحديث", MessageBoxButton.OK, MessageBoxImage.Error);
            _allowClose = true;
            Close();
        }
    }

    private async Task<BrowserTab?> CreateTabAsync(string? address, bool focusAddress = false)
    {
        if (_environment == null) return null;

        if (_tabs.Count >= _settings.MaxTabs)
        {
            SetStatus("وصلت إلى الحد الأقصى لعدد علامات التبويب.");
            return null;
        }

        var view = new WebView2();
        var tab = new BrowserTab(view);
        view.ZoomFactorChanged += (_, _) =>
        {
            if (tab == _active) UpdateZoomIndicator();
        };

        _tabs.Add(tab);
        ContentHost.Children.Insert(0, view);

        // Select (and therefore show) the tab before initialising WebView2,
        // because the control needs to be visible to create its window.
        TabStrip.SelectedItem = tab;

        try
        {
            await view.EnsureCoreWebView2Async(_environment);
            if (!_tabs.Contains(tab)) return null; // closed while starting

            await ConfigureTabAsync(tab);
        }
        catch (Exception ex)
        {
            CloseTab(tab, remember: false, reopenIfEmpty: false);
            SetStatus("تعذر إنشاء علامة تبويب: " + ex.Message);
            return null;
        }

        if (address != null)
            NavigateTab(tab, address);

        if (focusAddress && tab == _active)
            FocusAddressBar();

        return tab;
    }

    private void CloseTab(BrowserTab? tab, bool remember = true, bool reopenIfEmpty = true)
    {
        if (tab == null || !_tabs.Contains(tab)) return;

        var index = _tabs.IndexOf(tab);
        var wasActive = tab == _active;

        if (remember && !string.IsNullOrEmpty(tab.Url))
            _closedTabs.Push(tab.Url);

        _tabs.Remove(tab);
        ContentHost.Children.Remove(tab.Browser);
        try { tab.Browser.Dispose(); } catch { /* already gone */ }

        if (_tabs.Count == 0)
        {
            // A browser never stays without a tab.
            _active = null;
            if (reopenIfEmpty) _ = CreateTabAsync(HomeAddress);
            return;
        }

        if (wasActive)
            TabStrip.SelectedItem = _tabs[Math.Min(index, _tabs.Count - 1)];
    }

    private void CloseOtherTabs(BrowserTab keep)
    {
        foreach (var other in _tabs.Where(t => t != keep).ToList())
            CloseTab(other);
        TabStrip.SelectedItem = keep;
    }

    private async Task OpenNewTabAsync()
    {
        await CreateTabAsync(HomeAddress, focusAddress: true);
    }

    private async Task ReopenClosedTabAsync()
    {
        if (_closedTabs.Count == 0)
        {
            SetStatus("لا توجد علامات تبويب مغلقة لإعادة فتحها.");
            return;
        }

        await CreateTabAsync(_closedTabs.Pop());
    }

    private void SwitchTab(int delta)
    {
        if (_tabs.Count < 2 || _active == null) return;
        var index = (_tabs.IndexOf(_active) + delta + _tabs.Count) % _tabs.Count;
        TabStrip.SelectedItem = _tabs[index];
    }

    private void SelectTabNumber(int number)
    {
        if (_tabs.Count == 0) return;
        var index = number >= 9 ? _tabs.Count - 1 : Math.Min(number - 1, _tabs.Count - 1);
        TabStrip.SelectedItem = _tabs[index];
    }

    private void TabStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TabStrip.SelectedItem is BrowserTab tab)
            ActivateTab(tab);
    }

    private void TabStrip_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        // Middle-click closes a tab, like every browser.
        if (e.ChangedButton != MouseButton.Middle) return;
        if (e.OriginalSource is FrameworkElement { DataContext: BrowserTab tab })
        {
            CloseTab(tab);
            e.Handled = true;
        }
    }

    private void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BrowserTab tab)
            CloseTab(tab);
    }

    private static T? ContextTarget<T>(object sender) where T : class
    {
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: FrameworkElement target } })
            return target.DataContext as T;
        return null;
    }

    private void TabMenuReload_Click(object sender, RoutedEventArgs e) =>
        ContextTarget<BrowserTab>(sender)?.Core?.Reload();

    private void TabMenuDuplicate_Click(object sender, RoutedEventArgs e)
    {
        var tab = ContextTarget<BrowserTab>(sender);
        if (tab != null && !string.IsNullOrEmpty(tab.Url))
            _ = CreateTabAsync(tab.Url);
    }

    private void TabMenuClose_Click(object sender, RoutedEventArgs e) =>
        CloseTab(ContextTarget<BrowserTab>(sender));

    private void TabMenuCloseOthers_Click(object sender, RoutedEventArgs e)
    {
        var tab = ContextTarget<BrowserTab>(sender);
        if (tab != null) CloseOtherTabs(tab);
    }

    private void NewTab_Click(object sender, RoutedEventArgs e) => _ = OpenNewTabAsync();

    private void TabRegion_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Leave room for the "+" button so tabs shrink instead of pushing it away.
        TabStrip.MaxWidth = Math.Max(120, TabRegion.ActualWidth - 44);
    }

    private void ActivateTab(BrowserTab tab)
    {
        _active = tab;

        foreach (var t in _tabs)
            t.Browser.Visibility = (t == tab && !t.IsBlocked) ? Visibility.Visible : Visibility.Collapsed;

        BlockedOverlay.Visibility = tab.IsBlocked ? Visibility.Visible : Visibility.Collapsed;
        BlockedMessage.Text = tab.BlockedMessage ?? "";

        if (FindBar.Visibility == Visibility.Visible)
            CloseFindBar();

        _hoverText = "";
        RefreshStatus();
        UpdateAddressText(force: true);
        RefreshChrome();
        UpdateBookmarkStar();
        UpdateZoomIndicator();
        SetHtmlFullscreen(tab.Core?.ContainsFullScreenElement == true);

        if (tab.Core != null && !tab.IsBlocked && !string.IsNullOrEmpty(tab.Url))
            tab.Browser.Focus();
    }

    /// <summary>Refreshes everything in the toolbar that depends on the active tab.</summary>
    private void RefreshChrome()
    {
        var tab = _active;
        if (tab == null) return;

        BackButton.IsEnabled = tab.Core?.CanGoBack == true || tab.IsBlocked;
        ForwardButton.IsEnabled = tab.Core?.CanGoForward == true;

        LoadingBar.Visibility = tab.IsLoading ? Visibility.Visible : Visibility.Hidden;
        ReloadButton.Content = tab.IsLoading ? "\uE711" : "\uE72C";
        ReloadButton.ToolTip = tab.IsLoading ? "إيقاف التحميل" : "تحديث (Ctrl+R)";

        Title = string.IsNullOrWhiteSpace(tab.Title)
            ? "Kiosk Browser"
            : tab.Title + " - Kiosk Browser";
    }

    private async Task ConfigureTabAsync(BrowserTab tab)
    {
        var core = tab.Core!;
        var s = core.Settings;

        ApplyWebTheme(core);
        s.AreDevToolsEnabled = false;
        s.AreDefaultContextMenusEnabled = true;       // filtered in FilterContextMenu
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;               // zoom is driven by the host
        s.IsPasswordAutosaveEnabled = _settings.RememberLogins;
        s.IsGeneralAutofillEnabled = false;

        core.NavigationStarting += (_, e) => OnNavigationStarting(tab, e);
        core.NavigationCompleted += (_, e) => OnNavigationCompleted(tab, e);
        core.SourceChanged += (_, _) => OnSourceChanged(tab);
        core.DocumentTitleChanged += (_, _) => OnTitleChanged(tab);
        core.FaviconChanged += (_, _) => UpdateFavicon(tab);
        core.HistoryChanged += (_, _) =>
        {
            if (tab == _active) RefreshChrome();
        };
        core.StatusBarTextChanged += (_, _) =>
        {
            if (tab != _active) return;
            _hoverText = core.StatusBarText ?? "";
            RefreshStatus();
        };
        core.ContainsFullScreenElementChanged += (_, _) =>
        {
            if (tab == _active) SetHtmlFullscreen(core.ContainsFullScreenElement);
        };
        core.NewWindowRequested += (_, e) => OnNewWindowRequested(e);
        core.DownloadStarting += (_, e) => OnDownloadStarting(e);
        core.WebMessageReceived += (_, e) => OnWebMessage(tab, e);
        core.ContextMenuRequested += (_, e) => FilterContextMenu(e);

        core.PermissionRequested += (_, e) =>
        {
            e.State = CoreWebView2PermissionState.Deny;
        };

        core.LaunchingExternalUriScheme += (_, e) =>
        {
            if (!_settings.AllowExternalProtocols)
                e.Cancel = true;
        };

        core.ServerCertificateErrorDetected += (_, e) =>
        {
            if (!_settings.AllowInsecureCertificates)
                e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        };

        core.AddWebResourceRequestedFilter(
            "https://www.youtube.com/shorts/*",
            CoreWebView2WebResourceContext.All);

        // The built-in home page is answered locally; nothing is sent to the network.
        core.AddWebResourceRequestedFilter(
            "https://" + HomePageService.Host + "/*",
            CoreWebView2WebResourceContext.All);

        // Blocked sections of a site (e.g. youtube.com/playables): refuse the document request itself.
        var pathRules = _policy.PathRules().ToList();
        foreach (var rule in pathRules)
        {
            core.AddWebResourceRequestedFilter(
                $"https://*{rule.Domain}{rule.Path}*",
                CoreWebView2WebResourceContext.Document);
            core.AddWebResourceRequestedFilter(
                $"http://*{rule.Domain}{rule.Path}*",
                CoreWebView2WebResourceContext.Document);
        }

        core.WebResourceRequested += (_, e) =>
        {
            if (IsYouTubeShortsUrl(e.Request.Uri))
            {
                e.Response = core.Environment.CreateWebResourceResponse(
                    null, 403, "Shorts Blocked",
                    "Content-Type: text/plain");
                return;
            }

            if (pathRules.Count > 0 &&
                Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var guarded) &&
                !HomePageService.IsHomeUri(guarded) &&
                !_policy.IsAllowed(guarded, out var guardedReason))
            {
                e.Response = core.Environment.CreateWebResourceResponse(
                    null, 403, "Blocked",
                    "Content-Type: text/plain");
                return;
            }

            if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var requested) &&
                HomePageService.IsHomeUri(requested))
            {
                ServeHomePage(core, e, requested);
            }
        };

        // Registered before the first navigation of this tab.
        await core.AddScriptToExecuteOnDocumentCreatedAsync(ShortcutScript);
        if (_settings.HideYouTubeShorts)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(YouTubeShortsGuardScript);
        if (pathRules.Count > 0)
        {
            var rulesJson = JsonSerializer.Serialize(pathRules.Select(r => new { d = r.Domain, p = r.Path }));
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                BlockedPathsScript.Replace("__RULES__", rulesJson));
        }
        if (_settings.YouTubeHomeSearchOnly)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(YouTubeHomeMinimalScript);
    }

    private void OnNavigationStarting(BrowserTab tab, CoreWebView2NavigationStartingEventArgs e)
    {
        // The empty initial page of a new tab / popup is harmless.
        if (string.Equals(e.Uri, "about:blank", StringComparison.OrdinalIgnoreCase))
            return;

        // A click on a file in the home page: open it with a browser-initiated navigation
        // (web pages themselves are not allowed to navigate to file://).
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var homeUri) &&
            HomePageService.TryGetOpenPath(homeUri, out var openPath))
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(() => OpenLocalFile(tab, openPath)));
            return;
        }

        // A click on a file on the phone (MTP): copy it to the cache, then open the copy.
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var mtpUri) &&
            HomePageService.TryGetMtpOpen(mtpUri, out var mtpDevice, out var mtpPath))
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(() => OpenMtpFile(tab, mtpDevice, mtpPath)));
            return;
        }

        // Protected sites: ask for the site's own password first.
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var protectedUri))
        {
            var protectedSite = _protectedSitesService.Load()
                .FirstOrDefault(site => ProtectedSitesService.Matches(site, protectedUri));
            if (protectedSite != null)
            {
                var hostKey = protectedUri.IdnHost.ToLowerInvariant();
                if (!_authorizedProtectedHosts.Contains(hostKey))
                {
                    e.Cancel = true;
                    var requestedUrl = e.Uri;
                    if (!_protectedPromptActive)
                    {
                        _protectedPromptActive = true;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try
                            {
                                var prompt = new PasswordPromptWindow
                                {
                                    Owner = this,
                                    Title = "الموقع محمي",
                                    PromptText = $"أدخل الرقم السري لفتح {protectedSite.Name}"
                                };
                                if (prompt.ShowDialog() == true &&
                                    ProtectedSitesService.VerifyPassword(protectedSite, prompt.EnteredPassword))
                                {
                                    _authorizedProtectedHosts.Add(hostKey);
                                    if (_tabs.Contains(tab)) NavigateTab(tab, requestedUrl);
                                }
                                else if (_tabs.Contains(tab))
                                {
                                    ShowBlocked(tab, "هذا الموقع محمي. الرقم السري غير صحيح أو تم إلغاء العملية.", overLivePage: true);
                                }
                            }
                            finally
                            {
                                _protectedPromptActive = false;
                            }
                        }));
                    }
                    return;
                }
            }
        }

        // Block YouTube Shorts even when the link is typed directly.
        if (IsYouTubeShortsUrl(e.Uri))
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_tabs.Contains(tab)) NavigateTab(tab, "https://www.youtube.com/");
                SetStatus("تم حظر YouTube Shorts");
            }));
            return;
        }

        string reason = "";
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ||
            !_policy.IsAllowed(uri, out reason))
        {
            e.Cancel = true;
            var message = string.IsNullOrWhiteSpace(reason) ? "عنوان أو بروتوكول غير مسموح." : reason;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_tabs.Contains(tab)) ShowBlocked(tab, message, overLivePage: true);
            }));
            return;
        }

        SetBlocked(tab, null);
        tab.IsLoading = true;
        if (tab == _active)
        {
            RefreshChrome();
            SetStatus("جارٍ تحميل الصفحة...");
        }
    }

    private void OnNavigationCompleted(BrowserTab tab, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess)
        {
            tab.HttpFallbackUrl = null;
        }
        else if (tab.HttpFallbackUrl is { } fallbackUrl && tab.Core != null &&
                 e.WebErrorStatus is not CoreWebView2WebErrorStatus.OperationCanceled
                     and not CoreWebView2WebErrorStatus.HostNameNotResolved)
        {
            // https:// did not work (no TLS on that site): try plain http:// once.
            tab.HttpFallbackUrl = null;
            tab.Core.Navigate(fallbackUrl);
            return;
        }

        tab.IsLoading = false;

        if (e.IsSuccess)
        {
            if (_settings.KeepHistory &&
                Uri.TryCreate(tab.Url, UriKind.Absolute, out var page) &&
                !HomePageService.IsHomeUri(page))
            {
                RecordHistory(tab.Url, tab.Title);
            }

            if (tab == _active) SetStatus("تم تحميل الصفحة");
        }
        else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
        {
            if (tab == _active) SetStatus($"تعذر تحميل الصفحة: {e.WebErrorStatus}");
        }

        if (tab == _active)
        {
            RefreshChrome();
            UpdateZoomIndicator();
        }
    }

    private void OnSourceChanged(BrowserTab tab)
    {
        var core = tab.Core;
        if (core == null) return;

        var source = core.Source ?? "";
        if (source.Length == 0 || string.Equals(source, "about:blank", StringComparison.OrdinalIgnoreCase))
        {
            tab.Url = "";
            return;
        }

        tab.Url = source;

        if (IsYouTubeShortsUrl(source))
        {
            // Do not leave a dead-end "blocked" page over YouTube: step back, or go to YouTube's home page.
            core.Stop();
            SetStatus("تم حظر YouTube Shorts");
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_tabs.Contains(tab) || tab.Core == null) return;
                if (tab.Core.CanGoBack) tab.Core.GoBack();
                else NavigateTab(tab, "https://www.youtube.com/");
            }));
            return;
        }

        if (Uri.TryCreate(source, UriKind.Absolute, out var current) &&
            !_policy.IsAllowed(current, out var reason))
        {
            core.Stop();
            ShowBlocked(tab, reason);
            return;
        }

        // Single-page sites (YouTube, ...) change the address without a page load, so
        // NavigationCompleted never fires for them. Record every address change here;
        // the title is filled in by OnTitleChanged. Consecutive duplicates are ignored.
        if (_settings.KeepHistory && current != null && !HomePageService.IsHomeUri(current))
            RecordHistory(source, "");

        // Same-page navigation (Back/Forward on YouTube, ...) to an allowed address: drop a stale block page.
        if (tab.IsBlocked && !tab.DismissOnBack)
            SetBlocked(tab, null);

        if (tab == _active)
        {
            UpdateAddressText();
            UpdateBookmarkStar();
            RefreshChrome();
        }
    }

    private void ApplyWebTheme(CoreWebView2 core)
    {
        try
        {
            core.Profile.PreferredColorScheme = _settings.Theme switch
            {
                "Dark" => CoreWebView2PreferredColorScheme.Dark,
                "System" => CoreWebView2PreferredColorScheme.Auto,
                _ => CoreWebView2PreferredColorScheme.Light
            };
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Color scheme not applied: " + ex.Message);
        }
    }

    private void ApplyTheme()
    {
        ThemeService.Apply(_settings.Theme);
        foreach (var tab in _tabs)
            if (tab.Core != null) ApplyWebTheme(tab.Core);
    }

    private void RecordHistory(string url, string title)
    {
        _history.Record(url, title);
        _sync.EnqueueHistory(url, title);   // does nothing unless uploading is enabled in the settings
    }

    private void StartSync()
    {
        if (!_sync.IsConfigured) return;

        _ = SyncTickAsync();
        _syncTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(Compat.Clamp(_settings.SyncIntervalSeconds, 30, 3600))
        };
        _syncTimer.Tick += async (_, _) => await SyncTickAsync();
        _syncTimer.Start();
    }

    private async Task SyncTickAsync(bool showResult = false)
    {
        if (_syncRunning || !_sync.IsConfigured) return;
        _syncRunning = true;
        try
        {
            if (await _sync.RefreshRulesAsync())
                RecheckOpenTabs();
            await _sync.FlushAsync();
            if (showResult && !string.IsNullOrEmpty(_sync.LastMessage)) SetStatus(_sync.LastMessage);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Sync failed: " + ex.Message);
        }
        finally
        {
            _syncRunning = false;
        }
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        if (!_sync.IsConfigured)
        {
            Msg.Show("المزامنة غير مفعلة. ضع رابط SyncUrl في إعدادات المتصفح.", "المزامنة",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await SyncTickAsync(showResult: true);
    }

    private void BlockPageByTitle(BrowserTab tab, string keyword)
    {
        ShowBlocked(tab, $"تم حظر هذه الصفحة لأن عنوانها يحتوي على الكلمة المحظورة: {keyword}");
        // Replace (not add) the history entry with a blank page so scripts, video and audio stop
        // and "Back" still goes to the page before the blocked one.
        _ = tab.Core?.ExecuteScriptAsync("location.replace('about:blank')");
    }

    private void OnTitleChanged(BrowserTab tab)
    {
        if (tab.IsBlocked) return;

        var pageTitle = tab.Core?.DocumentTitle;
        if (!string.IsNullOrWhiteSpace(pageTitle) &&
            Uri.TryCreate(tab.Url, UriKind.Absolute, out var pageUri) &&
            (pageUri.Scheme == Uri.UriSchemeHttp || pageUri.Scheme == Uri.UriSchemeHttps) &&
            !HomePageService.IsHomeUri(pageUri) &&
            _policy.IsTitleBlocked(pageTitle, out var badWord))
        {
            BlockPageByTitle(tab, badWord);
            return;
        }

        var title = tab.Core?.DocumentTitle;
        if (string.IsNullOrWhiteSpace(title))
            title = Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? u.Host : "علامة تبويب جديدة";

        tab.Title = title!;
        if (_settings.KeepHistory) _history.UpdateTitle(tab.Url, tab.Title);
        _sync.UpdateQueuedTitle(tab.Url, tab.Title);
        if (tab == _active) RefreshChrome();
    }

    private async void UpdateFavicon(BrowserTab tab)
    {
        try
        {
            var core = tab.Core;
            if (core == null) return;

            if (string.IsNullOrEmpty(core.FaviconUri))
            {
                tab.Favicon = null;
                return;
            }

            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream == null) return;

            var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            memory.Position = 0;

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = memory;
            bitmap.EndInit();
            bitmap.Freeze();
            tab.Favicon = bitmap;
        }
        catch
        {
            // A missing favicon must never break the tab.
        }
    }

    private async void OnNewWindowRequested(CoreWebView2NewWindowRequestedEventArgs e)
    {
        var isBlank = string.Equals(e.Uri, "about:blank", StringComparison.OrdinalIgnoreCase);

        if (!isBlank)
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) ||
                !_policy.IsAllowed(target, out _))
            {
                e.Handled = true;
                SetStatus("تم منع فتح نافذة جديدة لهذا العنوان.");
                return;
            }
        }

        // Links the user clicked open in a new tab; scripts popping windows follow AllowPopups.
        if (!e.IsUserInitiated && !_settings.AllowPopups)
        {
            e.Handled = true;
            SetStatus("تم منع نافذة منبثقة.");
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            var newTab = await CreateTabAsync(null);
            if (newTab?.Core != null)
                e.NewWindow = newTab.Core;
            e.Handled = true;
        }
        catch
        {
            e.Handled = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void OnDownloadStarting(CoreWebView2DownloadStartingEventArgs e)
    {
        if (!_settings.AllowDownloads)
        {
            e.Cancel = true;
            SetStatus("التنزيلات معطلة بواسطة المسؤول");
            return;
        }

        var operation = e.DownloadOperation;
        var fileName = Path.GetFileName(e.ResultFilePath);
        SetStatus("جارٍ التنزيل: " + fileName);

        operation.StateChanged += (_, _) =>
        {
            if (operation.State == CoreWebView2DownloadState.Completed)
                SetStatus("اكتمل التنزيل: " + fileName);
            else if (operation.State == CoreWebView2DownloadState.Interrupted)
                SetStatus("فشل التنزيل: " + fileName);
        };
    }

    private void OnWebMessage(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? message;
        try { message = e.TryGetWebMessageAsString(); }
        catch { return; }

        if (tab != _active || message == null) return;

        if (message.StartsWith("amrkey:", StringComparison.Ordinal))
        {
            var combo = message.Substring(7);
            Dispatcher.BeginInvoke(new Action(() => RunShortcut(combo)));
        }
        else if (message == "amrzoom:in")
        {
            ChangeZoom(+1);
        }
        else if (message == "amrzoom:out")
        {
            ChangeZoom(-1);
        }
    }

    private static void FilterContextMenu(CoreWebView2ContextMenuRequestedEventArgs e)
    {
        // Keep the useful items (copy / paste / back / reload ...) and drop
        // everything that could leave the kiosk (save, print, share, inspect...).
        var items = e.MenuItems;

        for (var i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            if (item.Kind != CoreWebView2ContextMenuItemKind.Separator &&
                !AllowedContextItems.Contains(item.Name))
            {
                items.RemoveAt(i);
            }
        }

        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].Kind == CoreWebView2ContextMenuItemKind.Separator &&
                (i == 0 || i == items.Count - 1 || items[i - 1].Kind == CoreWebView2ContextMenuItemKind.Separator))
            {
                items.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// WebView2 keeps cookies that have an expiry date, but throws away "session"
    /// cookies (many sites use them for the login) when the browser closes.
    /// This turns them into 30-day cookies so the user stays signed in.
    /// </summary>
    private async Task PersistSessionCookiesAsync()
    {
        if (!_settings.RememberLogins) return;

        var core = _tabs.Select(t => t.Core).FirstOrDefault(c => c != null);
        if (core == null) return;

        try
        {
            var manager = core.CookieManager;
            var cookies = await manager.GetCookiesAsync(null);
            var expires = DateTime.UtcNow.AddDays(30);

            foreach (var cookie in cookies)
            {
                if (!cookie.IsSession) continue;

                var copy = manager.CreateCookie(cookie.Name, cookie.Value, cookie.Domain, cookie.Path);
                copy.Expires = expires;
                copy.IsHttpOnly = cookie.IsHttpOnly;
                copy.IsSecure = cookie.IsSecure;
                copy.SameSite = cookie.SameSite;
                manager.AddOrUpdateCookie(copy);
            }
        }
        catch
        {
            // Staying signed in is a convenience; never break the browser for it.
        }
    }

    private async Task FlushCookiesThenCloseAsync()
    {
        await Task.WhenAny(PersistSessionCookiesAsync(), Task.Delay(3000));
        Close();
    }

    private void ServeHomePage(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e, Uri requested)
    {
        if (!requested.AbsolutePath.Equals("/", StringComparison.Ordinal))
        {
            e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain");
            return;
        }

        if (HomePageService.IsMtpRequest(requested))
        {
            // Talking to a phone can be slow: render off the UI thread and answer later.
            var deferral = e.GetDeferral();
            var settings = _settings;
            var bookmarks = _bookmarks.ToList();
            Task.Run(() =>
            {
                string page;
                try { page = HomePageService.Render(settings, requested, bookmarks); }
                catch (Exception ex)
                {
                    page = "<meta charset=\"utf-8\"><body dir=\"rtl\" style=\"font-family:Segoe UI\"><p>تعذر قراءة الهاتف: " +
                           System.Net.WebUtility.HtmlEncode(ex.Message) + "</p></body>";
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        e.Response = core.Environment.CreateWebResourceResponse(
                            new MemoryStream(Encoding.UTF8.GetBytes(page)), 200, "OK",
                            "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
                    }
                    catch
                    {
                        // The tab was closed while waiting.
                    }
                    finally { deferral.Complete(); }
                }));
            });
            return;
        }

        string html;
        try
        {
            html = HomePageService.Render(_settings, requested, _bookmarks.ToList());
        }
        catch (Exception ex)
        {
            html = "<meta charset=\"utf-8\"><body dir=\"rtl\" style=\"font-family:Segoe UI\"><p>تعذر عرض الصفحة الرئيسية: " +
                   System.Net.WebUtility.HtmlEncode(ex.Message) + "</p></body>";
        }

        var stream = new MemoryStream(Encoding.UTF8.GetBytes(html));
        e.Response = core.Environment.CreateWebResourceResponse(
            stream, 200, "OK",
            "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
    }

    private async void OpenMtpFile(BrowserTab tab, string deviceId, string path)
    {
        if (!_tabs.Contains(tab) || tab.Core == null) return;

        if (!_settings.ShowLocalFiles || !_settings.ShowMtpDevices)
        {
            Msg.Show("عرض ملفات الهاتف معطل بواسطة المسؤول.", "تعذر فتح الملف", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!HomePageService.IsExtensionAllowed(_settings, path))
        {
            Msg.Show("هذا النوع من الملفات لا يمكن فتحه داخل المتصفح.", "تعذر فتح الملف", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string local;
        var previousCursor = Mouse.OverrideCursor;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            local = await Task.Run(() => MtpService.Download(deviceId, path));
        }
        catch (Exception ex)
        {
            Msg.Show("تعذر نسخ الملف من الهاتف: " + ex.Message, "الهاتف", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = previousCursor;
        }

        OpenLocalFile(tab, local);
    }

    private void OpenLocalFile(BrowserTab tab, string path)
    {
        if (!_tabs.Contains(tab) || tab.Core == null) return;

        try
        {
            var uri = new Uri(Path.GetFullPath(path));
            if (!_policy.IsAllowed(uri, out var reason))
            {
                Msg.Show(reason, "تعذر فتح الملف", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            tab.Core.Navigate(uri.AbsoluteUri);
        }
        catch (Exception ex)
        {
            Msg.Show("تعذر فتح الملف: " + ex.Message, "تعذر فتح الملف", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static bool IsYouTubeShortsUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        var host = uri.Host.ToLowerInvariant();
        var isYouTube = host == "youtube.com" || host.EndsWith(".youtube.com", StringComparison.Ordinal);
        if (!isYouTube)
            return false;

        var path = uri.AbsolutePath.TrimEnd('/');
        return path.Equals("/shorts", StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith("/shorts/", StringComparison.OrdinalIgnoreCase);
    }

    private void NavigateTab(BrowserTab? tab, string address)
    {
        if (!_ready || tab?.Core == null) return;

        if (!_policy.TryNormalizeAddress(address, out var uri, out var error) || uri is null)
        {
            ShowBlocked(tab, error, overLivePage: true);
            return;
        }

        SetBlocked(tab, null);

        // Typed "example.com" gets https:// first; if that fails and HTTP is allowed, retry with http://.
        tab.HttpFallbackUrl = null;
        if (_settings.AllowHttp && uri.Scheme == Uri.UriSchemeHttps &&
            !address.Contains("://", StringComparison.Ordinal) &&
            !address.Contains(' ') && address.Contains('.') &&
            !uri.Host.Equals("www.google.com", StringComparison.OrdinalIgnoreCase))
        {
            var fallback = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttp, Port = -1 }.Uri;
            if (_policy.IsAllowed(fallback, out var fallbackReason))
                tab.HttpFallbackUrl = fallback.AbsoluteUri;
        }

        tab.Core.Navigate(uri.AbsoluteUri);
    }

    private void SetBlocked(BrowserTab tab, string? message)
    {
        tab.BlockedMessage = message;
        if (message == null) tab.DismissOnBack = false;
        if (tab != _active) return;

        BlockedMessage.Text = message ?? "";
        BlockedOverlay.Visibility = tab.IsBlocked ? Visibility.Visible : Visibility.Collapsed;
        tab.Browser.Visibility = tab.IsBlocked ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowBlocked(BrowserTab tab, string message, bool overLivePage = false)
    {
        tab.IsLoading = false;
        SetBlocked(tab, message);
        tab.DismissOnBack = overLivePage;
        tab.Title = "تم حظر الموقع";

        if (tab == _active)
        {
            SetStatus("تم منع التنقل");
            RefreshChrome();
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        var tab = _active;
        if (tab?.Core == null) return;

        // The block page covers a page that is still loaded: Back simply removes it.
        if (tab.IsBlocked && tab.DismissOnBack)
        {
            SetBlocked(tab, null);
            UpdateAddressText();
            RefreshChrome();
            return;
        }

        if (tab.Core.CanGoBack)
            tab.Core.GoBack();
        else if (tab.IsBlocked)
            NavigateTab(tab, HomeAddress);
    }

    private void Back_RightClick(object sender, MouseButtonEventArgs e) { e.Handled = true; _ = ShowHistoryMenuAsync(BackButton, back: true); }

    private void Forward_RightClick(object sender, MouseButtonEventArgs e) { e.Handled = true; _ = ShowHistoryMenuAsync(ForwardButton, back: false); }

    /// <summary>Right-click on Back/Forward: list of the tab's session history (like Chrome).</summary>
    private async Task ShowHistoryMenuAsync(Button anchor, bool back)
    {
        var tab = _active;
        if (tab?.Core == null) return;

        try
        {
            var json = await tab.Core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
            using var doc = JsonDocument.Parse(json);
            var current = doc.RootElement.GetProperty("currentIndex").GetInt32();
            var entries = doc.RootElement.GetProperty("entries");

            var menu = new ContextMenu { FlowDirection = FlowDirection.LeftToRight, PlacementTarget = anchor, Placement = PlacementMode.Bottom };
            var indexes = back
                ? Enumerable.Range(0, Math.Max(current, 0)).Reverse()
                : Enumerable.Range(current + 1, Math.Max(entries.GetArrayLength() - current - 1, 0));

            foreach (var i in indexes.Take(15))
            {
                var entry = entries[i];
                var url = entry.GetProperty("url").GetString() ?? "";
                var title = entry.TryGetProperty("title", out var t) ? t.GetString() : null;
                if (HomePageService.IsHomeUrl(url) && string.IsNullOrWhiteSpace(title)) title = "الصفحة الرئيسية";
                var text = string.IsNullOrWhiteSpace(title) ? url : title;
                if (text.Length > 60) text = text[..60] + "…";

                var item = new MenuItem { Header = text, ToolTip = url };
                var entryId = entry.GetProperty("id").GetInt32();
                var targetTab = tab;
                item.Click += async (_, _) =>
                {
                    try
                    {
                        SetBlocked(targetTab, null);
                        if (targetTab.Core != null)
                            await targetTab.Core.CallDevToolsProtocolMethodAsync(
                                "Page.navigateToHistoryEntry", "{\"entryId\":" + entryId + "}");
                    }
                    catch (Exception ex) { Debug.WriteLine("History jump failed: " + ex.Message); }
                };
                menu.Items.Add(item);
            }

            if (menu.Items.Count > 0) menu.IsOpen = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("History menu failed: " + ex.Message);
        }
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (_active?.Core is { CanGoForward: true } core)
            core.GoForward();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        var tab = _active;
        if (tab?.Core == null) return;

        if (tab.IsLoading) tab.Core.Stop();
        else tab.Core.Reload();
    }

    private void Home_Click(object sender, RoutedEventArgs e) => NavigateTab(_active, HomeAddress);

    private void FocusAddressBar()
    {
        if (!_settings.ShowAddressBar) return;
        AddressBox.Focus();
        Keyboard.Focus(AddressBox);
        AddressBox.SelectAll();
    }

    private void UpdateAddressText(bool force = false)
    {
        if (_active == null) return;
        if (!force && AddressBox.IsKeyboardFocusWithin) return;

        _suppressSuggest = true;
        AddressBox.Text = HomePageService.IsHomeUrl(_active.Url) ? "" : _active.Url;
        _suppressSuggest = false;

        UpdateSecurityGlyph(_active.Url);
    }

    private void UpdateSecurityGlyph(string url)
    {
        if (HomePageService.IsHomeUrl(url))
        {
            SecurityIcon.Text = "\uE721";
            SecurityIcon.Foreground = StarOffBrush;
            SecurityIcon.ToolTip = null;
        }
        else if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            SecurityIcon.Text = "\uE72E";
            SecurityIcon.Foreground = StarOffBrush;
            SecurityIcon.ToolTip = "اتصال آمن";
        }
        else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            SecurityIcon.Text = "\uE7BA";
            SecurityIcon.Foreground = WarnBrush;
            SecurityIcon.ToolTip = "الاتصال غير آمن";
        }
        else
        {
            SecurityIcon.Text = "\uE721";
            SecurityIcon.Foreground = StarOffBrush;
            SecurityIcon.ToolTip = null;
        }
    }

    private void AddressBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // First click selects the whole address, like Chrome.
        if (!AddressBox.IsKeyboardFocusWithin)
        {
            AddressBox.Focus();
            AddressBox.SelectAll();
            e.Handled = true;
        }
    }

    private void AddressBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSuggest || !AddressBox.IsKeyboardFocusWithin) return;
        _typedText = AddressBox.Text;
        UpdateSuggestions();
    }

    private void AddressBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        CloseSuggestions();
        UpdateAddressText(force: true);
    }

    private void AddressBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                if (SuggestPopup.IsOpen) { MoveSuggestion(+1); e.Handled = true; }
                break;

            case Key.Up:
                if (SuggestPopup.IsOpen) { MoveSuggestion(-1); e.Handled = true; }
                break;

            case Key.Enter:
                CommitAddress();
                e.Handled = true;
                break;

            case Key.Escape:
                if (SuggestPopup.IsOpen)
                {
                    CloseSuggestions();
                    _suppressSuggest = true;
                    AddressBox.Text = _typedText;
                    _suppressSuggest = false;
                }
                else
                {
                    UpdateAddressText(force: true);
                    AddressBox.SelectAll();
                }
                e.Handled = true;
                break;
        }
    }

    private void CommitAddress()
    {
        var tab = _active;
        var target = AddressBox.Text;

        if (SuggestPopup.IsOpen && SuggestList.SelectedItem is Suggestion selected)
            target = selected.Target;

        CloseSuggestions();
        if (tab == null) return;

        NavigateTab(tab, target);
        if (tab.Core != null) tab.Browser.Focus();
    }

    private void UpdateSuggestions()
    {
        var query = AddressBox.Text.Trim();
        if (query.Length == 0)
        {
            CloseSuggestions();
            return;
        }

        var list = new List<Suggestion>
        {
            new() { Glyph = "\uE721", Title = query, Detail = "بحث في Google", Target = query }
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var b in _bookmarks)
        {
            if (list.Count >= 8) break;
            if (Matches(query, b.Title, b.Url) && seen.Add(b.Url))
                list.Add(new Suggestion { Glyph = "\uE734", Title = b.Title, Detail = b.Url, Target = b.Url });
        }

        foreach (var h in _history.Entries.OrderByDescending(x => x.VisitedAt))
        {
            if (list.Count >= 8) break;
            if (Matches(query, h.Title, h.Url) && seen.Add(h.Url))
                list.Add(new Suggestion { Glyph = "\uE81C", Title = h.DisplayTitle, Detail = h.Url, Target = h.Url });
        }

        SuggestList.ItemsSource = list;
        SuggestList.SelectedIndex = -1;
        SuggestPopup.IsOpen = true;
    }

    private static bool Matches(string query, string title, string url) =>
        (title ?? "").Contains(query, StringComparison.OrdinalIgnoreCase) ||
        (url ?? "").Contains(query, StringComparison.OrdinalIgnoreCase);

    private void MoveSuggestion(int delta)
    {
        var count = SuggestList.Items.Count;
        if (count == 0) return;

        var index = Compat.Clamp(SuggestList.SelectedIndex + delta, -1, count - 1);
        SuggestList.SelectedIndex = index;

        _suppressSuggest = true;
        AddressBox.Text = index >= 0 && SuggestList.SelectedItem is Suggestion s ? s.Target : _typedText;
        AddressBox.CaretIndex = AddressBox.Text.Length;
        _suppressSuggest = false;
    }

    private void CloseSuggestions()
    {
        SuggestPopup.IsOpen = false;
        SuggestList.ItemsSource = null;
    }

    private void SuggestList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(SuggestList, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (item?.DataContext is not Suggestion suggestion) return;

        e.Handled = true;
        var tab = _active;
        CloseSuggestions();
        if (tab == null) return;

        NavigateTab(tab, suggestion.Target);
        if (tab.Core != null) tab.Browser.Focus();
    }

    private void Star_Click(object sender, RoutedEventArgs e) => ToggleBookmark();

    private void ToggleBookmark()
    {
        var tab = _active;
        if (tab == null || !Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            HomePageService.IsHomeUri(uri))
        {
            SetStatus("لا يمكن إضافة هذه الصفحة إلى العلامات المرجعية.");
            return;
        }

        var existing = _bookmarks.FirstOrDefault(b => string.Equals(b.Url, tab.Url, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            _bookmarks.Remove(existing);
            SetStatus("تمت إزالة العلامة المرجعية.");
        }
        else
        {
            var title = string.IsNullOrWhiteSpace(tab.Title) ? uri.Host : tab.Title;
            _bookmarks.Add(new Bookmark { Title = title, Url = tab.Url });
            SetStatus("تمت إضافة العلامة المرجعية.");
        }

        _bookmarksService.Save(_bookmarks);
        UpdateBookmarkStar();
    }

    private void UpdateBookmarkStar()
    {
        var url = _active?.Url ?? "";
        var marked = url.Length > 0 &&
                     _bookmarks.Any(b => string.Equals(b.Url, url, StringComparison.OrdinalIgnoreCase));

        StarButton.Content = marked ? "\uE735" : "\uE734";
        StarButton.Foreground = marked ? StarOnBrush : StarOffBrush;
        StarButton.ToolTip = marked ? "إزالة من العلامات المرجعية (Ctrl+D)" : "إضافة إلى العلامات المرجعية (Ctrl+D)";
        MenuBookmark.Header = marked ? "إزالة الصفحة من العلامات المرجعية" : "إضافة الصفحة إلى العلامات المرجعية";
    }

    private void UpdateBookmarksBarVisibility()
    {
        BookmarksBarHost.Visibility = _bookmarksBarEnabled && _bookmarks.Count > 0 && !_htmlFullscreen
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void Bookmark_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Bookmark bookmark)
            NavigateTab(_active, bookmark.Url);
    }

    private void BookmarkOpenNewTab_Click(object sender, RoutedEventArgs e)
    {
        var bookmark = ContextTarget<Bookmark>(sender);
        if (bookmark != null) _ = CreateTabAsync(bookmark.Url);
    }

    private void BookmarkDelete_Click(object sender, RoutedEventArgs e)
    {
        var bookmark = ContextTarget<Bookmark>(sender);
        if (bookmark == null) return;

        _bookmarks.Remove(bookmark);
        _bookmarksService.Save(_bookmarks);
        UpdateBookmarkStar();
    }

    private void ShowHistory()
    {
        var window = new HistoryWindow(
            _history,
            url => { _ = CreateTabAsync(url); },
            owner => VerifyAdminInteractive(owner, "أدخل رقم المسؤول لمسح السجل"))
        {
            Owner = this
        };
        window.ShowDialog();
    }

    private void ShowFindBar()
    {
        if (_active?.Core == null || _active.IsBlocked) return;

        FindBar.Visibility = Visibility.Visible;
        FindBox.Focus();
        Keyboard.Focus(FindBox);
        FindBox.SelectAll();
    }

    private void CloseFindBar()
    {
        FindBar.Visibility = Visibility.Collapsed;
        FindStatus.Text = "";

        var core = _active?.Core;
        if (core != null)
        {
            _ = core.ExecuteScriptAsync("window.getSelection().removeAllRanges()");
            _active!.Browser.Focus();
        }
    }

    private async void RunFind(bool backwards)
    {
        var core = _active?.Core;
        if (core == null) return;

        var text = FindBox.Text;
        if (text.Length == 0)
        {
            FindStatus.Text = "";
            await core.ExecuteScriptAsync("window.getSelection().removeAllRanges()");
            return;
        }

        var script = $"window.find({JsonSerializer.Serialize(text)}, false, {(backwards ? "true" : "false")}, true, false, false, false)";
        var result = await core.ExecuteScriptAsync(script);
        FindStatus.Text = result == "true" ? "" : "لا توجد نتائج";
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (FindBar.Visibility == Visibility.Visible) RunFind(false);
    }

    private void FindBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            RunFind(Keyboard.Modifiers == ModifierKeys.Shift);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFindBar();
            e.Handled = true;
        }
    }

    private void FindPrev_Click(object sender, RoutedEventArgs e) => RunFind(true);
    private void FindNext_Click(object sender, RoutedEventArgs e) => RunFind(false);
    private void FindClose_Click(object sender, RoutedEventArgs e) => CloseFindBar();

    private void ChangeZoom(int direction)
    {
        var tab = _active;
        if (tab?.Core == null) return;

        var current = tab.Browser.ZoomFactor;
        double next = 1.0;

        if (direction > 0)
            next = Compat.FirstOrFallback(ZoomSteps, z => z > current + 0.001, ZoomSteps[^1]);
        else if (direction < 0)
            next = Compat.LastOrFallback(ZoomSteps, z => z < current - 0.001, ZoomSteps[0]);

        tab.Browser.ZoomFactor = next;
        UpdateZoomIndicator();
    }

    private void UpdateZoomIndicator()
    {
        var zoom = _active?.Core != null ? _active.Browser.ZoomFactor : 1.0;
        var changed = Math.Abs(zoom - 1.0) > 0.001;

        ZoomText.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
        ZoomText.Text = $"التكبير: {Math.Round(zoom * 100)}%";
    }

    private void ZoomText_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => ChangeZoom(0);

    private void SetHtmlFullscreen(bool on)
    {
        if (_htmlFullscreen == on) return;
        _htmlFullscreen = on;

        var visibility = on ? Visibility.Collapsed : Visibility.Visible;
        TitleBar.Visibility = visibility;
        ToolbarHost.Visibility = visibility;
        StatusBarHost.Visibility = visibility;

        if (on)
        {
            CloseFindBar();
            LoadingBar.Visibility = Visibility.Collapsed;
            _stateBeforeHtmlFullscreen = WindowState;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = _stateBeforeHtmlFullscreen;
            RefreshChrome();
        }

        UpdateBookmarksBarVisibility();
    }

    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        UpdateBookmarkStar();
        MainMenu.PlacementTarget = MenuButton;
        MainMenu.Placement = PlacementMode.Bottom;
        MainMenu.IsOpen = true;
    }

    private void MenuNewTab_Click(object sender, RoutedEventArgs e) => _ = OpenNewTabAsync();
    private void MenuReopenTab_Click(object sender, RoutedEventArgs e) => _ = ReopenClosedTabAsync();
    private void MenuHistory_Click(object sender, RoutedEventArgs e) => ShowHistory();
    private void MenuBookmark_Click(object sender, RoutedEventArgs e) => ToggleBookmark();
    private void MenuZoomIn_Click(object sender, RoutedEventArgs e) => ChangeZoom(+1);
    private void MenuZoomOut_Click(object sender, RoutedEventArgs e) => ChangeZoom(-1);
    private void MenuZoomReset_Click(object sender, RoutedEventArgs e) => ChangeZoom(0);
    private void MenuFind_Click(object sender, RoutedEventArgs e) => ShowFindBar();

    private void MenuBookmarksBar_Click(object sender, RoutedEventArgs e)
    {
        _bookmarksBarEnabled = MenuBookmarksBar.IsChecked;
        UpdateBookmarksBarVisibility();
    }

    private void ToggleBookmarksBar()
    {
        _bookmarksBarEnabled = !_bookmarksBarEnabled;
        MenuBookmarksBar.IsChecked = _bookmarksBarEnabled;
        UpdateBookmarksBarVisibility();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        var combo = BuildCombo(e);
        if (combo != null && RunShortcut(combo))
            e.Handled = true;
    }

    private static string? BuildCombo(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var name = KeyName(key);
        if (name == null) return null;

        var modifiers = Keyboard.Modifiers;
        return ((modifiers & ModifierKeys.Control) != 0 ? "ctrl+" : "") +
               ((modifiers & ModifierKeys.Alt) != 0 ? "alt+" : "") +
               ((modifiers & ModifierKeys.Shift) != 0 ? "shift+" : "") +
               name;
    }

    private static string? KeyName(Key key)
    {
        if (key >= Key.A && key <= Key.Z) return key.ToString().ToLowerInvariant();
        if (key >= Key.D0 && key <= Key.D9) return ((int)key - (int)Key.D0).ToString();
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return ((int)key - (int)Key.NumPad0).ToString();

        return key switch
        {
            Key.Tab => "tab",
            Key.OemPlus or Key.Add => "plus",
            Key.OemMinus or Key.Subtract => "minus",
            Key.Left => "left",
            Key.Right => "right",
            Key.Home => "home",
            Key.PageUp => "pageup",
            Key.PageDown => "pagedown",
            Key.F3 => "f3",
            Key.F4 => "f4",
            Key.F5 => "f5",
            Key.F6 => "f6",
            Key.F11 => "f11",
            Key.F12 => "f12",
            _ => null
        };
    }

    /// <summary>Runs a shortcut; returns true when the combo is one the browser owns.</summary>
    private bool RunShortcut(string combo)
    {
        // The key can arrive twice (WPF + the page script); ignore the echo.
        var now = Compat.TickCount64;
        var duplicate = combo == _lastCombo && now - _lastComboTick < 120;
        _lastCombo = combo;
        _lastComboTick = now;

        switch (combo)
        {
            case "ctrl+shift+q":
                if (!duplicate) RequestProtectedClose();
                return true;

            case "ctrl+t":
                if (!duplicate) _ = OpenNewTabAsync();
                return true;

            case "ctrl+shift+t":
                if (!duplicate) _ = ReopenClosedTabAsync();
                return true;

            case "ctrl+w":
            case "ctrl+f4":
                if (!duplicate) CloseTab(_active);
                return true;

            case "ctrl+tab":
            case "ctrl+pagedown":
                if (!duplicate) SwitchTab(+1);
                return true;

            case "ctrl+shift+tab":
            case "ctrl+pageup":
                if (!duplicate) SwitchTab(-1);
                return true;

            case "ctrl+l":
            case "alt+d":
            case "f6":
                if (!duplicate) FocusAddressBar();
                return true;

            case "ctrl+f":
                if (!duplicate) ShowFindBar();
                return true;

            case "f3":
                if (!duplicate) RunFind(false);
                return true;

            case "shift+f3":
                if (!duplicate) RunFind(true);
                return true;

            case "ctrl+d":
                if (!duplicate) ToggleBookmark();
                return true;

            case "ctrl+shift+b":
                if (!duplicate) ToggleBookmarksBar();
                return true;

            case "ctrl+h":
                if (!duplicate) ShowHistory();
                return true;

            case "ctrl+r":
            case "ctrl+shift+r":
            case "f5":
            case "ctrl+f5":
                if (!duplicate) _active?.Core?.Reload();
                return true;

            case "alt+left":
                if (!duplicate && _active?.Core is { CanGoBack: true } back) back.GoBack();
                return true;

            case "alt+right":
                if (!duplicate && _active?.Core is { CanGoForward: true } forward) forward.GoForward();
                return true;

            case "alt+home":
                if (!duplicate) NavigateTab(_active, HomeAddress);
                return true;

            case "ctrl+plus":
            case "ctrl+shift+plus":
                if (!duplicate) ChangeZoom(+1);
                return true;

            case "ctrl+minus":
                if (!duplicate) ChangeZoom(-1);
                return true;

            case "ctrl+0":
                if (!duplicate) ChangeZoom(0);
                return true;

            case "ctrl+1": case "ctrl+2": case "ctrl+3": case "ctrl+4": case "ctrl+5":
            case "ctrl+6": case "ctrl+7": case "ctrl+8": case "ctrl+9":
                if (!duplicate) SelectTabNumber(combo[^1] - '0');
                return true;

            // Shortcuts that stay disabled in the kiosk (new window, open/save/print,
            // downloads, view source, developer tools, F11/F12).
            case "ctrl+n":
            case "ctrl+o":
            case "ctrl+s":
            case "ctrl+p":
            case "ctrl+j":
            case "ctrl+u":
            case "f11":
            case "f12":
            case "ctrl+shift+i":
            case "ctrl+shift+j":
                return true;
        }

        return false;
    }

    private void ProtectedSites_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_settings.ClosePasswordSalt) ||
            string.IsNullOrWhiteSpace(_settings.ClosePasswordHash))
        {
            Msg.Show("يجب تعيين رقم المسؤول أولاً.", "المواقع المحمية", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var prompt = new PasswordPromptWindow
        {
            Owner = this,
            PromptText = "أدخل رقم المسؤول لفتح مدير المواقع المحمية"
        };
        if (prompt.ShowDialog() != true || !VerifyClosePassword(prompt.EnteredPassword))
        {
            Msg.Show("الرقم السري غير صحيح.", "رفض الوصول", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var manager = new ProtectedSitesManagerWindow(_protectedSitesService) { Owner = this };
        manager.ShowDialog();
    }

    private bool EnsureAdminPin()
    {
        if (AdminPinService.IsConfigured(_settings)) return true;

        while (true)
        {
            var dialog = new AdminPinSetupWindow(
                "أول تشغيل على هذا الجهاز: أنشئ رقم المسؤول. سيُطلب لتغيير الإعدادات وإغلاق المتصفح وإيقاف الجهاز.",
                "خروج")
            {
                Owner = this,
                Title = "إنشاء رقم المسؤول"
            };

            if (dialog.ShowDialog() != true) return false;
            if (TrySaveSettings(() => AdminPinService.SetPin(_settings, dialog.NewPin))) return true;
        }
    }

    /// <summary>Runs a change on the live settings and writes the JSON file; undoes the change if saving fails.</summary>
    private bool TrySaveSettings(Action change)
    {
        var backup = SettingsService.Clone(_settings);
        change();
        try
        {
            _settingsService.Save(_settings);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            _settings.CopyFrom(backup);
            Msg.Show(
                "تعذر حفظ ملف الإعدادات:\n" + _settingsService.SettingsPath +
                "\n\nشغّل المتصفح كمسؤول (Run as administrator) أو امنح صلاحية الكتابة على مجلد البرنامج.\n\n" + ex.Message,
                "Kiosk Browser", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void ChangeAdminPin_Click(object sender, RoutedEventArgs e)
    {
        if (!VerifyAdminInteractive(this, "أدخل رقم المسؤول الحالي")) return;

        var dialog = new AdminPinSetupWindow("أدخل رقم المسؤول الجديد") { Owner = this };
        if (dialog.ShowDialog() != true) return;

        if (TrySaveSettings(() => AdminPinService.SetPin(_settings, dialog.NewPin)))
            Msg.Show("تم تغيير رقم المسؤول.", "رقم المسؤول", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BlockedSites_Click(object sender, RoutedEventArgs e)
    {
        if (!VerifyAdminInteractive(this, "أدخل رقم المسؤول لفتح قائمة المواقع المحظورة")) return;

        new BlockedSitesWindow(_settingsService, _settings) { Owner = this }.ShowDialog();
        RecheckOpenTabs();
    }

    private void BlockedKeywords_Click(object sender, RoutedEventArgs e)
    {
        if (!VerifyAdminInteractive(this, "أدخل رقم المسؤول لفتح الكلمات المحظورة")) return;

        new KeywordsWindow(_settingsService, _settings) { Owner = this }.ShowDialog();
        RecheckOpenTabs();
    }

    private void Extensions_Click(object sender, RoutedEventArgs e)
    {
        if (!VerifyAdminInteractive(this, "أدخل رقم المسؤول لإدارة الإضافات")) return;

        if (!ExtensionService.ApiAvailable)
        {
            Msg.Show("إصدار WebView2 المضمّن لا يدعم الإضافات. حدّث حزمة Microsoft.Web.WebView2 في المشروع.",
                "الإضافات", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!_settings.ExtensionsEnabled)
        {
            Msg.Show("الإضافات غير مفعّلة. فعّل ExtensionsEnabled من «إعدادات المتصفح» ثم أعد تشغيل المتصفح.",
                "الإضافات", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var profile = _tabs.Select(t => t.Core).FirstOrDefault(c => c != null)?.Profile;
        if (profile == null) return;

        new ExtensionsWindow(profile) { Owner = this }.ShowDialog();
        _ = RefreshExtensionsButtonAsync();
    }

    private async void ClearSite_Click(object sender, RoutedEventArgs e)
    {
        var tab = _active;
        var core = tab?.Core;
        if (core == null) return;

        if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            SetStatus("افتح موقعاً أولاً لمسح بياناته.");
            return;
        }

        var answer = Msg.Show(
            $"سيتم مسح الارتباطات (cookies) وجلسة الدخول وبيانات الموقع المخزّنة لـ {uri.Host} ثم إعادة تحميله.\n\nستحتاج لتسجيل الدخول فيه من جديد. متابعة؟",
            "مسح بيانات الموقع", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            var host = uri.Host.ToLowerInvariant();

            // 1) cookies of this site and its parent / sub domains (login sessions often live on a sibling domain)
            var cookies = await core.CookieManager.GetCookiesAsync(null);
            var removed = 0;
            foreach (var cookie in cookies)
            {
                var domain = cookie.Domain.TrimStart('.').ToLowerInvariant();
                if (host == domain || host.EndsWith("." + domain) || domain.EndsWith("." + host))
                {
                    core.CookieManager.DeleteCookie(cookie);
                    removed++;
                }
            }

            // 2) storage (localStorage, IndexedDB, service workers, cache storage...) of the page's origin
            var origin = uri.GetLeftPart(UriPartial.Authority);
            await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin",
                JsonSerializer.Serialize(new { origin, storageTypes = "all" }));

            // 3) HTTP cache
            await core.CallDevToolsProtocolMethodAsync("Network.clearBrowserCache", "{}");

            SetStatus($"تم مسح بيانات {uri.Host} ({removed} ارتباط)؛ جارٍ إعادة التحميل...");
            core.Reload();
        }
        catch (Exception ex)
        {
            SetStatus("تعذر مسح بيانات الموقع: " + ex.Message);
        }
    }

    private const string PipScript = @"(async () => {
  const videos = [...document.querySelectorAll('video')].filter(v => v.readyState > 0);
  if (document.pictureInPictureElement) { await document.exitPictureInPicture(); return 'exit'; }
  videos.sort((a, b) => (b.videoWidth * b.videoHeight) - (a.videoWidth * a.videoHeight));
  const video = videos.find(v => !v.paused) || videos[0];
  if (!video) return 'none';
  video.disablePictureInPicture = false;
  await video.requestPictureInPicture();
  return 'ok';
})()";

    private async void Pip_Click(object sender, RoutedEventArgs e)
    {
        var core = _active?.Core;
        if (core == null) return;

        try
        {
            // userGesture: Chromium only allows PiP after a user action; this counts as one.
            var parameters = JsonSerializer.Serialize(new
            {
                expression = PipScript,
                awaitPromise = true,
                userGesture = true,
                returnByValue = true
            });
            var json = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", parameters);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("exceptionDetails", out var details))
            {
                var text = details.TryGetProperty("exception", out var ex) && ex.TryGetProperty("description", out var d)
                    ? d.GetString() : "خطأ غير معروف";
                SetStatus("تعذر تشغيل صورة داخل صورة: " + text);
                return;
            }

            var result = root.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) ? v.GetString() : null;
            SetStatus(result switch
            {
                "none" => "لا يوجد فيديو في هذه الصفحة.",
                "exit" => "تم إغلاق صورة داخل صورة.",
                _ => "تم تشغيل صورة داخل صورة."
            });
        }
        catch (Exception ex)
        {
            SetStatus("تعذر تشغيل صورة داخل صورة: " + ex.Message);
        }
    }

    private List<ExtensionInfo> _extensionList = [];

    private async Task RefreshExtensionsButtonAsync()
    {
        try
        {
            if (!_settings.ExtensionsEnabled || !ExtensionService.ApiAvailable)
            {
                ExtensionsButton.Visibility = Visibility.Collapsed;
                return;
            }

            var profile = _tabs.Select(t => t.Core).FirstOrDefault(c => c != null)?.Profile;
            if (profile == null) return;

            _extensionList = await ExtensionService.ListAsync(profile);
            UrlPolicy.ExtensionIds.Clear();
            foreach (var ext in _extensionList.Where(x => x.Enabled && x.Id.Length > 0))
                UrlPolicy.ExtensionIds.Add(ext.Id);

            ExtensionsButton.Visibility = _extensionList.Any(x => x.Enabled) ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Extensions list failed: " + ex.Message);
        }
    }

    private async void ExtensionsButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshExtensionsButtonAsync();

        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft, PlacementTarget = ExtensionsButton, Placement = PlacementMode.Bottom };
        foreach (var ext in _extensionList.Where(x => x.Enabled))
        {
            var url = ExtensionService.GetPopupUrl(ext);
            var item = new MenuItem { Header = ext.Name, IsEnabled = url != null };
            if (url != null)
            {
                var target = url;
                item.Click += (_, _) => _ = CreateTabAsync(target);
            }
            else
            {
                item.ToolTip = "هذه الإضافة لا تملك نافذة منبثقة؛ تعمل في الخلفية تلقائياً.";
            }
            menu.Items.Add(item);
        }

        if (menu.Items.Count == 0) return;
        menu.IsOpen = true;
    }

    private void BrowserSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!VerifyAdminInteractive(this, "أدخل رقم المسؤول لفتح إعدادات المتصفح")) return;

        var working = SettingsService.Clone(_settings);
        if (new SettingsWindow(working) { Owner = this }.ShowDialog() != true) return;

        if (TrySaveSettings(() => _settings.CopyFrom(working)))
        {
            ApplyTheme();
            SystemTray.Visibility = _settings.ShowSystemTray ? Visibility.Visible : Visibility.Collapsed;
            Topmost = _settings.AlwaysOnTop;
            _syncTimer?.Stop();
            _syncTimer = null;
            StartSync();
            RecheckOpenTabs();
            Msg.Show(
                "تم حفظ الإعدادات في browser-settings.json.\nبعض الإعدادات (مثل ملء الشاشة وشريط العنوان وإخفاء Shorts) تُطبَّق بعد إعادة تشغيل المتصفح.",
                "إعدادات المتصفح", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    /// <summary>After the admin changes the rules, tabs already sitting on a now-blocked address are blocked too.</summary>
    private void RecheckOpenTabs()
    {
        foreach (var tab in _tabs.ToList())
        {
            if (tab.Core == null || tab.IsBlocked) continue;

            if (Uri.TryCreate(tab.Url, UriKind.Absolute, out var open) &&
                (open.Scheme == Uri.UriSchemeHttp || open.Scheme == Uri.UriSchemeHttps) &&
                !HomePageService.IsHomeUri(open) &&
                _policy.IsTitleBlocked(tab.Core.DocumentTitle, out var badWord))
            {
                BlockPageByTitle(tab, badWord);
                continue;
            }

            if (Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri) &&
                !_policy.IsAllowed(uri, out var reason))
            {
                tab.Core.Stop();
                ShowBlocked(tab, reason);
            }
        }
    }

    private bool VerifyAdminInteractive(Window owner, string promptText)
    {
        if (string.IsNullOrWhiteSpace(_settings.ClosePasswordSalt) ||
            string.IsNullOrWhiteSpace(_settings.ClosePasswordHash))
        {
            Msg.Show("يجب تعيين رقم المسؤول أولاً.", "رقم المسؤول", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var prompt = new PasswordPromptWindow { Owner = owner, PromptText = promptText };
        if (prompt.ShowDialog() == true && VerifyClosePassword(prompt.EnteredPassword))
            return true;

        Msg.Show("الرقم السري غير صحيح.", "رفض الوصول", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void RequestProtectedClose()
    {
        if (!_settings.RequirePinToClose)
        {
            // No PIN: run the configured exit action right away. With the watchdog the browser comes back
            // (RestartBrowser, or "None" = just restart); Shutdown turns the PC off.
            _exitActionAllowed = _settings.ExitAction != "None";
            if (!_exitActionAllowed && WatchdogService.IsSupervised)
                Program.RequestedExitCode = WatchdogService.ExitRestartRequested;
            _allowClose = true;
            Close();
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.ClosePasswordSalt) ||
            string.IsNullOrWhiteSpace(_settings.ClosePasswordHash))
        {
            Msg.Show(
                "لم يتم تعيين الرقم السري للمسؤول. شغّل Set-AdminPassword.ps1 من مجلد البرنامج كمسؤول أولاً.",
                "Kiosk Browser", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var dialog = new PasswordPromptWindow { Owner = this };
            if (dialog.ShowDialog() != true)
                return;

            if (VerifyClosePassword(dialog.EnteredPassword))
            {
                _exitActionAllowed = _settings.ExitAction != "None";
                if (_exitActionAllowed)
                {
                    var what = _settings.ExitAction == "Shutdown"
                        ? "إيقاف تشغيل الجهاز"
                        : "إغلاق المتصفح ثم تشغيله من جديد";
                    var choice = Msg.Show(
                        $"إجراء الإغلاق المضبوط: {what}.\n\nنعم = تنفيذ الإجراء\nلا = إغلاق المتصفح فقط\nإلغاء = البقاء في المتصفح",
                        "إغلاق المتصفح", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
                    if (choice == MessageBoxResult.Cancel)
                    {
                        _exitActionAllowed = false;
                        return;
                    }
                    _exitActionAllowed = choice == MessageBoxResult.Yes;
                }

                _allowClose = true;
                Close();
                return;
            }

            Msg.Show(
                attempt == 3
                    ? "تم إدخال الرقم السري بشكل خاطئ. انتهت محاولات التحقق."
                    : $"الرقم السري غير صحيح. المحاولات المتبقية: {3 - attempt}",
                "رفض الإغلاق", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool VerifyClosePassword(string password)
    {
        try
        {
            var salt = Convert.FromBase64String(_settings.ClosePasswordSalt);
            var expected = Convert.FromBase64String(_settings.ClosePasswordHash);
            if (salt.Length < 16 || expected.Length != 32)
                return false;

            var actual = Compat.Pbkdf2(password, salt, 210_000, 32);

            return Compat.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        MtpService.ClearCache();
        try { _history.Flush(); } catch { }
        if (!_exitActionAllowed) return;

        try
        {
            if (_settings.ExitAction == "Shutdown")
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
                    Arguments = "/s /t 5",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            else if (_settings.ExitAction == "RestartBrowser" && WatchdogService.IsSupervised)
            {
                // The supervisor starts the browser again.
                Program.RequestedExitCode = WatchdogService.ExitRestartRequested;
            }
            else if (_settings.ExitAction == "RestartBrowser" && Compat.ProcessPath is { } exe)
            {
                // Wait a few seconds so this process (and its WebView2 profile lock) is gone before the new one starts.
                Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    Arguments = $"/c ping -n 4 127.0.0.1 >nul & start \"\" \"{exe}\"",
                    WorkingDirectory = Path.GetDirectoryName(exe)!,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Exit action failed: " + ex.Message);
        }
    }

    private void Shutdown_Click(object sender, RoutedEventArgs e) =>
        RunPowerAction("/s", "هل تريد إيقاف تشغيل الجهاز الآن؟ سيتم إغلاق جميع البرامج.",
            "تأكيد إيقاف التشغيل", "سيتم إيقاف تشغيل الجهاز خلال 10 ثوانٍ...");

    private void Restart_Click(object sender, RoutedEventArgs e) =>
        RunPowerAction("/r", "هل تريد إعادة تشغيل الجهاز الآن؟ سيتم إغلاق جميع البرامج.",
            "تأكيد إعادة التشغيل", "سيتم إعادة تشغيل الجهاز خلال 10 ثوانٍ...");

    private void SignOut_Click(object sender, RoutedEventArgs e)
    {
        var answer = Msg.Show("هل تريد تسجيل خروج المستخدم الآن؟ سيتم إغلاق المتصفح وجميع البرامج.",
            "تأكيد تسجيل الخروج", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            _ = PersistSessionCookiesAsync();
            _allowClose = true;   // do not let the browser's own close protection block the sign-out
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
                Arguments = "/l",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            SetStatus("جارٍ تسجيل الخروج...");
        }
        catch (Exception ex)
        {
            _allowClose = false;
            Msg.Show("تعذر تسجيل الخروج: " + ex.Message, "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RunPowerAction(string switchArg, string question, string title, string status)
    {
        var answer = Msg.Show(question, title, MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes)
            return;

        try
        {
            _ = PersistSessionCookiesAsync();
            var shutdownPath = Path.Combine(Environment.SystemDirectory, "shutdown.exe");

            Process.Start(new ProcessStartInfo
            {
                FileName = shutdownPath,
                Arguments = switchArg + " /t 10",
                UseShellExecute = false,
                CreateNoWindow = true
            });

            SetStatus(status);
        }
        catch (Exception ex)
        {
            Msg.Show(
                "تعذر بدء إيقاف التشغيل: " + ex.Message,
                "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            SetStatus("إغلاق المتصفح متاح للمسؤول فقط");
            return;
        }

        // Save the sign-in session first, then close for real.
        if (!_cookiesFlushed && _settings.RememberLogins && _tabs.Count > 0)
        {
            _cookiesFlushed = true;
            e.Cancel = true;
            _ = FlushCookiesThenCloseAsync();
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            if (MaximizeButton.Visibility == Visibility.Visible) ToggleMaximize();
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed && WindowState == WindowState.Normal)
        {
            try { DragMove(); } catch (InvalidOperationException) { }
        }
    }

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => RequestProtectedClose();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    private void SetStatus(string text)
    {
        _statusMessage = text;
        RefreshStatus();
    }

    private void RefreshStatus() =>
        StatusText.Text = string.IsNullOrEmpty(_hoverText) ? _statusMessage : _hoverText;
}
