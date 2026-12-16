using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DeskZone.InstallerUi;

/// <summary>
/// Applies the embedded DeskZone icon group to the window's small and big
/// HICON slots. WPF's own Window.Icon renders the title bar icon from a PNG,
/// but the Windows taskbar reads the large HICON separately; sending both
/// sizes from the multi-resolution .ico resource keeps the taskbar button,
/// Alt+Tab entry and title bar showing the project logo.
/// </summary>
internal static class WindowIcon
{
    private const int WmSetIcon = 0x0080;
    private const int IconSmall = 0;
    private const int IconBig = 1;
    private const uint ImageIcon = 1;
    private const int IdiApplication = 32512;
    private const int SmCxIcon = 11;
    private const int SmCyIcon = 12;
    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr hInst, IntPtr name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    public static void Apply(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var module = GetModuleHandle(null);
        var resource = new IntPtr(IdiApplication);
        var small = LoadImage(module, resource, ImageIcon, GetSystemMetrics(SmCxSmIcon), GetSystemMetrics(SmCySmIcon), 0);
        var big = LoadImage(module, resource, ImageIcon, GetSystemMetrics(SmCxIcon), GetSystemMetrics(SmCyIcon), 0);
        if (small != IntPtr.Zero)
        {
            SendMessage(handle, WmSetIcon, new IntPtr(IconSmall), small);
        }

        if (big != IntPtr.Zero)
        {
            SendMessage(handle, WmSetIcon, new IntPtr(IconBig), big);
        }
    }
}