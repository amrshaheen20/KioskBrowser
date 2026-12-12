using System.Globalization;
using System.Runtime.InteropServices;

namespace KioskBrowser.Services;

/// <summary>Master volume of the default speakers (Windows Core Audio).</summary>
public static class VolumeController
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint channelCount);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    private static IAudioEndpointVolume? Open()
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var device) != 0)
                return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            if (device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var endpoint) != 0)
                return null;
            return (IAudioEndpointVolume)endpoint;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return null;
        }
    }

    /// <summary>level is 0-100.</summary>
    public static bool TryGet(out int level, out bool muted)
    {
        level = 0;
        muted = false;
        var volume = Open();
        if (volume == null) return false;
        if (volume.GetMasterVolumeLevelScalar(out var scalar) != 0) return false;
        volume.GetMute(out muted);
        level = (int)Math.Round(scalar * 100);
        return true;
    }

    public static bool TrySetLevel(int level)
    {
        var volume = Open();
        if (volume == null) return false;
        var context = Guid.Empty;
        return volume.SetMasterVolumeLevelScalar(Compat.Clamp(level, 0, 100) / 100f, ref context) == 0;
    }

    public static bool TrySetMute(bool muted)
    {
        var volume = Open();
        if (volume == null) return false;
        var context = Guid.Empty;
        return volume.SetMute(muted, ref context) == 0;
    }
}

/// <summary>Keyboard layout (input language) of whatever window has the focus.</summary>
public static class KeyboardLayoutHelper
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public int Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rect CaretRect;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint WM_INPUTLANGCHANGEREQUEST = 0x0050;
    private static readonly IntPtr HKL_NEXT = new(1);

    private static IntPtr FocusedWindow()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return IntPtr.Zero;
        var thread = GetWindowThreadProcessId(foreground, out _);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(thread, ref info) && info.Focus != IntPtr.Zero ? info.Focus : foreground;
    }

    /// <summary>Three-letter code of the active layout, e.g. "ENG" or "ARA".</summary>
    public static string CurrentCode()
    {
        try
        {
            var window = FocusedWindow();
            if (window == IntPtr.Zero) return "";
            var thread = GetWindowThreadProcessId(window, out _);
            var languageId = (int)(GetKeyboardLayout(thread).ToInt64() & 0xFFFF);
            return new CultureInfo(languageId).ThreeLetterISOLanguageName.ToUpperInvariant();
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentException)
        {
            return "";
        }
    }

    public static void SwitchToNext()
    {
        var window = FocusedWindow();
        if (window != IntPtr.Zero)
            PostMessage(window, WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, HKL_NEXT);
    }
}
