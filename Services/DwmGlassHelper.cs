using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace WatchiM.Services;

/// <summary>
/// Manages window region/composition state and explicit Win32 Topmost z-order enforcement.
/// On Windows 10 layered transparency windows (AllowsTransparency=True), Win32 SetWindowRgn + DWM BlurBehind
/// produces 1-bit un-antialiased black jagged corner teeth, so we rely on pure WPF 8-bit per-pixel anti-aliasing.
/// </summary>
public static class DwmGlassHelper
{
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    public static void UpdateWindowGlass(Window window, bool enableGlass, double marginDip, double cornerRadiusDip)
    {
        // Intentionally use WPF's native 8-bit layered alpha composition for smooth anti-aliased 20px rounded corners
        // with zero black fringe or GDI SetWindowRgn staircase artifacts.
        _ = window;
        _ = enableGlass;
        _ = marginDip;
        _ = cornerRadiusDip;
    }

    /// <summary>
    /// Enforces Win32 Topmost z-order reliably for floating transparent windows without stealing focus.
    /// </summary>
    public static void ApplyTopmost(Window window, bool topmost)
    {
        window.Topmost = topmost;
        var helper = new WindowInteropHelper(window);
        if (helper.Handle != IntPtr.Zero)
        {
            uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | (window.IsVisible ? SWP_SHOWWINDOW : 0u);
            _ = SetWindowPos(helper.Handle, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, flags);
        }
    }
}