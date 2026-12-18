using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace OttenHost.Controls;

/// <summary>
/// Enables Windows 10/11 immersive dark titlebar and custom dark caption/border colors via DWM.
/// </summary>
public static class DarkTitleBarHelper
{
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;

    // Win32 COLORREF is 0x00BBGGRR
    private const int CaptionColorRef = 0x00190F0B; // #0B0F19
    private const int BorderColorRef = 0x00473024;  // #243047

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attr,
        ref int attrValue,
        int attrSize);

    public static void Enable(Window window)
    {
        if (window is null)
            return;

        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
        {
            ApplyDarkChrome(handle);
            return;
        }

        void OnSourceInitialized(object? sender, EventArgs e)
        {
            window.SourceInitialized -= OnSourceInitialized;
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ApplyDarkChrome(hwnd);
            }
        }

        window.SourceInitialized += OnSourceInitialized;
    }

    private static void ApplyDarkChrome(IntPtr hwnd)
    {
        try
        {
            var useDarkMode = 1;
            var result = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDarkMode, sizeof(int));
            if (result != 0)
            {
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref useDarkMode, sizeof(int));
            }
        }
        catch
        {
            // Older Windows versions or non-DWM environments: fail safely.
        }

        try
        {
            var captionColor = CaptionColorRef;
            _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));
        }
        catch
        {
            // DWMWA_CAPTION_COLOR is Windows 11 Build 22000+; ignore on older Windows.
        }

        try
        {
            var borderColor = BorderColorRef;
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
        }
        catch
        {
            // DWMWA_BORDER_COLOR is Windows 11 Build 22000+; ignore on older Windows.
        }
    }
}
