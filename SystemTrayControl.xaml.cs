using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KioskBrowser.Services;

namespace KioskBrowser;

/// <summary>Clock, keyboard layout, volume and Wi-Fi for kiosks that replace the Windows shell (no taskbar).</summary>
public partial class SystemTrayControl : UserControl
{
    private readonly DispatcherTimer _fast = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _slow = new() { Interval = TimeSpan.FromSeconds(15) };
    private bool _updatingSlider;
    private bool _busy;

    public SystemTrayControl()
    {
        InitializeComponent();
        _fast.Tick += (_, _) => FastTick();
        _slow.Tick += async (_, _) => await RefreshWifiStatusAsync();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                FastTick();
                _fast.Start();
                _slow.Start();
                _ = RefreshWifiStatusAsync();
            }
            else
            {
                _fast.Stop();
                _slow.Stop();
            }
        };
    }

    private void FastTick()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("t");
        ClockText.ToolTip = now.ToString("D");

        try { KeyboardText.Text = KeyboardLayoutHelper.CurrentCode(); }
        catch { KeyboardText.Text = "--"; }

        // Volume goes through COM; once every few seconds is plenty (the popup refreshes it when opened).
        if (++_tick % 5 == 0) RefreshVolume();
    }

    private int _tick;

    private void RefreshVolume()
    {
        if (VolumePopup.IsOpen && VolumeSlider.IsMouseCaptureWithin) return;

        if (!VolumeController.TryGet(out var level, out var muted))
        {
            VolumeButton.IsEnabled = false;
            VolumeText.Text = "--";
            return;
        }

        VolumeButton.IsEnabled = true;
        VolumeGlyph.Text = muted || level == 0 ? "" : "";
        VolumeText.Text = muted ? "كتم" : level + "%";
        _updatingSlider = true;
        VolumeSlider.Value = level;
        _updatingSlider = false;
    }

    private void Volume_Click(object sender, RoutedEventArgs e)
    {
        RefreshVolume();
        VolumePopup.IsOpen = !VolumePopup.IsOpen;
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSlider) return;
        var level = (int)Math.Round(e.NewValue);
        VolumeController.TrySetLevel(level);
        if (level > 0) VolumeController.TrySetMute(false);
        VolumeText.Text = level + "%";
        VolumeGlyph.Text = level == 0 ? "" : "";
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        if (!VolumeController.TryGet(out _, out var muted)) return;
        VolumeController.TrySetMute(!muted);
        RefreshVolume();
    }

    private void Keyboard_Click(object sender, RoutedEventArgs e)
    {
        try { KeyboardLayoutHelper.SwitchToNext(); }
        catch (Exception ex) { Debug.WriteLine("Keyboard switch failed: " + ex.Message); }
    }

    private async Task RefreshWifiStatusAsync()
    {
        if (_busy) return;
        try
        {
            var status = await WifiService.GetStatusAsync();
            if (!status.HasAdapter)
            {
                WifiText.Text = "لا يوجد واي فاي";
                WifiButton.ToolTip = "لا يوجد كارت واي فاي";
            }
            else
            {
                WifiText.Text = status.Ssid ?? "غير متصل";
                WifiButton.ToolTip = status.Ssid == null ? "غير متصل" : $"{status.Ssid} — {status.Signal}%";
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Wi-Fi status failed: " + ex.Message);
        }
    }

    private async void Wifi_Click(object sender, RoutedEventArgs e)
    {
        if (WifiPopup.IsOpen)
        {
            WifiPopup.IsOpen = false;
            return;
        }

        WifiPopup.IsOpen = true;
        await LoadNetworksAsync();
    }

    private async Task LoadNetworksAsync()
    {
        WifiMessage.Text = "جاري البحث عن الشبكات...";
        try
        {
            var networks = await WifiService.ScanAsync();
            WifiList.ItemsSource = networks;
            WifiList.DisplayMemberPath = nameof(WifiNetwork.Display);
            WifiMessage.Text = networks.Count == 0 ? "لا توجد شبكات." : "";
        }
        catch (Exception ex)
        {
            WifiMessage.Text = "تعذر البحث: " + ex.Message;
        }
    }

    private async void WifiRefresh_Click(object sender, RoutedEventArgs e) => await LoadNetworksAsync();

    private async void WifiList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (WifiList.SelectedItem is WifiNetwork) await ConnectSelectedAsync();
    }

    private async void WifiConnect_Click(object sender, RoutedEventArgs e) => await ConnectSelectedAsync();

    private async Task ConnectSelectedAsync()
    {
        if (WifiList.SelectedItem is not WifiNetwork network)
        {
            WifiMessage.Text = "اختر شبكة أولاً.";
            return;
        }

        if (!WifiService.IsSafeName(network.Ssid))
        {
            WifiMessage.Text = "اسم الشبكة غير مدعوم.";
            return;
        }

        bool isNewProfile = !network.Saved;
        string? password = null;

        if (isNewProfile)
        {
            // Keep the popup from closing behind the dialog.
            WifiPopup.StaysOpen = true;
            var dialog = new WifiPasswordWindow(network.Ssid) { Owner = Window.GetWindow(this) };
            var ok = dialog.ShowDialog() == true;
            WifiPopup.StaysOpen = false;
            if (!ok) return;
            password = dialog.Password;
        }

        _busy = true;
        WifiMessage.Text = "جاري الاتصال...";
        try
        {
            var started = isNewProfile
                ? await WifiService.ConnectNewAsync(network.Ssid, password)
                : await WifiService.ConnectSavedAsync(network.Ssid);

            var connected = false;
            if (started)
            {
                for (var i = 0; i < 16 && !connected; i++)
                {
                    await Task.Delay(500);
                    var status = await WifiService.GetStatusAsync();
                    connected = string.Equals(status.Ssid, network.Ssid, StringComparison.Ordinal);
                }
            }

            if (connected)
            {
                WifiMessage.Text = "تم الاتصال.";
            }
            else
            {
                WifiMessage.Text = "فشل الاتصال. تأكد من كلمة المرور.";
                if (isNewProfile) await WifiService.DeleteProfileAsync(network.Ssid);
            }
        }
        catch (Exception ex)
        {
            WifiMessage.Text = "خطأ: " + ex.Message;
        }
        finally
        {
            _busy = false;
        }

        await RefreshWifiStatusAsync();
    }

    private async void WifiDisconnect_Click(object sender, RoutedEventArgs e)
    {
        try { await WifiService.DisconnectAsync(); }
        catch (Exception ex) { WifiMessage.Text = "خطأ: " + ex.Message; }
        await Task.Delay(800);
        await RefreshWifiStatusAsync();
    }

    private void WifiSettings_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:network-wifi") { UseShellExecute = true }); }
        catch (Exception ex) { WifiMessage.Text = "تعذر فتح الإعدادات: " + ex.Message; }
    }
}
