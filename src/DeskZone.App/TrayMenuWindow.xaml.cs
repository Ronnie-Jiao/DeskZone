using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace DeskZone.App;

public partial class TrayMenuWindow : Window
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const double ShadowGutter = 16;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr windowHandle);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr windowHandle);

    private bool _closing;

    public event EventHandler? OpenRequested;

    public event EventHandler? UndoImportRequested;

    public event EventHandler? ExitRequested;

    public TrayMenuWindow()
    {
        InitializeComponent();
        Deactivated += TrayMenuWindow_Deactivated;
        Opacity = 0;
    }

    public void SetUndoAvailable(bool available)
    {
        UndoButton.IsEnabled = available;
        UndoButton.ToolTip = available ? null : "暂无可撤销的智能导入";
    }

    public void ShowNearCursor()
    {
        if (_closing)
        {
            return;
        }

        Opacity = 0;
        Show();
        UpdateLayout();

        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            var dpi = GetDpiForWindow(handle);
            var scale = dpi > 0 ? dpi / 96.0 : 1.0;
            PositionNearCursor(handle, scale);
            _ = SetForegroundWindow(handle);
        }

        Opacity = 1;
        Activate();
        OpenButton.Focus();
        Keyboard.Focus(OpenButton);
    }

    private void PositionNearCursor(IntPtr handle, double scale)
    {
        var cursor = Forms.Cursor.Position;
        var workArea = Forms.Screen.FromPoint(cursor).WorkingArea;
        var widthPixels = ActualWidth * scale;
        var heightPixels = ActualHeight * scale;
        var gutter = ShadowGutter * scale;
        var cardWidth = widthPixels - gutter * 2;
        var cardHeight = heightPixels - gutter * 2;

        // Anchor the card just above and slightly to the right of the pointer,
        // then clamp it inside the taskbar's work area.
        var cardRight = Math.Min(cursor.X + 10 * scale, workArea.Right - 8 * scale);
        var cardLeft = cardRight - cardWidth;
        if (cardLeft < workArea.Left + 8 * scale)
        {
            cardLeft = workArea.Left + 8 * scale;
        }

        var cardBottom = Math.Min(cursor.Y - 8 * scale, workArea.Bottom - 8 * scale);
        var cardTop = cardBottom - cardHeight;
        if (cardTop < workArea.Top + 8 * scale)
        {
            cardTop = cursor.Y + 12 * scale;
            if (cardTop + cardHeight > workArea.Bottom - 8 * scale)
            {
                cardTop = workArea.Bottom - 8 * scale - cardHeight;
            }
        }

        var x = (int)Math.Round(cardLeft - gutter);
        var y = (int)Math.Round(cardTop - gutter);
        _ = SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    private void TrayMenuWindow_Deactivated(object? sender, EventArgs e) => Dismiss();

    private void TrayMenuWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        Dismiss();
        e.Handled = true;
    }

    private void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        OpenRequested?.Invoke(this, EventArgs.Empty);
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        UndoImportRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        ExitRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Dismiss()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        Close();
    }
}