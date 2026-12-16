using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DeskZone.InstallerUi;

/// <summary>
/// Keeps the setup windows on the normal desktop layer. The installer and
/// uninstaller are ordinary windows: they open in front once, but must not
/// stay above other applications (no WS_EX_TOPMOST / HWND_TOPMOST).
/// </summary>
internal static class WindowLayer
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private static readonly IntPtr HwndNotTopmost = new(-2);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    public static void ApplyNormal(Window window)
    {
        window.Topmost = false;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        _ = SetWindowPos(handle, HwndNotTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }
}