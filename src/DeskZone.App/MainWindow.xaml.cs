using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfSaveFileDialog = Microsoft.Win32.SaveFileDialog;
using DeskZone.App.ViewModels;
using DeskZone.Core.Models;
using DeskZone.Core.Services;
using DeskZone.Shell;
using DeskZone.Storage;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using MessageBox = System.Windows.MessageBox;
using TextBox = System.Windows.Controls.TextBox;

namespace DeskZone.App;

public partial class MainWindow : Window
{
    private static readonly HttpClient UpdateHttpClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly HttpClient UpdateDownloadClient = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly Uri UpdateManifestUri = new("https://lumaforge.cn/deskzone/manifest.json");
    private static readonly TimeSpan AutoUpdateCheckInterval = TimeSpan.FromHours(6);
    private UpdateManifest? _availableUpdate;
    private static readonly Guid PanelId = Guid.Parse("8577142a-f767-41df-b3a2-5b07410f9181");
    private const double StablePanelOpacity = 1.0;
    private const string InternalItemDataFormat = "DeskZone.ItemId";
    private const string InternalItemIdsDataFormat = "DeskZone.ItemIds";
    private const string InternalItemCategoryDataFormat = "DeskZone.ItemCategoryId";
    private const string InternalCategoryDataFormat = "DeskZone.CategoryId";
    private const string CloseToTraySettingKey = "close-to-tray";
    private const string StartWithWindowsSettingKey = "start-with-windows";
    private const string TransparentModeSettingKey = "transparent-mode";
    // 沿用旧键名，让此前保存的“启动时检查更新”开关状态继续生效。
    private const string AutoCheckUpdatesSettingKey = "check-updates-on-startup";
    private const string WindowsStartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string WindowsStartupRegistryValueName = "DeskZone";
    private const int WmSize = 0x0005;
    private const int WmCancelMode = 0x001F;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmCaptureChanged = 0x0215;
    private const int SizeMinimized = 1;
    private const long WsChild = 0x40000000L;
    private const uint MouseKeyLeftButton = 0x0001;
    private static readonly IntPtr HwndBottom = new(1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const uint SwpShowWindow = 0x0040;

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out ScreenPoint point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr windowHandle, out WindowRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr windowHandle, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetParent(IntPtr windowHandle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ScreenToClient(IntPtr windowHandle, ref ScreenPoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr windowHandle);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr windowHandle);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(ScreenPoint point);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr windowHandle, StringBuilder className, int maxCount);

    private readonly LocalBackend _backend;
    private readonly IShellService _shell;
    private readonly WorkspaceViewModel _viewModel;
    private readonly IDesktopHostService _desktopHost;
    private readonly DispatcherTimer _layoutSaveTimer;
    private readonly DispatcherTimer _desktopHostTimer;
    private readonly DispatcherTimer _desktopRestoreTimer;
    private readonly DispatcherTimer _categoryClickTimer;
    private readonly DispatcherTimer _fileSystemRefreshTimer;
    private readonly DispatcherTimer _shortcutCleanupTimer;
    private readonly DispatcherTimer _updateCheckTimer;
    private readonly HashSet<string> _pendingDeletedPaths = new(StringComparer.OrdinalIgnoreCase);
    private Forms.NotifyIcon? _trayIcon;
    private TrayMenuWindow? _trayMenuWindow;
    private Drawing.Icon? _trayIconImage;
    private HwndSource? _windowSource;
    private SearchInputWindow? _searchInputWindow;
    private ItemNameInputWindow? _itemNameInputWindow;
    private ItemNameInputWindow? _recentItemsDisplayLimitInputWindow;
    private TextBox? _editingRecentItemsDisplayLimitTextBox;
    private TextBox? _recentItemsDisplayLimitMouseEditCandidate;

    private bool _applyingLayout;
    private bool _allowClose;
    private bool _handlingWindowClose;
    private bool _isTitleBarDragging;
    private IntPtr _titleBarDragWindowHandle;
    private ScreenPoint _titleBarDragStartCursor;
    private WindowRect _titleBarDragStartWindow;
    private bool _desktopPinned = true;
    private bool _userRequestedMinimize;
    private bool _desktopRestorePending;
    private bool _isPanelCollapsed;
    private bool _closeToTray = true;
    private bool _startWithWindows;
    private bool _transparentMode = true;
    private bool _autoCheckUpdates;
    private bool _isCheckingUpdates;
    private string? _notifiedUpdateVersion;
    private double _expandedHeight = 650;
    private const double LogoTextGap = 8;
    private const double MinimumTitleBarDragWidth = 8;
    private const double TitleBarButtonGap = 6;
    private const double SmartImportMinWidth = 40;
    private const double SmartImportIconWidth = 14;
    private const double SmartImportIconGap = 4;
    private const double NewCategoryNaturalWidth = 52;
    private const double NewCategoryCompactWidth = 40;
    private const double NewCategoryMinWidth = 28;
    private static readonly string[] SmartImportLabels = { "智能导入", "智能导", "智能", string.Empty };

    private double _productNameTextWidth;
    private double _smartImportNaturalWidth;
    private DuplicateNameDecision? _smartImportBulkConflictDecision;
    private bool _applyingSettings;
    private bool _locked;
    private DesktopItemViewModel? _dragCandidate;
    private TextBox? _editingItemNameTextBox;
    private Point _dragStartPoint;
    private CategoryViewModel? _categoryDragCandidate;
    private Point _categoryDragStartPoint;
    private CategoryViewModel? _pendingCategoryToggle;
    private bool _categoryShiftClick;
    private readonly List<DesktopItemViewModel> _selectedItems = new();
    private DesktopItemViewModel? _pendingSelectionCollapse;
    private bool _selectionDragStarted;
    private bool _marqueeCandidate;
    private bool _marqueeActive;
    private Point _marqueeStartPoint;
    private List<DesktopItemViewModel> _marqueeBaseSelection = new();
    private List<Border> _marqueeCards = new();
    private ItemsControl? _marqueeCaptureTarget;
    private DateTimeOffset _panelCreatedAt = DateTimeOffset.UtcNow;

    public MainWindow(
        LocalBackend backend,
        IShellService shell,
        IDesktopHostService desktopHost,
        IShortcutTargetResolver? shortcutTargetResolver = null)
    {
        InitializeComponent();

        // Capture the preview event at the window level as well. ScrollViewer,
        // ItemsControl, and some shell-hosted surfaces can mark the card's
        // routed mouse event handled before it reaches the card template.
        AddHandler(
            UIElement.PreviewMouseRightButtonUpEvent,
            new MouseButtonEventHandler(MainWindow_PreviewMouseRightButtonUp),
            handledEventsToo: true);
        AddHandler(
            UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(MainWindow_PreviewMouseLeftButtonDown),
            handledEventsToo: true);
        AddHandler(
            UIElement.PreviewKeyDownEvent,
            new System.Windows.Input.KeyEventHandler(MainWindow_PreviewKeyDown),
            handledEventsToo: true);

        _backend = backend;
        _shell = shell;
        _desktopHost = desktopHost;
        _viewModel = new WorkspaceViewModel(backend, shell, shortcutTargetResolver);
        DataContext = _viewModel;

        _layoutSaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _layoutSaveTimer.Tick += async (_, _) =>
        {
            _layoutSaveTimer.Stop();
            await SaveLayoutAsync();
        };

        _desktopHostTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _desktopHostTimer.Tick += (_, _) => EnsureDesktopAttachment();

        _desktopRestoreTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(240)
        };
        _desktopRestoreTimer.Tick += (_, _) => RestoreDesktopPinnedWindow();

        _categoryClickTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime())
        };
        _categoryClickTimer.Tick += CategoryClickTimer_Tick;

        _fileSystemRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _fileSystemRefreshTimer.Tick += FileSystemRefreshTimer_Tick;

        _shortcutCleanupTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(1)
        };
        _shortcutCleanupTimer.Tick += ShortcutCleanupTimer_Tick;

        _updateCheckTimer = new DispatcherTimer
        {
            Interval = AutoUpdateCheckInterval
        };
        _updateCheckTimer.Tick += async (_, _) => await CheckUpdatesAsync(showProgress: false);
        _backend.FileSystemChanges.Changed += FileSystemChanges_Changed;

        InitializeTrayIcon();
        Closed += (_, _) =>
        {
            _searchInputWindow?.Close();
            _searchInputWindow = null;
            _itemNameInputWindow?.CloseSilently();
            _itemNameInputWindow = null;
            _recentItemsDisplayLimitInputWindow?.CloseSilently();
            _recentItemsDisplayLimitInputWindow = null;
            _editingRecentItemsDisplayLimitTextBox = null;
            _fileSystemRefreshTimer.Stop();
            _shortcutCleanupTimer.Stop();
            _updateCheckTimer.Stop();
            _backend.FileSystemChanges.Changed -= FileSystemChanges_Changed;
            DisposeTrayIcon();
        };
        SourceInitialized += MainWindow_SourceInitialized;
        StateChanged += MainWindow_StateChanged;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _windowSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _windowSource?.AddHook(MainWindowMessageHook);

        if (!_desktopPinned)
        {
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        Topmost = false;
        ShowInTaskbar = false;
        var attached = _desktopHost.TryAttach(handle);
        ShowInTaskbar = !attached;
        if (!attached)
        {
            _ = SetWindowPos(
                handle,
                HwndBottom,
                0,
                0,
                0,
                0,
                SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder | SwpShowWindow);
        }
    }

    private IntPtr MainWindowMessageHook(
        IntPtr windowHandle,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message == App.ShowExistingMessageId)
        {
            ShowFromTray();
            handled = true;
        }
        else if (message == App.QuitExistingMessageId)
        {
            ExitFromTray();
            handled = true;
        }
        else if (message == WmLButtonDown && TryBeginTitleBarDragFromNativeMessage(lParam))
        {
            handled = true;
        }
        else if (message == WmMouseMove && _isTitleBarDragging)
        {
            if ((wParam.ToInt64() & MouseKeyLeftButton) == 0)
            {
                EndTitleBarDrag();
            }
            else
            {
                MoveTitleBarWindow();
            }

            handled = true;
        }
        else if (message == WmLButtonUp && _isTitleBarDragging)
        {
            EndTitleBarDrag();
            handled = true;
        }
        else if ((message == WmCancelMode || message == WmCaptureChanged) && _isTitleBarDragging)
        {
            EndTitleBarDrag();
            handled = true;
        }
        else if (message == WmSize && wParam.ToInt64() == SizeMinimized)
        {
            ScheduleDesktopWindowRestore();
        }

        return IntPtr.Zero;
    }

    private void InitializeTrayIcon()
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return;
        }

        try
        {
            _trayIconImage = Drawing.Icon.ExtractAssociatedIcon(processPath);
            if (_trayIconImage is null)
            {
                return;
            }

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = _trayIconImage,
                Text = "DeskZone",
                Visible = true
            };
            _trayIcon.MouseUp += TrayIcon_MouseUp;
            _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(ShowFromTray);
            UpdateSmartImportUndoState();
        }
        catch
        {
            DisposeTrayIcon();
        }
    }

    private void TrayIcon_MouseUp(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button != Forms.MouseButtons.Right)
        {
            return;
        }

        Dispatcher.BeginInvoke(new Action(ShowTrayMenu));
    }

    private void ShowTrayMenu()
    {
        if (_handlingWindowClose || _allowClose)
        {
            return;
        }

        var menu = new TrayMenuWindow();
        _trayMenuWindow = menu;
        menu.SetUndoAvailable(_viewModel.CanUndoSmartImport);
        menu.OpenRequested += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
        menu.UndoImportRequested += (_, _) =>
            Dispatcher.BeginInvoke(new Action(async () => await UndoLastSmartImportAsync(true)));
        menu.ExitRequested += (_, _) => Dispatcher.BeginInvoke(new Action(ExitFromTray));
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_trayMenuWindow, menu))
            {
                _trayMenuWindow = null;
            }
        };
        menu.ShowNearCursor();
    }

    private void ShowFromTray()
    {
        if (_handlingWindowClose || _allowClose)
        {
            return;
        }

        _userRequestedMinimize = false;
        _desktopRestoreTimer.Stop();
        _desktopRestorePending = false;
        if (_desktopPinned)
        {
            Topmost = false;
            ShowInTaskbar = false;
            EnsureWindowVisible();
            EnsureDesktopAttachment();
            _desktopHostTimer.Start();
            return;
        }

        EnsureWindowVisible();
        ShowInTaskbar = true;
        Opacity = StablePanelOpacity;
        Activate();
    }

    private async Task HideToTrayAsync()
    {
        _layoutSaveTimer.Stop();
        _desktopHostTimer.Stop();
        _desktopRestoreTimer.Stop();
        await SaveLayoutAsync();
        ShowInTaskbar = false;
        Hide();
    }

    public void RequestExitFromExternal()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(RequestExitFromExternal));
            return;
        }

        ExitFromTray();
    }

    private async void ExitFromTray()
    {
        if (_allowClose || _handlingWindowClose)
        {
            return;
        }

        _allowClose = true;
        _layoutSaveTimer.Stop();
        _desktopHostTimer.Stop();
        // Do not let a slow database write hold the process open while the
        // installer is waiting for the old instance to exit.
        var saveTask = SaveLayoutAsync();
        await Task.WhenAny(saveTask, Task.Delay(TimeSpan.FromSeconds(1.5)));
        Close();
    }

    private void DisposeTrayIcon()
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        if (_trayMenuWindow is { } trayMenuWindow)
        {
            _trayMenuWindow = null;
            trayMenuWindow.Close();
        }

        _trayIconImage?.Dispose();
        _trayIconImage = null;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.InitializeAsync();
            _shortcutCleanupTimer.Start();

            var savedTransparentMode = await _backend.Settings.LoadAsync<bool?>(TransparentModeSettingKey);
            _transparentMode = savedTransparentMode ?? true;
            ApplyAppearance(_transparentMode);

            // DeskZone is always a desktop component. There is no alternate
            // floating-window mode, including when an older shortcut passes
            // the former --preview argument.
            _desktopPinned = true;
            // The desktop host controls the component layer. Do not enter the
            // global topmost band, even briefly during startup.
            Topmost = false;

            var savedCloseToTray = await _backend.Settings.LoadAsync<bool?>(CloseToTraySettingKey);
            _closeToTray = savedCloseToTray ?? true;
            await RestoreStartWithWindowsPreferenceAsync();
            var savedAutoCheckUpdates = await _backend.Settings.LoadAsync<bool?>(AutoCheckUpdatesSettingKey);
            _autoCheckUpdates = savedAutoCheckUpdates ?? true;

            var panel = await _backend.Layout.GetPanelAsync(PanelId);
            _panelCreatedAt = panel.CreatedAt;

            _applyingLayout = true;
            Width = Math.Max(MinWidth, panel.WidthDip);
            Height = Math.Max(430, panel.HeightDip);
            _expandedHeight = Height;
            ApplyLockedState(panel.IsLocked, scheduleSave: false);
            ApplyPanelCollapsed(panel.IsCollapsed, restoreExpandedHeight: false);

            if (_desktopPinned)
            {
                Left = panel.LeftDip;
                Top = panel.TopDip;
                // Apply WPF's taskbar state before the native desktop host is
                // assigned. Changing this after hosting overwrites the native
                // owner window and sends the component behind Explorer again.
                ShowInTaskbar = false;
                EnsureDesktopAttachment();
                _desktopHostTimer.Start();
            }
            else
            {
                Left = Math.Max(0, (SystemParameters.WorkArea.Width - Width) / 2);
                Top = Math.Max(0, (SystemParameters.WorkArea.Height - Height) / 2);
                ShowInTaskbar = true;
                Opacity = StablePanelOpacity;
            }
        }
        catch (Exception ex)
        {
            ShowError("加载工作区失败", ex);
        }
        finally
        {
            _applyingLayout = false;
        }

        ApplyAutoUpdateCheckState(checkImmediately: true);

        UpdateTitleBarCompactMode();
    }

    private void Window_LayoutChanged(object? sender, EventArgs e)
    {
        ScheduleLayoutSave();
        UpdateTitleBarCompactMode();
    }

    private void TitleBar_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateTitleBarCompactMode();

    /// <summary>
    /// Fits the title bar into the available width: the wordmark is dropped
    /// first, then the icon-only new-category button gives up its extra width,
    /// and finally the import button shrinks while its label loses characters
    /// one at a time. The logo image and a small drag strip always stay.
    /// </summary>
    private void UpdateTitleBarCompactMode()
    {
        if (TitleBar is null || ProductNameText is null || LogoImage is null ||
            SmartImportButton is null || SmartImportIcon is null || SmartImportText is null ||
            NewCategoryButton is null || RightControls is null)
        {
            return;
        }

        if (_productNameTextWidth <= 0)
        {
            // Measure the wordmark while it is still visible so a collapsed
            // element can never leave us without a width to compare against.
            ProductNameText.Visibility = Visibility.Visible;
            ProductNameText.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            if (ProductNameText.DesiredSize.Width > 0)
            {
                _productNameTextWidth = ProductNameText.DesiredSize.Width;
            }
        }

        if (TitleBar.ActualWidth <= 0 || _productNameTextWidth <= 0)
        {
            return;
        }

        if (_smartImportNaturalWidth <= 0)
        {
            var naturalChromeWidth = SmartImportButton.Padding.Left + SmartImportButton.Padding.Right +
                                     SmartImportButton.BorderThickness.Left + SmartImportButton.BorderThickness.Right;
            _smartImportNaturalWidth = Math.Max(
                88,
                MeasureSmartImportText("智能导入") + SmartImportIconWidth + SmartImportIconGap + naturalChromeWidth);
        }

        var rightControlsWidth = RightControls.ActualWidth +
                                 RightControls.Margin.Left +
                                 RightControls.Margin.Right;
        var leftAreaWidth = TitleBar.ActualWidth - rightControlsWidth;

        var requiredWithText = LogoPanel.Margin.Left + LogoPanel.Margin.Right +
                               LogoImage.ActualWidth + LogoTextGap +
                               _productNameTextWidth + MinimumTitleBarDragWidth +
                               _smartImportNaturalWidth + SmartImportButton.Margin.Right +
                               NewCategoryNaturalWidth + LeftButtonsPanel.Margin.Right;

        var showText = leftAreaWidth >= requiredWithText;
        ProductNameText.Visibility = showText ? Visibility.Visible : Visibility.Collapsed;
        LogoImage.Margin = showText
            ? new Thickness(0, 0, LogoTextGap, 0)
            : new Thickness(0);

        var logoWidth = LogoPanel.Margin.Left + LogoPanel.Margin.Right +
                        LogoImage.ActualWidth + LogoImage.Margin.Right;
        var availableForButtons = leftAreaWidth - logoWidth -
                                  (showText ? _productNameTextWidth : 0) -
                                  MinimumTitleBarDragWidth - LeftButtonsPanel.Margin.Right;

        var canShowImport = availableForButtons >=
                            TitleBarButtonGap + SmartImportMinWidth + NewCategoryMinWidth;
        SmartImportButton.Visibility = canShowImport ? Visibility.Visible : Visibility.Collapsed;
        if (!canShowImport)
        {
            NewCategoryButton.Width = Math.Clamp(availableForButtons, NewCategoryMinWidth, NewCategoryNaturalWidth);
            return;
        }

        double importWidth;
        double plusWidth;
        if (availableForButtons >= _smartImportNaturalWidth + TitleBarButtonGap + NewCategoryNaturalWidth)
        {
            importWidth = _smartImportNaturalWidth;
            plusWidth = NewCategoryNaturalWidth;
        }
        else if (availableForButtons >= TitleBarButtonGap + SmartImportMinWidth + NewCategoryCompactWidth)
        {
            // The icon-only button can lose its extra padding without losing
            // any meaning, so it gives up width before the label does.
            plusWidth = NewCategoryCompactWidth;
            importWidth = Math.Clamp(availableForButtons - TitleBarButtonGap - plusWidth,
                                     SmartImportMinWidth, _smartImportNaturalWidth);
        }
        else
        {
            // At the window minimum the plus narrows to an icon-sized button
            // so the import button never disappears completely.
            plusWidth = NewCategoryMinWidth;
            importWidth = Math.Clamp(availableForButtons - TitleBarButtonGap - plusWidth,
                                     SmartImportMinWidth, _smartImportNaturalWidth);
        }

        SmartImportButton.Width = importWidth;
        NewCategoryButton.Width = plusWidth;

        var chromeWidth = SmartImportButton.Padding.Left + SmartImportButton.Padding.Right +
                          SmartImportButton.BorderThickness.Left + SmartImportButton.BorderThickness.Right;
        var contentWidth = Math.Max(0, importWidth - chromeWidth);
        var textWidthAvailable = Math.Max(0, contentWidth - SmartImportIconWidth - SmartImportIconGap);
        var label = PickSmartImportLabel(textWidthAvailable);
        if (label.Length == 0)
        {
            SmartImportText.Text = string.Empty;
            SmartImportText.Visibility = Visibility.Collapsed;
            SmartImportIcon.Margin = new Thickness(0);
        }
        else
        {
            SmartImportText.Text = label;
            SmartImportText.Visibility = Visibility.Visible;
            SmartImportIcon.Margin = new Thickness(0, 0, SmartImportIconGap, 0);
        }
    }

    private string PickSmartImportLabel(double contentWidth)
    {
        foreach (var label in SmartImportLabels)
        {
            if (MeasureSmartImportText(label) <= contentWidth + 0.5)
            {
                return label;
            }
        }

        return SmartImportLabels[^1];
    }

    private double MeasureSmartImportText(string text)
    {
        var typeface = new Typeface(SmartImportText.FontFamily, SmartImportText.FontStyle,
                                    SmartImportText.FontWeight, SmartImportText.FontStretch);
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture,
                                          System.Windows.FlowDirection.LeftToRight, typeface,
                                          SmartImportText.FontSize, System.Windows.Media.Brushes.Black,
                                          VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        if (!_closeToTray)
        {
            _allowClose = true;
            _layoutSaveTimer.Stop();
            _desktopHostTimer.Stop();
            _ = SaveLayoutAsync();
            return;
        }

        e.Cancel = true;
        if (_handlingWindowClose)
        {
            return;
        }

        _handlingWindowClose = true;
        try
        {
            await HideToTrayAsync();
        }
        finally
        {
            _handlingWindowClose = false;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        if (!TryBeginTitleBarDrag())
        {
            return;
        }

        e.Handled = true;
    }

    private void TitleBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isTitleBarDragging)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndTitleBarDrag();
            return;
        }

        MoveTitleBarWindow();

        e.Handled = true;
    }

    private void TitleBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isTitleBarDragging)
        {
            return;
        }

        EndTitleBarDrag();
        e.Handled = true;
    }

    private void EndTitleBarDrag()
    {
        var handle = _titleBarDragWindowHandle;
        _isTitleBarDragging = false;
        _titleBarDragWindowHandle = IntPtr.Zero;
        if (handle != IntPtr.Zero)
        {
            _ = ReleaseCapture();
        }

        if (Mouse.Captured == TitleBar)
        {
            Mouse.Capture(null);
        }

        ScheduleLayoutSave();
    }

    private bool TryBeginTitleBarDragFromNativeMessage(IntPtr lParam)
    {
        if (!IsTitleBarDragSurfacePoint(lParam))
        {
            return false;
        }

        return TryBeginTitleBarDrag();
    }

    private bool TryBeginTitleBarDrag()
    {
        if (_locked || _isTitleBarDragging)
        {
            return false;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetCursorPos(out _titleBarDragStartCursor) ||
            !GetWindowRect(handle, out _titleBarDragStartWindow))
        {
            return false;
        }

        _titleBarDragWindowHandle = handle;
        _isTitleBarDragging = true;
        _ = SetCapture(handle);
        return true;
    }

    private void MoveTitleBarWindow()
    {
        if (!_isTitleBarDragging || _titleBarDragWindowHandle == IntPtr.Zero ||
            !GetCursorPos(out var cursor))
        {
            return;
        }

        var screenX = _titleBarDragStartWindow.Left + cursor.X - _titleBarDragStartCursor.X;
        var screenY = _titleBarDragStartWindow.Top + cursor.Y - _titleBarDragStartCursor.Y;
        SetWindowPositionFromScreen(_titleBarDragWindowHandle, screenX, screenY);
    }

    private bool IsTitleBarDragSurfacePoint(IntPtr lParam)
    {
        if (!IsLoaded || TitleBarDragSurface.ActualWidth <= 0 || TitleBarDragSurface.ActualHeight <= 0)
        {
            return false;
        }

        var rawPoint = lParam.ToInt64();
        var clientPixelPoint = new Point(
            unchecked((short)(rawPoint & 0xFFFF)),
            unchecked((short)((rawPoint >> 16) & 0xFFFF)));

        var topLeft = TitleBarDragSurface.TranslatePoint(new Point(0, 0), this);
        var bottomRight = TitleBarDragSurface.TranslatePoint(
            new Point(TitleBarDragSurface.ActualWidth, TitleBarDragSurface.ActualHeight),
            this);
        var transform = _windowSource?.CompositionTarget?.TransformToDevice;
        if (transform.HasValue)
        {
            topLeft = transform.Value.Transform(topLeft);
            bottomRight = transform.Value.Transform(bottomRight);
        }

        return clientPixelPoint.X >= topLeft.X && clientPixelPoint.X <= bottomRight.X &&
               clientPixelPoint.Y >= topLeft.Y && clientPixelPoint.Y <= bottomRight.Y;
    }

    private static bool SetWindowPositionFromScreen(IntPtr windowHandle, int screenX, int screenY)
    {
        var position = new ScreenPoint { X = screenX, Y = screenY };
        var style = GetWindowLongPtr(windowHandle, -16).ToInt64();
        if ((style & WsChild) != 0)
        {
            var parent = GetParent(windowHandle);
            if (parent == IntPtr.Zero || !ScreenToClient(parent, ref position))
            {
                return false;
            }
        }

        return SetWindowPos(
            windowHandle,
            IntPtr.Zero,
            position.X,
            position.Y,
            0,
            0,
            SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpShowWindow);
    }

    private async void NewCategory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.CreateCategoryAsync();
            CategoryScroll.ScrollToEnd();
        }
        catch (Exception ex)
        {
            ShowError("创建分类失败", ex);
        }
    }

    private async void SmartImport_Click(object sender, RoutedEventArgs e)
    {
        _smartImportBulkConflictDecision = null;
        try
        {
            if (!SmartImportDialog.ShowConfirm(this))
            {
                return;
            }

            var result = await _viewModel.SmartImportFromDesktopAsync(ResolveSmartImportConflict);
            UpdateSmartImportUndoState();
            if (ShowSmartImportResult(result))
            {
                await UndoLastSmartImportAsync(true);
            }
        }
        catch (Exception ex)
        {
            ShowError("智能导入失败", ex);
        }
        finally
        {
            _smartImportBulkConflictDecision = null;
        }
    }

    private DuplicateNameDecision ResolveSmartImportConflict(DuplicateNameConflict conflict)
    {
        if (_smartImportBulkConflictDecision is { } bulkDecision)
        {
            return bulkDecision;
        }

        var decision = SmartImportDialog.ShowConflict(
            this,
            conflict,
            Path.Combine(_backend.Paths.ManagedStorageDirectory, "覆盖备份"),
            out var applyToAll);
        if (applyToAll)
        {
            _smartImportBulkConflictDecision = decision;
        }

        return decision;
    }

    private bool ShowSmartImportResult(SmartImportResult result)
    {
        return SmartImportDialog.ShowResult(this, result, _viewModel.CanUndoSmartImport);
    }

    private async Task UndoLastSmartImportAsync(bool showResult)
    {
        if (!_viewModel.CanUndoSmartImport)
        {
            if (showResult)
            {
                MessageBox.Show(this, "没有可撤销的智能导入。", "撤销智能导入",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }

            return;
        }

        try
        {
            var result = await _viewModel.UndoLastSmartImportAsync();
            UpdateSmartImportUndoState();
            if (!showResult)
            {
                return;
            }

            SmartImportDialog.ShowUndoResult(this, result);
        }
        catch (Exception ex)
        {
            ShowError("撤销智能导入失败", ex);
        }
    }

    private void UpdateSmartImportUndoState()
    {
        _trayMenuWindow?.SetUndoAvailable(_viewModel.CanUndoSmartImport);
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Z || Keyboard.Modifiers != ModifierKeys.Control)
        {
            return;
        }

        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase ||
            Keyboard.FocusedElement is PasswordBox)
        {
            return;
        }

        if (!_viewModel.CanUndoSmartImport)
        {
            return;
        }

        e.Handled = true;
        await UndoLastSmartImportAsync(true);
    }

    private async void CustomMode_Click(object sender, RoutedEventArgs e) =>
        await SwitchWorkspaceModeAsync(WorkspaceDisplayMode.Custom);

    private async void SmartMode_Click(object sender, RoutedEventArgs e) =>
        await SwitchWorkspaceModeAsync(WorkspaceDisplayMode.Smart);

    private async Task SwitchWorkspaceModeAsync(WorkspaceDisplayMode mode)
    {
        try
        {
            ClearSelection();
            await _viewModel.SetDisplayModeAsync(mode);
        }
        catch (Exception ex)
        {
            ShowError("切换分组模式失败", ex);
        }
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSearchPlaceholder();
    }

    private void SearchClearButton_Click(object sender, RoutedEventArgs e)
    {
        SearchTextBox.Clear();
        e.Handled = true;
    }

    private void SearchTextBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        ShowSearchInputWindow();
        e.Handled = true;
    }

    private SearchInputWindow GetSearchInputWindow()
    {
        if (_searchInputWindow is not null)
        {
            return _searchInputWindow;
        }

        _searchInputWindow = new SearchInputWindow
        {
            DataContext = _viewModel
        };
        _searchInputWindow.Dismissed += SearchInputWindow_Dismissed;
        return _searchInputWindow;
    }

    private void ShowSearchInputWindow()
    {
        var searchWindow = GetSearchInputWindow();
        PositionSearchInputWindow(searchWindow);

        searchWindow.InputBox.Foreground = (Brush)FindResource("ActionBrush");
        searchWindow.InputBox.CaretBrush = searchWindow.InputBox.Foreground;
        SearchTextBox.Visibility = Visibility.Hidden;
        SearchPlaceholder.Visibility = Visibility.Collapsed;

        if (!searchWindow.IsVisible)
        {
            searchWindow.Show();
        }

        var searchWindowHandle = new WindowInteropHelper(searchWindow).Handle;
        _ = SetForegroundWindow(searchWindowHandle);
        _ = searchWindow.Activate();
        searchWindow.InputBox.Focus();
        Keyboard.Focus(searchWindow.InputBox);
        searchWindow.InputBox.CaretIndex = searchWindow.InputBox.Text.Length;
    }

    private void PositionSearchInputWindow(SearchInputWindow searchWindow)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var windowRect))
        {
            return;
        }

        var relativePoint = SearchTextBox.TranslatePoint(new Point(0, 0), this);
        var dpi = VisualTreeHelper.GetDpi(this);
        searchWindow.Left = windowRect.Left / dpi.DpiScaleX + relativePoint.X;
        searchWindow.Top = windowRect.Top / dpi.DpiScaleY + relativePoint.Y;
        searchWindow.Width = Math.Max(1, SearchTextBox.ActualWidth);
        searchWindow.Height = Math.Max(1, SearchTextBox.ActualHeight);
    }

    private void SearchInputWindow_Dismissed(object? sender, EventArgs e)
    {
        SearchTextBox.Visibility = Visibility.Visible;
        UpdateSearchPlaceholder();
    }

    private void UpdateSearchPlaceholder()
    {
        if (SearchPlaceholder is not null)
        {
            SearchPlaceholder.Visibility = _searchInputWindow?.IsVisible == true ||
                !string.IsNullOrEmpty(SearchTextBox.Text)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }

    private void SearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || string.IsNullOrEmpty(SearchTextBox.Text))
        {
            return;
        }

        SearchTextBox.Clear();
        e.Handled = true;
    }

    private void FileSystemChanges_Changed(object? sender, FileSystemChangeEventArgs e)
    {
        var deletedPaths = e.DeletedPaths.ToArray();
        try
        {
            Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() =>
                {
                    if (_handlingWindowClose)
                    {
                        return;
                    }

                    foreach (var path in deletedPaths)
                    {
                        _pendingDeletedPaths.Add(path);
                    }

                    _fileSystemRefreshTimer.Stop();
                    _fileSystemRefreshTimer.Start();
                }));
        }
        catch (InvalidOperationException)
        {
            // The WPF dispatcher is already shutting down.
        }
    }

    private async void FileSystemRefreshTimer_Tick(object? sender, EventArgs e)
    {
        _fileSystemRefreshTimer.Stop();
        if (_handlingWindowClose)
        {
            return;
        }

        if (_viewModel.IsBusy)
        {
            _fileSystemRefreshTimer.Start();
            return;
        }

        try
        {
            if (_pendingDeletedPaths.Count > 0)
            {
                var deletedPaths = _pendingDeletedPaths.ToArray();
                _pendingDeletedPaths.Clear();
                await _viewModel.RemoveDeletedItemsAsync(deletedPaths);
            }

            await _viewModel.RefreshMissingStatesAsync();
        }
        catch (OperationCanceledException)
        {
            // A closing window or a newer reload superseded this refresh.
        }
        catch
        {
            // File-system notifications are best-effort and must not interrupt the panel.
        }
    }

    private async void ShortcutCleanupTimer_Tick(object? sender, EventArgs e)
    {
        if (_handlingWindowClose || _viewModel.IsBusy)
        {
            return;
        }

        try
        {
            await _viewModel.RemoveMissingShortcutTargetsAsync();
        }
        catch (OperationCanceledException)
        {
            // The window is closing or a newer operation superseded this scan.
        }
        catch
        {
            // A failed shortcut scan must not interrupt the panel.
        }
    }

    private void NewCategory_DragEnter(object sender, DragEventArgs e) =>
        UpdateNewCategoryDropVisual(e);

    private void NewCategory_DragOver(object sender, DragEventArgs e) =>
        UpdateNewCategoryDropVisual(e);

    private void NewCategory_DragLeave(object sender, DragEventArgs e)
    {
        ResetNewCategoryDropVisual();
    }

    private void NewCategory_Drop(object sender, DragEventArgs e)
    {
        ResetNewCategoryDropVisual();

        if (_viewModel.IsSmartMode)
        {
            e.Handled = true;
            return;
        }

        if (!TryGetDroppedFolder(e, out var folderPath))
        {
            return;
        }

        CompleteNewCategoryDrop(e, folderPath);
    }

    private void CompleteNewCategoryDrop(DragEventArgs e, string folderPath)
    {
        var dropTask = HandleNewCategoryDropAsync(e, folderPath);
        if (dropTask.IsCompleted)
        {
            dropTask.GetAwaiter().GetResult();
            return;
        }

        // Keep the Explorer drop operation open until DeskZone has finished
        // moving the folder contents into managed storage.
        var frame = new DispatcherFrame();
        _ = dropTask.ContinueWith(
            _ => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        dropTask.GetAwaiter().GetResult();
    }

    private async Task HandleNewCategoryDropAsync(DragEventArgs e, string folderPath)
    {
        e.Handled = true;
        // Preserve the source folder if the import is empty, partial, or fails.
        e.Effects = DragDropEffects.Copy;
        try
        {
            var importResult = await _viewModel.CreateCategoryFromFolderAsync(folderPath);
            var allItemsMoved = importResult.CandidateCount > 0 &&
                                importResult.MoveResult is { } moveResult &&
                                moveResult.Failures.Count == 0 &&
                                moveResult.Moved == importResult.CandidateCount;
            if (allItemsMoved)
            {
                e.Effects = DragDropEffects.Move;
            }

            CategoryScroll.ScrollToEnd();
        }
        catch (Exception ex)
        {
            ShowError("从文件夹创建分类失败", ex);
        }
    }

    private async void ToggleCategory_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not CategoryViewModel category)
        {
            return;
        }

        try
        {
            await HandleCategoryToggleAsync(category, IsShiftPressed());
        }
        catch (Exception ex)
        {
            ShowError("更新分类失败", ex);
        }
    }

    private static bool IsShiftPressed() => (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    private async Task HandleCategoryToggleAsync(CategoryViewModel category, bool toggleAll)
    {
        if (toggleAll)
        {
            await _viewModel.ToggleAllCategoriesAsync(!category.IsExpanded);
            return;
        }

        await _viewModel.ToggleCategoryAsync(category);
    }

    private void CategoryHeader_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _categoryShiftClick = false;
        _recentItemsDisplayLimitMouseEditCandidate = null;

        if (sender is not FrameworkElement header || header.Tag is not CategoryViewModel category)
        {
            return;
        }

        var displayLimitTextBox = GetRecentItemsDisplayLimitAtPointer(header, e);
        if (displayLimitTextBox is not null)
        {
            _categoryDragCandidate = null;
            _categoryShiftClick = false;
            CancelPendingCategoryToggle();
            if (e.ClickCount >= 2)
            {
                _recentItemsDisplayLimitMouseEditCandidate = displayLimitTextBox;
            }

            displayLimitTextBox.Focus();
            e.Handled = true;
            return;
        }

        var source = e.OriginalSource as DependencyObject;
        var textBox = FindAncestor<TextBox>(source);
        if (FindAncestor<Button>(source) is not null || textBox is not null && !textBox.IsReadOnly)
        {
            return;
        }

        _categoryDragCandidate = category;
        _categoryDragStartPoint = e.GetPosition(this);
        _categoryShiftClick = IsShiftPressed();
    }

    private async void CategoryHeader_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var editCandidate = _recentItemsDisplayLimitMouseEditCandidate;
        _recentItemsDisplayLimitMouseEditCandidate = null;
        var displayLimitTextBox = sender is FrameworkElement header
            ? GetRecentItemsDisplayLimitAtPointer(header, e)
            : null;
        if (displayLimitTextBox is not null)
        {
            _categoryDragCandidate = null;
            _categoryShiftClick = false;
            CancelPendingCategoryToggle();
            e.Handled = true;
            if (ReferenceEquals(editCandidate, displayLimitTextBox))
            {
                // Finish the native mouse-up before hiding its target and activating
                // the input window, otherwise the release can take focus back.
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (displayLimitTextBox.IsLoaded && displayLimitTextBox.IsVisible)
                    {
                        BeginRecentItemsDisplayLimitEdit(displayLimitTextBox);
                    }
                }));
            }

            return;
        }

        var shiftClick = _categoryShiftClick || IsShiftPressed();
        _categoryShiftClick = false;
        var category = _categoryDragCandidate;
        _categoryDragCandidate = null;

        if (category is null)
        {
            return;
        }

        var source = e.OriginalSource as DependencyObject;
        var textBox = FindAncestor<TextBox>(source);
        if (FindAncestor<Button>(source) is not null || textBox is not null && !textBox.IsReadOnly)
        {
            return;
        }

        if (textBox is not null)
        {
            if (shiftClick)
            {
                CancelPendingCategoryToggle();
                await HandleCategoryToggleFromInputAsync(category, toggleAll: true);
            }
            else
            {
                ScheduleCategoryToggle(category);
            }

            return;
        }

        try
        {
            await HandleCategoryToggleAsync(category, shiftClick);
        }
        catch (Exception ex)
        {
            ShowError("更新分类失败", ex);
        }
    }

    private void CategoryHeader_MouseMove(object sender, MouseEventArgs e)
    {
        if (_categoryDragCandidate is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        if (_categoryDragCandidate.IsSystem)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _categoryDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _categoryDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var category = _categoryDragCandidate;
        _categoryDragCandidate = null;
        _categoryShiftClick = false;

        var data = new DataObject();
        data.SetData(InternalCategoryDataFormat, category.Id.ToString("D"));
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move);
        }
        catch (InvalidOperationException)
        {
            // The mouse can be released while the drag loop is starting.
        }

        e.Handled = true;
    }

    private static TextBox? GetRecentItemsDisplayLimitAtPointer(FrameworkElement header, MouseEventArgs e)
    {
        if (header.Tag is not CategoryViewModel { IsRecentlyOpened: true })
        {
            return null;
        }

        var textBox = FindVisualDescendant<TextBox>(header, candidate => candidate.Uid == "RecentItemsDisplayLimit");
        if (textBox is null || !textBox.IsVisible)
        {
            return null;
        }

        // Test the whole count cell, including its blank padding and template
        // visuals, rather than depending on the type of OriginalSource.
        return new Rect(textBox.RenderSize).Contains(e.GetPosition(textBox)) ? textBox : null;
    }

    private void RecentItemsDisplayLimit_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is TextBox textBox && e.Key is Key.Enter or Key.Space or Key.F2)
        {
            e.Handled = true;
            BeginRecentItemsDisplayLimitEdit(textBox);
        }
    }

    private void BeginRecentItemsDisplayLimitEdit(TextBox textBox)
    {
        if (_editingRecentItemsDisplayLimitTextBox is not null)
        {
            return;
        }

        CancelPendingCategoryToggle();
        _categoryDragCandidate = null;
        _categoryShiftClick = false;
        _editingRecentItemsDisplayLimitTextBox = textBox;

        if (_recentItemsDisplayLimitInputWindow is null)
        {
            _recentItemsDisplayLimitInputWindow = new ItemNameInputWindow { Owner = this };
            _recentItemsDisplayLimitInputWindow.CommitRequested += (_, _) =>
                _ = CompleteRecentItemsDisplayLimitEditAsync();
            _recentItemsDisplayLimitInputWindow.CancelRequested += (_, _) =>
                _ = CompleteRecentItemsDisplayLimitEditAsync(cancel: true);
            _recentItemsDisplayLimitInputWindow.InputBox.LostKeyboardFocus += (_, _) =>
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (_recentItemsDisplayLimitInputWindow is { IsVisible: true } input &&
                        !input.InputBox.IsKeyboardFocusWithin)
                    {
                        _ = CompleteRecentItemsDisplayLimitEditAsync();
                    }
                }));
        }

        var inputWindow = _recentItemsDisplayLimitInputWindow;
        PositionItemNameInputWindow(inputWindow, textBox);
        inputWindow.InputBox.FontSize = textBox.FontSize;
        inputWindow.InputBox.TextWrapping = TextWrapping.NoWrap;
        inputWindow.InputBox.Foreground = (Brush)FindResource("ContentPrimaryBrush");
        inputWindow.InputBox.CaretBrush = (Brush)FindResource("ActionBrush");
        inputWindow.InputBorder.BorderBrush = (Brush)FindResource("ActionBrush");
        inputWindow.InputBorder.Background = (Brush)FindResource("FileItemSurfaceBrush");
        inputWindow.InputBox.Text = _viewModel.RecentItemsDisplayLimit.ToString();
        inputWindow.InputBox.ToolTip = "1–30；Enter 保存，Esc 取消";
        System.Windows.Automation.AutomationProperties.SetName(inputWindow.InputBox, "最近打开项数");
        System.Windows.Automation.AutomationProperties.SetHelpText(inputWindow.InputBox, "1–30；Enter 或失去焦点保存，Esc 取消");
        textBox.Visibility = Visibility.Hidden;

        if (!inputWindow.IsVisible)
        {
            inputWindow.Show();
        }

        _ = SetForegroundWindow(new WindowInteropHelper(inputWindow).Handle);
        _ = inputWindow.Activate();
        inputWindow.InputBox.Focus();
        Keyboard.Focus(inputWindow.InputBox);
        inputWindow.InputBox.SelectAll();
    }

    private async Task CompleteRecentItemsDisplayLimitEditAsync(bool cancel = false)
    {
        if (_editingRecentItemsDisplayLimitTextBox is not { } textBox)
        {
            return;
        }

        var text = _recentItemsDisplayLimitInputWindow?.InputBox.Text;
        _editingRecentItemsDisplayLimitTextBox = null;
        _recentItemsDisplayLimitInputWindow?.HideSilently();
        textBox.Visibility = Visibility.Visible;

        if (cancel || !int.TryParse(text, out var displayLimit) ||
            displayLimit is < WorkspaceViewModel.MinimumRecentItemsDisplayLimit or > WorkspaceViewModel.MaximumRecentItemsDisplayLimit)
        {
            return;
        }

        try
        {
            await _viewModel.SetRecentItemsDisplayLimitAsync(displayLimit);
        }
        catch (Exception ex)
        {
            textBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateTarget();
            ShowError("更新最近打开数量失败", ex);
        }
    }

    private void CategoryName_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox textBox || textBox.Tag is not CategoryViewModel category || !textBox.IsReadOnly)
        {
            return;
        }

        if (IsShiftPressed())
        {
            _categoryShiftClick = true;
            _categoryDragCandidate = category;
            _categoryDragStartPoint = e.GetPosition(this);
            e.Handled = true;
            return;
        }

        if (category.IsSystem)
        {
            if (e.ClickCount == 1)
            {
                _categoryDragCandidate = category;
                _categoryDragStartPoint = e.GetPosition(this);
            }

            e.Handled = true;
            return;
        }

        if (e.ClickCount >= 2)
        {
            BeginCategoryNameEdit(textBox);
        }
        else
        {
            _categoryDragCandidate = category;
            _categoryDragStartPoint = e.GetPosition(this);
        }

        e.Handled = true;
    }

    private void CategoryName_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox textBox || textBox.Tag is not CategoryViewModel category || !textBox.IsReadOnly)
        {
            return;
        }

        var candidate = _categoryDragCandidate;
        var shiftClick = _categoryShiftClick || IsShiftPressed();
        _categoryDragCandidate = null;
        _categoryShiftClick = false;
        if (candidate is not null)
        {
            if (shiftClick)
            {
                CancelPendingCategoryToggle();
                _ = HandleCategoryToggleFromInputAsync(category, toggleAll: true);
            }
            else
            {
                ScheduleCategoryToggle(category);
            }
        }

        e.Handled = true;
    }

    private async Task HandleCategoryToggleFromInputAsync(CategoryViewModel category, bool toggleAll)
    {
        try
        {
            await HandleCategoryToggleAsync(category, toggleAll);
        }
        catch (Exception ex)
        {
            ShowError("更新分类失败", ex);
        }
    }

    private void BeginCategoryNameEdit(TextBox textBox)
    {
        if (textBox.Tag is CategoryViewModel { IsSystem: true })
        {
            return;
        }

        CancelPendingCategoryToggle();
        _categoryDragCandidate = null;
        textBox.IsReadOnly = false;
        textBox.Cursor = Cursors.IBeam;
        textBox.Focus();
        textBox.SelectAll();
    }

    private void ItemName_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox textBox || textBox.Tag is not DesktopItemViewModel || !textBox.IsReadOnly)
        {
            return;
        }

        if (e.ClickCount >= 2)
        {
            BeginItemNameEdit(textBox);
            e.Handled = true;
        }
    }

    private void MainWindow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var card = FindAncestor<Border>(e.OriginalSource as DependencyObject);
        var controlPressed = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (card?.Tag is DesktopItemViewModel clickedItem)
        {
            if (controlPressed)
            {
                ToggleSelection(clickedItem);
            }
            else if (_selectedItems.Count > 1 && _selectedItems.Contains(clickedItem))
            {
                // Keep the group while the pointer is down so a drag can move
                // all selected items; a plain click collapses on mouse up.
                _pendingSelectionCollapse = clickedItem;
            }
            else
            {
                SetSelectedItem(clickedItem);
            }
        }
        else if (controlPressed ||
                 FindAncestor<ItemsControl>(e.OriginalSource as DependencyObject)?.Tag as string == "FileItemArea")
        {
            // Blank clicks inside the file grid are handled by the marquee
            // handlers, which clear or keep the selection on mouse up.
        }
        else
        {
            SetSelectedItem(null);
        }

        var textBox = FindAncestor<TextBox>(e.OriginalSource as DependencyObject);
        if (_editingItemNameTextBox is { } editingTextBox && !ReferenceEquals(editingTextBox, textBox))
        {
            _ = CompleteItemNameEditAsync();
        }

        if (e.ClickCount < 2)
        {
            return;
        }

        if (textBox?.Tag is not DesktopItemViewModel || !textBox.IsReadOnly)
        {
            return;
        }

        BeginItemNameEdit(textBox);
        e.Handled = true;
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var focusedTextBox = FindAncestor<TextBox>(Keyboard.FocusedElement as DependencyObject);
        if (focusedTextBox is { IsReadOnly: false })
        {
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var controlPressed = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var selectedPaths = _selectedItems
            .Where(item => item is { IsMissing: false })
            .Select(item => item.Path)
            .Where(IsFileSystemPathPresent)
            .Distinct()
            .ToArray();
        if (controlPressed && (key is Key.C or Key.X) && selectedPaths.Length > 0)
        {
            e.Handled = true;
            try
            {
                SetWindowsFileClipboard(selectedPaths, cut: key == Key.X);
            }
            catch (Exception ex)
            {
                ShowError(key == Key.X ? "剪切项目失败" : "复制项目失败", ex);
            }

            return;
        }

        if (!controlPressed && key == Key.Delete && _selectedItems.Count > 0)
        {
            e.Handled = true;
            _ = DeleteSelectedItemsAsync(_selectedItems.ToList());
        }
    }

    private static void SetWindowsFileClipboard(IReadOnlyList<string> paths, bool cut)
    {
        var fullPaths = paths
            .Where(IsFileSystemPathPresent)
            .Select(Path.GetFullPath)
            .Distinct()
            .ToArray();
        if (fullPaths.Length == 0)
        {
            throw new FileNotFoundException("项目已不存在，无法复制或剪切。");
        }

        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, fullPaths, autoConvert: false);
        data.SetData(
            "Preferred DropEffect",
            new MemoryStream(BitConverter.GetBytes((int)(cut ? DragDropEffects.Move : DragDropEffects.Copy))),
            autoConvert: false);
        System.Windows.Clipboard.SetDataObject(data, copy: true);
    }

    private void SetSelectedItem(DesktopItemViewModel? item) =>
        SetSelection(item is null ? Array.Empty<DesktopItemViewModel>() : new[] { item });

    private void ClearSelection() => SetSelection(Array.Empty<DesktopItemViewModel>());

    private void SetSelection(IEnumerable<DesktopItemViewModel> items)
    {
        var next = items.Distinct().ToList();
        foreach (var item in _selectedItems.Except(next).ToList())
        {
            item.SetSelected(false);
        }

        foreach (var item in next)
        {
            item.SetSelected(true);
        }

        _selectedItems.Clear();
        _selectedItems.AddRange(next);
    }

    private void ToggleSelection(DesktopItemViewModel item)
    {
        if (_selectedItems.Remove(item))
        {
            item.SetSelected(false);
            return;
        }

        _selectedItems.Add(item);
        item.SetSelected(true);
    }

    private void FileItemArea_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pendingSelectionCollapse = null;
        _marqueeCandidate = false;
        _marqueeActive = false;
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<Border>(source)?.Tag is DesktopItemViewModel)
        {
            return;
        }

        if (FindAncestor<TextBox>(source) is not null || FindAncestor<Button>(source) is not null ||
            FindAncestor<Thumb>(source) is not null ||
            FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(source) is not null)
        {
            return;
        }

        var additive = (Keyboard.Modifiers & ModifierKeys.Control) != 0 || IsShiftPressed();
        _marqueeCandidate = true;
        _marqueeStartPoint = e.GetPosition(MarqueeLayer);
        _marqueeBaseSelection = additive ? _selectedItems.ToList() : new List<DesktopItemViewModel>();
        if (!additive)
        {
            ClearSelection();
        }
    }

    private void FileItemArea_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_marqueeCandidate && !_marqueeActive)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndMarquee();
            return;
        }

        if (!_marqueeActive)
        {
            var start = e.GetPosition(MarqueeLayer);
            if (Math.Abs(start.X - _marqueeStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(start.Y - _marqueeStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            _marqueeActive = true;
            _marqueeCaptureTarget = sender as ItemsControl;
            _marqueeCaptureTarget?.CaptureMouse();
            _marqueeCards = CollectVisibleItemCards();
            MarqueeRect.Visibility = Visibility.Visible;
        }

        var current = e.GetPosition(MarqueeLayer);
        var viewport = new Rect(0, 0, MarqueeLayer.ActualWidth, MarqueeLayer.ActualHeight);
        var rect = Rect.Intersect(new Rect(_marqueeStartPoint, current), viewport);
        if (rect.IsEmpty)
        {
            MarqueeRect.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        Canvas.SetLeft(MarqueeRect, rect.X);
        Canvas.SetTop(MarqueeRect, rect.Y);
        MarqueeRect.Width = Math.Max(0, rect.Width);
        MarqueeRect.Height = Math.Max(0, rect.Height);
        UpdateMarqueeSelection(rect);
        e.Handled = true;
    }

    private void FileItemArea_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_marqueeActive)
        {
            EndMarquee();
            e.Handled = true;
            return;
        }

        if (!_marqueeCandidate)
        {
            return;
        }

        _marqueeCandidate = false;
        _marqueeBaseSelection.Clear();
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 && !IsShiftPressed())
        {
            ClearSelection();
        }
    }

    private void EndMarquee()
    {
        if (_marqueeCaptureTarget is not null)
        {
            _marqueeCaptureTarget.ReleaseMouseCapture();
            _marqueeCaptureTarget = null;
        }

        MarqueeRect.Visibility = Visibility.Collapsed;
        MarqueeRect.Width = 0;
        MarqueeRect.Height = 0;
        _marqueeCandidate = false;
        _marqueeActive = false;
        _marqueeBaseSelection.Clear();
        _marqueeCards.Clear();
    }

    private void UpdateMarqueeSelection(Rect bounds)
    {
        var hits = new List<DesktopItemViewModel>();
        foreach (var card in _marqueeCards)
        {
            if (!card.IsVisible || card.ActualWidth <= 0 || card.ActualHeight <= 0 ||
                card.Tag is not DesktopItemViewModel item)
            {
                continue;
            }

            try
            {
                var cardRect = new Rect(card.TranslatePoint(new Point(0, 0), MarqueeLayer), card.RenderSize);
                if (cardRect.IntersectsWith(bounds))
                {
                    hits.Add(item);
                }
            }
            catch (InvalidOperationException)
            {
                // The card is being re-templated; the next move will pick it up.
            }
        }

        SetSelection(_marqueeBaseSelection.Concat(hits));
    }

    private List<Border> CollectVisibleItemCards()
    {
        var cards = new List<Border>();
        CollectItemCards(CategoryScroll, cards);
        return cards;
    }

    private static void CollectItemCards(DependencyObject parent, List<Border> cards)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is Border { Tag: DesktopItemViewModel } border && border.IsVisible)
            {
                cards.Add(border);
            }

            CollectItemCards(child, cards);
        }
    }

    private Task DeleteSelectedItemAsync(DesktopItemViewModel item) =>
        DeleteSelectedItemsAsync(new[] { item });

    private async Task DeleteSelectedItemsAsync(IReadOnlyList<DesktopItemViewModel> items)
    {
        if (_viewModel.IsSmartMode)
        {
            _viewModel.ShowStatus("智能分组视图只用于查看，请切回普通视图后再删除项目。");
            return;
        }

        var snapshot = items.Distinct().ToList();
        foreach (var recentItem in snapshot.Where(item => item.IsRecentItem))
        {
            try
            {
                await _viewModel.RemoveRecentItemAsync(recentItem);
            }
            catch (Exception ex)
            {
                ShowError("移除最近打开记录失败", ex);
            }
        }

        var paths = snapshot
            .Where(item => !item.IsRecentItem)
            .Select(item => item.Path)
            .Distinct()
            .ToList();
        var deletedPaths = new List<string>();
        Exception? firstError = null;
        foreach (var path in paths)
        {
            try
            {
                if (IsFileSystemPathPresent(path))
                {
                    var deleted = await _shell.DeleteToRecycleBinAsync(
                        path,
                        new WindowInteropHelper(this).Handle);
                    if (!deleted && IsFileSystemPathPresent(path))
                    {
                        continue;
                    }
                }

                deletedPaths.Add(path);
            }
            catch (Exception ex)
            {
                firstError ??= ex;
            }
        }

        if (deletedPaths.Count > 0)
        {
            try
            {
                await _viewModel.RemoveDeletedItemsAsync(deletedPaths);
            }
            catch (Exception ex)
            {
                firstError ??= ex;
            }
        }

        if (firstError is not null)
        {
            ShowError("移入回收站失败", firstError);
        }

        ClearSelection();
    }

    private void BeginItemNameEdit(TextBox textBox)
    {
        if (_editingItemNameTextBox is { } existingTextBox && !ReferenceEquals(existingTextBox, textBox))
        {
            _ = CompleteItemNameEditAsync();
        }

        if (textBox.Tag is not DesktopItemViewModel item)
        {
            return;
        }

        _editingItemNameTextBox = textBox;
        _dragCandidate = null;
        textBox.ToolTip = "按 Enter 保存，按 Esc 取消";

        var inputWindow = GetItemNameInputWindow();
        PositionItemNameInputWindow(inputWindow, textBox);
        // The editable window is positioned on top of this TextBox. Keep the
        // original display-only text in the layout, but hide it while typing
        // so the two rendered strings never overlap.
        textBox.Visibility = Visibility.Hidden;
        inputWindow.InputBox.Foreground = (Brush)FindResource("ContentPrimaryBrush");
        inputWindow.InputBox.CaretBrush = (Brush)FindResource("ActionBrush");
        inputWindow.InputBorder.BorderBrush = (Brush)FindResource("ActionBrush");
        inputWindow.InputBorder.Background = (Brush)FindResource("FileItemSurfaceBrush");
        inputWindow.InputBox.Text = item.Name;

        if (!inputWindow.IsVisible)
        {
            inputWindow.Show();
        }

        var inputWindowHandle = new WindowInteropHelper(inputWindow).Handle;
        _ = SetForegroundWindow(inputWindowHandle);
        _ = inputWindow.Activate();
        inputWindow.InputBox.Focus();
        Keyboard.Focus(inputWindow.InputBox);
        inputWindow.InputBox.SelectAll();
    }

    private ItemNameInputWindow GetItemNameInputWindow()
    {
        if (_itemNameInputWindow is not null)
        {
            return _itemNameInputWindow;
        }

        _itemNameInputWindow = new ItemNameInputWindow();
        _itemNameInputWindow.CommitRequested += ItemNameInputWindow_CommitRequested;
        _itemNameInputWindow.CancelRequested += ItemNameInputWindow_CancelRequested;
        return _itemNameInputWindow;
    }

    private void PositionItemNameInputWindow(ItemNameInputWindow inputWindow, TextBox textBox)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var windowRect))
        {
            return;
        }

        var relativePoint = textBox.TranslatePoint(new Point(0, 0), this);
        var dpi = VisualTreeHelper.GetDpi(this);
        inputWindow.Left = windowRect.Left / dpi.DpiScaleX + relativePoint.X;
        inputWindow.Top = windowRect.Top / dpi.DpiScaleY + relativePoint.Y;
        inputWindow.Width = Math.Max(1, textBox.ActualWidth);
        inputWindow.Height = Math.Max(1, textBox.ActualHeight);
    }

    private async Task CompleteItemNameEditAsync(bool cancel = false)
    {
        if (_editingItemNameTextBox?.Tag is not DesktopItemViewModel item)
        {
            return;
        }

        var inputWindow = _itemNameInputWindow;
        var displayName = inputWindow?.InputBox.Text ?? item.Name;
        var editingTextBox = _editingItemNameTextBox;
        editingTextBox.ToolTip = "双击修改显示名称（不会修改磁盘文件）";
        editingTextBox.Visibility = Visibility.Visible;
        _editingItemNameTextBox = null;
        inputWindow?.HideSilently();

        if (cancel)
        {
            return;
        }

        try
        {
            await _viewModel.RenameItemAsync(item, displayName);
        }
        catch (Exception ex)
        {
            ShowError("修改项目名称失败", ex);
        }
    }

    private void ItemNameInputWindow_CommitRequested(object? sender, EventArgs e)
    {
        _ = CompleteItemNameEditAsync();
    }

    private void ItemNameInputWindow_CancelRequested(object? sender, EventArgs e)
    {
        _ = CompleteItemNameEditAsync(cancel: true);
    }

    private void ScheduleCategoryToggle(CategoryViewModel category)
    {
        _pendingCategoryToggle = category;
        _categoryClickTimer.Stop();
        _categoryClickTimer.Start();
    }

    private void CancelPendingCategoryToggle()
    {
        _categoryClickTimer.Stop();
        _pendingCategoryToggle = null;
    }

    private async void CategoryClickTimer_Tick(object? sender, EventArgs e)
    {
        _categoryClickTimer.Stop();
        var category = _pendingCategoryToggle;
        _pendingCategoryToggle = null;
        if (category is null)
        {
            return;
        }

        try
        {
            await _viewModel.ToggleCategoryAsync(category);
        }
        catch (Exception ex)
        {
            ShowError("更新分类失败", ex);
        }
    }

    private async void CategoryName_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox textBox || textBox.Tag is not CategoryViewModel category)
        {
            return;
        }

        if (textBox.IsReadOnly)
        {
            return;
        }

        try
        {
            await _viewModel.RenameCategoryAsync(category, textBox.Text);
        }
        catch (Exception ex)
        {
            textBox.Text = category.PersistedName;
            ShowError("重命名分类失败", ex);
        }
        finally
        {
            textBox.IsReadOnly = true;
            textBox.Cursor = Cursors.SizeAll;
        }
    }

    private void CategoryName_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox textBox || textBox.Tag is not CategoryViewModel category)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            textBox.Text = category.PersistedName;
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void CategoryMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button)
        {
            return;
        }

        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private static CategoryViewModel? GetCategoryFromMenu(object sender)
    {
        return sender is System.Windows.Controls.MenuItem { Parent: System.Windows.Controls.ContextMenu { PlacementTarget: FrameworkElement { Tag: CategoryViewModel category } } }
            ? category
            : null;
    }

    private async void CategoryMenuToggle_Click(object sender, RoutedEventArgs e)
    {
        var category = GetCategoryFromMenu(sender);
        if (category is null)
        {
            return;
        }

        try
        {
            await _viewModel.ToggleCategoryAsync(category);
        }
        catch (Exception ex)
        {
            ShowError("更新分类失败", ex);
        }
    }

    private void CategoryMenuRename_Click(object sender, RoutedEventArgs e)
    {
        var category = GetCategoryFromMenu(sender);
        if (category is null || category.IsSystem)
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() =>
            {
                var textBox = FindVisualDescendant<TextBox>(
                    CategoryScroll,
                    candidate => ReferenceEquals(candidate.Tag, category));
                if (textBox is not null)
                {
                    BeginCategoryNameEdit(textBox);
                }
            }));
    }

    private void CategoryMenuCopyName_Click(object sender, RoutedEventArgs e)
    {
        var category = GetCategoryFromMenu(sender);
        if (category is null)
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(category.Name);
        }
        catch (Exception ex)
        {
            ShowError("复制分类名称失败", ex);
        }
    }

    private async void CategoryMenuDelete_Click(object sender, RoutedEventArgs e)
    {
        var category = GetCategoryFromMenu(sender);
        if (category is not null)
        {
            await DeleteCategoryAsync(category);
        }
    }

    private async Task DeleteCategoryAsync(CategoryViewModel category)
    {
        if (category.IsSystem)
        {
            return;
        }

        var moveItems = category.Items.Count > 0;
        var message = moveItems
            ? $"“{category.Name}”中有 {category.Items.Count} 个入口。\n\n删除分类后，这些入口会移到系统“未分类”，真实文件不会被移动或删除。继续吗？"
            : $"删除空分类“{category.Name}”？";

        if (MessageBox.Show(message, "删除分类", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await _viewModel.DeleteCategoryAsync(category, moveItems);
        }
        catch (Exception ex)
        {
            ShowError("删除分类失败", ex);
        }
    }

    private void Category_DragEnter(object sender, DragEventArgs e) =>
        UpdateCategoryDropVisual(sender, e);

    private void Category_DragOver(object sender, DragEventArgs e) =>
        UpdateCategoryDropVisual(sender, e);

    private void CategoryHeader_DragEnter(object sender, DragEventArgs e) =>
        UpdateCategoryHeaderDropVisual(sender, e);

    private void CategoryHeader_DragOver(object sender, DragEventArgs e) =>
        UpdateCategoryHeaderDropVisual(sender, e);

    private void CategoryHeader_DragLeave(object sender, DragEventArgs e) =>
        ResetCategoryHeaderDropVisual(sender as Border);

    private static bool HasFileDrop(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) &&
        e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
        paths.Length > 0;

    private static bool TryGetDraggedCategoryId(DragEventArgs e, out Guid categoryId)
    {
        categoryId = Guid.Empty;
        return e.Data.GetDataPresent(InternalCategoryDataFormat) &&
               Guid.TryParse(e.Data.GetData(InternalCategoryDataFormat) as string, out categoryId);
    }

    private static bool TryGetDraggedItemId(DragEventArgs e, out Guid itemId)
    {
        itemId = Guid.Empty;
        return e.Data.GetDataPresent(InternalItemDataFormat) &&
               Guid.TryParse(e.Data.GetData(InternalItemDataFormat) as string, out itemId);
    }

    private static bool TryGetDraggedItemIds(DragEventArgs e, out List<Guid> itemIds)
    {
        itemIds = new List<Guid>();
        if (!e.Data.GetDataPresent(InternalItemIdsDataFormat) ||
            e.Data.GetData(InternalItemIdsDataFormat) is not string raw)
        {
            return false;
        }

        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Guid.TryParse(part, out var id))
            {
                itemIds.Add(id);
            }
        }

        return itemIds.Count > 0;
    }

    private static bool TryGetDraggedItemCategoryId(DragEventArgs e, out Guid categoryId)
    {
        categoryId = Guid.Empty;
        return e.Data.GetDataPresent(InternalItemCategoryDataFormat) &&
               Guid.TryParse(e.Data.GetData(InternalItemCategoryDataFormat) as string, out categoryId);
    }

    private void UpdateCategoryDropVisual(object sender, DragEventArgs e)
    {
        if (sender is not Border border)
        {
            return;
        }

        if (border.Tag is CategoryViewModel { IsSystem: true })
        {
            e.Effects = DragDropEffects.None;
            ResetDropVisual(border);
            return;
        }

        if (TryGetDraggedCategoryId(e, out _) || TryGetDraggedItemIds(e, out _) || HasFileDrop(e))
        {
            e.Effects = DragDropEffects.Move;
            border.BorderBrush = (Brush)FindResource("SkyBrush");
            border.BorderThickness = new Thickness(1);
            border.Background = new SolidColorBrush(Color.FromRgb(238, 248, 255));
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
            ResetDropVisual(border);
        }
    }

    private void UpdateCategoryHeaderDropVisual(object sender, DragEventArgs e)
    {
        if (sender is not Border border || border.Tag is not CategoryViewModel category)
        {
            return;
        }

        if (category.IsSystem)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            ResetCategoryHeaderDropVisual(border);
            return;
        }

        // Handle the preview event before TextBox's class handlers. A read-only
        // name field otherwise rejects the drag before the header sees it.
        e.Effects = GetCategoryHeaderDropEffect(e);
        e.Handled = true;
        if (e.Effects != DragDropEffects.None)
        {
            border.BorderBrush = (Brush)FindResource("SkyBrush");
            border.BorderThickness = new Thickness(1);
            border.Background = new SolidColorBrush(Color.FromRgb(238, 248, 255));
        }
        else
        {
            ResetCategoryHeaderDropVisual(border);
        }
    }

    private static DragDropEffects GetCategoryHeaderDropEffect(DragEventArgs e)
    {
        var requestedEffect = TryGetDraggedCategoryId(e, out _) || TryGetDraggedItemId(e, out _) ||
                              TryGetDraggedItemIds(e, out _)
            ? DragDropEffects.Move
            : HasFileDrop(e) ? DragDropEffects.Move : DragDropEffects.None;
        return (e.AllowedEffects & requestedEffect) != 0
            ? requestedEffect
            : DragDropEffects.None;
    }

    private void ResetCategoryHeaderDropVisual(Border? border)
    {
        if (border is null)
        {
            return;
        }

        border.ClearValue(Border.BorderBrushProperty);
        border.ClearValue(Border.BorderThicknessProperty);
        border.SetResourceReference(Border.BackgroundProperty, "CategoryHeaderSurfaceBrush");
    }

    private void Category_DragLeave(object sender, DragEventArgs e)
    {
        ResetDropVisual(sender as Border);
    }

    private void Category_Drop(object sender, DragEventArgs e) =>
        CompleteCategoryDrop(sender, e, isHeaderDrop: false);

    private void CategoryHeader_Drop(object sender, DragEventArgs e)
    {
        // The header and category body both collect dropped files into managed
        // storage. Finish that move before WPF returns Move to Explorer.
        e.Effects = GetCategoryHeaderDropEffect(e);
        if (e.Effects == DragDropEffects.None)
        {
            e.Handled = true;
            ResetCategoryHeaderDropVisual(sender as Border);
            return;
        }

        CompleteCategoryDrop(sender, e, isHeaderDrop: true);
    }

    private void CompleteCategoryDrop(object sender, DragEventArgs e, bool isHeaderDrop)
    {
        var dropTask = HandleCategoryDropAsync(sender, e, isHeaderDrop);
        if (dropTask.IsCompleted)
        {
            dropTask.GetAwaiter().GetResult();
            return;
        }

        // OLE treats Drop as complete when the routed handler returns. Pump the
        // WPF dispatcher until the asynchronous file move finishes so Explorer
        // cannot act on a Move effect before the destination has the files.
        var frame = new DispatcherFrame();
        _ = dropTask.ContinueWith(
            _ => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        dropTask.GetAwaiter().GetResult();
    }

    private async Task HandleCategoryDropAsync(object sender, DragEventArgs e, bool isHeaderDrop)
    {
        if (sender is not Border border || border.Tag is not CategoryViewModel category)
        {
            return;
        }

        if (isHeaderDrop)
        {
            ResetCategoryHeaderDropVisual(border);
        }
        else
        {
            ResetDropVisual(border);
        }

        e.Handled = true;
        if (category.IsSystem)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        if (TryGetDraggedCategoryId(e, out var sourceCategoryId))
        {
            try
            {
                await _viewModel.MoveCategoryAsync(sourceCategoryId, category.Id);
            }
            catch (Exception ex)
            {
                ShowError("调整分类顺序失败", ex);
            }

            return;
        }

        if (TryGetDraggedItemIds(e, out var draggedItemIds))
        {
            var idsToMove = draggedItemIds
                .Where(id => category.Items.All(item => item.Id != id))
                .ToList();
            if (idsToMove.Count > 0)
            {
                try
                {
                    await _viewModel.MoveItemsToCategoryAsync(idsToMove, category);
                }
                catch (Exception ex)
                {
                    ShowError("移动所选项目失败", ex);
                }
            }

            ClearSelection();
            e.Effects = DragDropEffects.Move;
            return;
        }

        if (TryGetDraggedItemId(e, out var itemId))
        {
            if (e.Data.GetDataPresent(InternalItemCategoryDataFormat) &&
                Guid.TryParse(e.Data.GetData(InternalItemCategoryDataFormat) as string, out var sourceItemCategoryId) &&
                sourceItemCategoryId == category.Id)
            {
                var sourceItem = category.Items.FirstOrDefault(item => item.Id == itemId);
                var sourceIndex = sourceItem is null ? -1 : category.Items.IndexOf(sourceItem);
                try
                {
                    await _viewModel.ReorderItemsAsync(category, sourceIndex, category.Items.Count - 1);
                }
                catch (Exception ex)
                {
                    ShowError("调整项目顺序失败", ex);
                }

                return;
            }

            try
            {
                await _viewModel.MoveItemToCategoryAsync(itemId, category);
                ClearSelection();
            }
            catch (Exception ex)
            {
                ShowError("移动分类项目失败", ex);
            }

            return;
        }

        if (!e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] paths ||
            paths.Length == 0)
        {
            return;
        }

        try
        {
            var insertionFollowers = isHeaderDrop ? null : GetDropInsertionFollowers(border, category, e);
            var preserveOriginals = await MoveDroppedPathsWithDuplicatePromptAsync(category, paths, insertionFollowers);
            e.Effects = preserveOriginals ? DragDropEffects.Copy : DragDropEffects.Move;
        }
        catch (Exception ex)
        {
            e.Effects = DragDropEffects.Copy;
            ShowError("移动文件失败", ex);
        }
    }

    // Capture the full-order suffix before any move reloads the category. Filtered
    // grids still map their visible cards back to the underlying category order.
    private static Guid[] GetDropInsertionFollowers(Border border, CategoryViewModel category, DragEventArgs e)
    {
        var grid = FindVisualDescendant<ItemsControl>(border, control =>
            ReferenceEquals(control.DataContext, category) && ReferenceEquals(control.ItemsSource, category.VisibleItems));
        var insertionIndex = category.Items.Count;
        if (grid is not null && grid.IsVisible)
        {
            var point = e.GetPosition(grid);
            foreach (var item in category.VisibleItems)
            {
                if (grid.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement container)
                {
                    continue;
                }

                var bounds = container.TransformToAncestor(grid).TransformBounds(new Rect(container.RenderSize));
                if (point.Y < bounds.Top || (point.Y <= bounds.Bottom && point.X < bounds.Left + bounds.Width / 2))
                {
                    insertionIndex = category.Items.IndexOf(item);
                    break;
                }
            }

            // After the last visible card, insert immediately after it, even
            // when a search has hidden later items in the underlying order.
            if (insertionIndex == category.Items.Count && category.VisibleItems.Count > 0)
            {
                insertionIndex = category.Items.IndexOf(category.VisibleItems[^1]) + 1;
            }
        }

        return category.Items.Skip(insertionIndex).Select(item => item.Id).ToArray();
    }

    private async Task<bool> MoveDroppedPathsWithDuplicatePromptAsync(
        CategoryViewModel category,
        IEnumerable<string> paths,
        Guid[]? insertionFollowers)
    {
        var uniquePaths = paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var replacements = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in uniquePaths)
        {
            var duplicate = _viewModel.FindDuplicateProgramShortcut(category, path);
            if (duplicate is null)
            {
                continue;
            }

            if (!ConfirmReplaceProgramShortcut(Path.GetFileName(path)))
            {
                return true;
            }

            replacements[path] = duplicate.Id;
        }

        var preserveOriginals = false;
        var movedIds = new List<Guid>();
        var categoryId = category.Id;
        var replacementPaths = replacements.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Replacements need the existing card, so they still run one by one.
        foreach (var path in uniquePaths.Where(replacementPaths.Contains))
        {
            // Replacement reloads the view model, so never retain a category
            // instance from a previous iteration.
            category = _viewModel.Categories.First(item => item.Id == categoryId);
            var existingItemId = replacements[path];
            var existingItem = category.Items.FirstOrDefault(item => item.Id == existingItemId);
            if (existingItem is null)
            {
                preserveOriginals = true;
                continue;
            }

            if (!await _viewModel.ReplaceProgramShortcutAsync(category, existingItem, path))
            {
                preserveOriginals = true;
            }
        }

        var newPaths = uniquePaths.Where(path => !replacementPaths.Contains(path)).ToArray();
        if (newPaths.Length > 0)
        {
            category = _viewModel.Categories.First(item => item.Id == categoryId);
            var result = await _viewModel.MovePathsIntoCategoryAsync(category, newPaths);
            if (result.Failures.Count > 0)
            {
                preserveOriginals = true;
            }

            if (insertionFollowers is not null && result.Moved > 0)
            {
                var currentCategory = _viewModel.Categories.First(item => item.Id == categoryId);
                var movedPaths = newPaths
                    .Select(Path.GetFullPath)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                movedIds.AddRange(currentCategory.Items
                    .Where(item => item.Model.OriginalPath is not null &&
                                   movedPaths.Contains(Path.GetFullPath(item.Model.OriginalPath)))
                    .Select(item => item.Id));
            }
        }

        if (insertionFollowers is not null && movedIds.Count > 0)
        {
            category = _viewModel.Categories.First(item => item.Id == categoryId);
            var movedSet = movedIds.ToHashSet();
            var anchorId = insertionFollowers.FirstOrDefault(id => !movedSet.Contains(id) &&
                category.Items.Any(item => item.Id == id));
            try
            {
                foreach (var movedId in movedIds)
                {
                    var sourceIndex = category.Items.ToList().FindIndex(item => item.Id == movedId);
                    var anchorIndex = category.Items.ToList().FindIndex(item => item.Id == anchorId);
                    var targetIndex = anchorIndex < 0 ? category.Items.Count - 1 :
                        anchorIndex - (sourceIndex < anchorIndex ? 1 : 0);
                    await _viewModel.ReorderItemsAsync(category, sourceIndex, targetIndex);
                }
            }
            catch (Exception ex)
            {
                // Files are already moved; the reorder method restores the last
                // persisted order on failure. Do not report the move as undone.
                ShowError("文件已移动，但调整项目顺序失败", ex);
            }
        }

        return preserveOriginals;
    }

    private bool ConfirmReplaceProgramShortcut(string shortcutName)
    {
        var dialog = new Window
        {
            Title = "替换同名程序",
            Owner = this,
            Width = 400,
            SizeToContent = SizeToContent.Height,
            MinHeight = 150,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.ToolWindow,
            Background = System.Windows.SystemColors.WindowBrush
        };

        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock
        {
            Text = $"检测到相同程序“{shortcutName}”。是否替换当前分类中的程序文件？",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 20)
        });

        var buttons = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        var replaceButton = new Button
        {
            Content = "替换",
            IsDefault = true,
            MinWidth = 84,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0)
        };
        replaceButton.Click += (_, _) => dialog.DialogResult = true;
        var cancelButton = new Button
        {
            Content = "取消",
            IsCancel = true,
            MinWidth = 84,
            Padding = new Thickness(14, 6, 14, 6)
        };

        buttons.Children.Add(replaceButton);
        buttons.Children.Add(cancelButton);
        content.Children.Add(buttons);
        dialog.Content = content;

        return dialog.ShowDialog() == true;
    }

    private async void FileCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DesktopItemViewModel item)
        {
            return;
        }

        var itemNameTextBox = FindAncestor<TextBox>(e.OriginalSource as DependencyObject);
        if (itemNameTextBox?.Tag is DesktopItemViewModel nameItem && ReferenceEquals(nameItem, item))
        {
            if (!itemNameTextBox.IsReadOnly)
            {
                _dragCandidate = null;
                e.Handled = true;
                return;
            }

            if (e.ClickCount >= 2)
            {
                BeginItemNameEdit(itemNameTextBox);
                _dragCandidate = null;
                e.Handled = true;
                return;
            }
        }

        if (e.ClickCount == 1 && item.CanReorder && !_viewModel.IsSmartMode)
        {
            _dragCandidate = item;
            _dragStartPoint = e.GetPosition(this);
            return;
        }

        _dragCandidate = null;
        if (e.ClickCount != 2)
        {
            return;
        }

        try
        {
            await _viewModel.OpenItemAsync(item);
        }
        catch (Exception ex)
        {
            ShowError("打开文件失败", ex);
        }
    }

    private void FileCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        if (_pendingSelectionCollapse is { } collapseItem && !_selectionDragStarted &&
            _selectedItems.Contains(collapseItem))
        {
            SetSelectedItem(collapseItem);
        }

        _pendingSelectionCollapse = null;
        _selectionDragStarted = false;
    }

    private async void MainWindow_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var border = FindAncestor<Border>(e.OriginalSource as DependencyObject);
        if (border?.Tag is not DesktopItemViewModel item)
        {
            return;
        }

        if (!_selectedItems.Contains(item))
        {
            SetSelectedItem(item);
        }

        e.Handled = true;

        // GetCursorPos returns physical screen pixels, which is the coordinate
        // space expected by TrackPopupMenuEx even when the panel is per-monitor
        // DPI scaled or hosted as a WorkerW child.
        var screenPoint = border.PointToScreen(e.GetPosition(border));
        var screenX = (int)Math.Round(screenPoint.X);
        var screenY = (int)Math.Round(screenPoint.Y);
        if (GetCursorPos(out var cursorPoint))
        {
            screenX = cursorPoint.X;
            screenY = cursorPoint.Y;
        }

        var itemPath = item.Path;
        var existedBefore = IsFileSystemPathPresent(itemPath);
        var shown = _shell.ShowContextMenu(
            itemPath,
            new WindowInteropHelper(this).Handle,
            screenX,
            screenY);
        if (!shown)
        {
            e.Handled = false;
            return;
        }

        if (existedBefore && !IsFileSystemPathPresent(itemPath))
        {
            try
            {
                await _viewModel.RemoveDeletedItemsAsync(new[] { itemPath });
                SetSelectedItem(null);
            }
            catch (Exception ex)
            {
                ShowError("清理已删除项目失败", ex);
            }
        }
    }

    private void FileCard_DragEnter(object sender, DragEventArgs e) =>
        UpdateFileCardDropVisual(sender, e);

    private void FileCard_DragOver(object sender, DragEventArgs e) =>
        UpdateFileCardDropVisual(sender, e);

    private void FileCard_DragLeave(object sender, DragEventArgs e)
    {
        ResetFileCardDropVisual(sender as Border);
    }

    private void UpdateFileCardDropVisual(object sender, DragEventArgs e)
    {
        if (_viewModel.IsSmartMode)
        {
            e.Effects = DragDropEffects.None;
            ResetFileCardDropVisual(sender as Border);
            return;
        }

        if (sender is not Border border || border.Tag is not DesktopItemViewModel targetItem ||
            !TryGetDraggedItemId(e, out var sourceItemId) ||
            !TryGetDraggedItemCategoryId(e, out var sourceCategoryId) ||
            sourceCategoryId != targetItem.Model.CategoryId)
        {
            e.Effects = DragDropEffects.None;
            ResetFileCardDropVisual(sender as Border);
            return;
        }

        e.Effects = DragDropEffects.Move;
        border.BorderBrush = (Brush)FindResource("SkyBrush");
        border.BorderThickness = new Thickness(1);
        border.Background = new SolidColorBrush(Color.FromRgb(238, 248, 255));
        e.Handled = true;
    }

    private async void FileCard_Drop(object sender, DragEventArgs e)
    {
        if (_viewModel.IsSmartMode)
        {
            ResetFileCardDropVisual(sender as Border);
            e.Handled = true;
            return;
        }

        if (sender is not Border border || border.Tag is not DesktopItemViewModel targetItem ||
            !TryGetDraggedItemId(e, out var sourceItemId) ||
            !TryGetDraggedItemCategoryId(e, out var sourceCategoryId) ||
            sourceCategoryId != targetItem.Model.CategoryId)
        {
            ResetFileCardDropVisual(sender as Border);
            return;
        }

        ResetFileCardDropVisual(border);
        e.Handled = true;
        if (sourceItemId == targetItem.Id)
        {
            return;
        }

        var category = _viewModel.Categories.FirstOrDefault(itemCategory => itemCategory.Id == targetItem.Model.CategoryId);
        var sourceItem = category?.Items.FirstOrDefault(item => item.Id == sourceItemId);
        var targetIndex = category?.Items.IndexOf(targetItem) ?? -1;
        var sourceIndex = sourceItem is null || category is null ? -1 : category.Items.IndexOf(sourceItem);
        if (category is null || sourceIndex < 0 || targetIndex < 0)
        {
            return;
        }

        try
        {
            await _viewModel.ReorderItemsAsync(category, sourceIndex, targetIndex);
        }
        catch (Exception ex)
        {
            ShowError("调整项目顺序失败", ex);
        }
    }

    private async void FileCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (_viewModel.IsSmartMode || _dragCandidate is null || !_dragCandidate.CanReorder || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var item = _dragCandidate;
        _dragCandidate = null;
        if (item.IsMissing || (!File.Exists(item.Path) && !Directory.Exists(item.Path)))
        {
            return;
        }

        _pendingSelectionCollapse = null;
        _selectionDragStarted = true;
        var dragItems = _selectedItems.Count > 1 && _selectedItems.Contains(item)
            ? _selectedItems
                .Where(entry => entry.CanReorder && !entry.IsMissing && IsFileSystemPathPresent(entry.Path))
                .ToList()
            : new List<DesktopItemViewModel>();
        if (dragItems.Count == 0)
        {
            dragItems.Add(item);
        }

        var paths = dragItems.Select(entry => Path.GetFullPath(entry.Path)).Distinct().ToArray();
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, paths);
        if (dragItems.Count == 1)
        {
            data.SetData(InternalItemDataFormat, dragItems[0].Id.ToString("D"));
            data.SetData(InternalItemCategoryDataFormat, dragItems[0].Model.CategoryId.ToString("D"));
        }
        else
        {
            data.SetData(
                InternalItemIdsDataFormat,
                string.Join(";", dragItems.Select(entry => entry.Id.ToString("D"))));
        }

        try
        {
            var effect = DragDrop.DoDragDrop(
                (DependencyObject)sender,
                data,
                DragDropEffects.Move);

            if (effect == DragDropEffects.Move && IsDesktopDropTarget())
            {
                if (dragItems.Count > 1)
                {
                    await _viewModel.MoveItemsToDesktopAsync(dragItems);
                }
                else
                {
                    await _viewModel.MoveItemToDesktopAsync(dragItems[0]);
                }

                ClearSelection();
            }
        }
        catch (Exception ex)
        {
            ShowError(dragItems.Count > 1 ? "移动所选项目到桌面失败" : "移动项目到桌面失败", ex);
        }

        e.Handled = true;
    }

    private static bool IsDesktopDropTarget()
    {
        if (!GetCursorPos(out var point))
        {
            return false;
        }

        var windowHandle = WindowFromPoint(point);
        if (windowHandle == IntPtr.Zero)
        {
            return false;
        }

        var className = new StringBuilder(64);
        if (GetClassName(windowHandle, className, className.Capacity) == 0)
        {
            return false;
        }

        return className.ToString() is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "SysListView32";
    }

    private void Lock_Click(object sender, RoutedEventArgs e) =>
        ApplyLockedState(!_locked);

    private async void Transparency_Click(object sender, RoutedEventArgs e)
    {
        await SetTransparencyModeAsync(!_transparentMode);
    }

    private async Task SetTransparencyModeAsync(bool transparent)
    {
        var previousValue = _transparentMode;
        _transparentMode = transparent;
        ApplyAppearance(_transparentMode);

        try
        {
            await _backend.Settings.SaveAsync(TransparentModeSettingKey, _transparentMode);
        }
        catch (Exception ex)
        {
            _transparentMode = previousValue;
            ApplyAppearance(_transparentMode);
            ShowError("保存显示样式失败", ex);
        }

        SyncSettingsControls();
    }

    private void ApplyAppearance(bool transparent)
    {
        SetAppearanceBrush("ShellSurfaceBrush", transparent ? Colors.Transparent : Colors.White);
        SetAppearanceBrush("ShellBorderBrush", transparent
            ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)
            : Color.FromRgb(0xD7, 0xE8, 0xF6));
        SetAppearanceBrush("TitlePrimaryBrush", transparent
            ? Colors.White
            : Color.FromRgb(0x0B, 0x24, 0x47));
        SetAppearanceBrush("TitleSecondaryBrush", transparent
            ? Colors.White
            : Color.FromRgb(0x58, 0x69, 0x81));
        SetAppearanceBrush("ActionBrush", transparent
            ? Colors.White
            : Color.FromRgb(0x12, 0x6F, 0xF7));
        SetAppearanceBrush("CategoryMetaBrush", transparent
            ? Colors.White
            : Color.FromRgb(0x58, 0x69, 0x81));
        SetAppearanceBrush("ContentPrimaryBrush", transparent
            ? Colors.White
            : Color.FromRgb(0x0B, 0x24, 0x47));
        SetAppearanceBrush("CategorySurfaceBrush", transparent
            ? Color.FromArgb(0x2E, 0xFC, 0xFE, 0xFF)
            : Color.FromRgb(0xF5, 0xFA, 0xFE));
        SetAppearanceBrush("CategoryHeaderSurfaceBrush", transparent
            ? Color.FromArgb(0x2E, 0xFC, 0xFE, 0xFF)
            : Color.FromRgb(0xF5, 0xFA, 0xFE));
        SetAppearanceBrush("CategoryBorderBrush", transparent
            ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)
            : Colors.Transparent);
        // The mode switch and the search field read as filled control strips,
        // so the window does not stack a second and third outline under its own
        // frame. Category groups rely on their tint alone in the opaque theme.
        SetAppearanceBrush("ModeTrackSurfaceBrush", transparent
            ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)
            : Color.FromRgb(0xE7, 0xF0, 0xFA));
        SetAppearanceBrush("SearchFieldSurfaceBrush", transparent
            ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)
            : Color.FromRgb(0xF2, 0xF7, 0xFD));
        // File objects stay lightweight in both appearances: show only the
        // icon and label without an individual tile background or outline.
        SetAppearanceBrush("FileItemSurfaceBrush", Colors.Transparent);
        SetAppearanceBrush("FileItemBorderBrush", Colors.Transparent);
        SetAppearanceBrush("NewCategorySurfaceBrush", transparent
            ? Color.FromArgb(0x33, 0xFC, 0xFE, 0xFF)
            : Color.FromRgb(0xEE, 0xF8, 0xFF));
        SetAppearanceBrush("NewCategoryBorderBrush", transparent
            ? Colors.Transparent
            : Color.FromRgb(0x79, 0xB8, 0xF8));
        // Keep the settings dialog opaque so the desktop wallpaper never
        // shows through it, even when the main panel uses transparent mode.
        SetAppearanceBrush("SettingsDialogSurfaceBrush", Colors.White);
        SetAppearanceBrush("SettingsDialogBorderBrush", transparent
            ? Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)
            : Color.FromRgb(0xD9, 0xE8, 0xF5));
        // 设置弹窗始终是白色不透明底；分组卡片也使用同一白底，
        // 靠细边框和分割线区分区域，避免在白色弹窗里再叠一层浅蓝底。
        SetAppearanceBrush("SettingsItemSurfaceBrush", Colors.White);
        SetAppearanceBrush("SettingsItemBorderBrush", transparent
            ? Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)
            : Color.FromRgb(0xE1, 0xEC, 0xF6));
        SetAppearanceBrush("SettingsRowDividerBrush", Color.FromRgb(0xE3, 0xEE, 0xF9));
        SetAppearanceBrush("SettingsActionSurfaceBrush", transparent
            ? Color.FromArgb(0x33, 0xEE, 0xF8, 0xFF)
            : Color.FromRgb(0xEE, 0xF8, 0xFF));
        SetAppearanceBrush("SettingsActionBorderBrush", transparent
            ? Color.FromArgb(0x80, 0xA9, 0xD3, 0xFA)
            : Color.FromRgb(0xA9, 0xD3, 0xFA));
        Resources["CategoryBorderThickness"] = new Thickness(transparent ? 1 : 0);
        Resources["FileItemBorderThickness"] = new Thickness(0);
        Resources["NewCategoryBorderThickness"] = new Thickness(transparent ? 0 : 1);

        TransparencyButton.ToolTip = transparent ? "切换为白色显示" : "切换为透明显示";
        TransparencyButton.Foreground = (Brush)FindResource("TitleSecondaryBrush");
    }

    private void SetAppearanceBrush(string key, Color color)
    {
        Resources[key] = new SolidColorBrush(color);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        ApplyPanelCollapsed(!_isPanelCollapsed);
    }

    private void ApplyPanelCollapsed(bool collapsed, bool restoreExpandedHeight = true)
    {
        _isPanelCollapsed = collapsed;
        SettingsOverlay.Visibility = Visibility.Collapsed;

        if (collapsed)
        {
            _expandedHeight = Math.Max(430, ActualHeight > 0 ? ActualHeight : Height);
            WorkspaceBody.Visibility = Visibility.Collapsed;
            MinHeight = 56;
            Height = 56;
            MinimizeIconPath.Data = (Geometry)FindResource("IconRestore");
            MinimizeButton.ToolTip = "展开组件";
            SetResizeHandlesEnabled(false);
        }
        else
        {
            WorkspaceBody.Visibility = Visibility.Visible;
            MinHeight = 430;
            if (restoreExpandedHeight)
            {
                Height = Math.Max(MinHeight, _expandedHeight);
            }

            MinimizeIconPath.Data = (Geometry)FindResource("IconMinimize");
            MinimizeButton.ToolTip = "折叠为标题栏";
            SetResizeHandlesEnabled(!_locked);
        }

        ScheduleLayoutSave();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        // Refresh the dialog resources when it is opened so the preview always
        // follows the current appearance mode, including after an external
        // settings reload or a long-lived desktop-component session.
        ApplyAppearance(_transparentMode);
        SettingsOverlay.Visibility = Visibility.Visible;
        SyncSettingsControls();
        AboutVersionText.Text = $"版本 {GetCurrentVersion()}";
        if (!CheckUpdatesButton.IsEnabled)
        {
            UpdateStatusText.Text = "正在检查…";
            UpdateStatusText.Visibility = Visibility.Visible;
        }
    }

    private void SettingsOverlay_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (SettingsDialog is null || e.NewSize.Width <= 0)
        {
            return;
        }

        // Keep the dialog exactly centered inside the same content area as the
        // desktop component. The overlay has symmetric padding, so the dialog
        // width must match the available inner width after that padding.
        SettingsDialog.Width = Math.Max(0, e.NewSize.Width - SettingsOverlay.Padding.Left - SettingsOverlay.Padding.Right);
    }

    private void ShellContent_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ShellContent is null || ShellFrame is null || e.NewSize.Width <= 0 || e.NewSize.Height <= 0)
        {
            return;
        }

        // A Border only rounds its own background; it does not clip children.
        // Mask all state layers (settings dim, marquee, hover tints and future
        // overlays) with the same inner 17 DIP silhouette as the normal shell.
        // OpacityMask is used instead of Clip so resize handles keep their full
        // hit area in the corners.
        var rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
        var innerRadius = Math.Max(0, ShellFrame.CornerRadius.TopLeft - ShellFrame.BorderThickness.Left);
        var maskGeometry = new RectangleGeometry(rect, innerRadius, innerRadius);
        var maskDrawing = new GeometryDrawing(System.Windows.Media.Brushes.White, null, maskGeometry);
        ShellContent.OpacityMask = new DrawingBrush(maskDrawing)
        {
            Stretch = Stretch.Fill,
            Viewbox = rect,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = rect,
            ViewportUnits = BrushMappingMode.Absolute
        };
    }

    private void SettingsClose_Click(object sender, RoutedEventArgs e) =>
        SettingsOverlay.Visibility = Visibility.Collapsed;

    private void AboutGitHub_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/Ronnie-Jiao/DeskZone")
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // Opening the browser is best-effort; the About card stays usable.
        }
    }

    private void FeedbackEmail_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("mailto:support@lumaforge.cn")
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // Opening the mail client is best-effort; the address stays visible.
        }
    }

    private void ApplyAutoUpdateCheckState(bool checkImmediately)
    {
        if (!_autoCheckUpdates)
        {
            _updateCheckTimer.Stop();
            return;
        }

        if (!_updateCheckTimer.IsEnabled)
        {
            _updateCheckTimer.Start();
        }

        if (checkImmediately)
        {
            _ = CheckUpdatesAsync(showProgress: false);
        }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        await CheckUpdatesAsync(showProgress: true);
    }

    private async Task CheckUpdatesAsync(bool showProgress)
    {
        if (_isCheckingUpdates)
        {
            return;
        }

        _isCheckingUpdates = true;
        CheckUpdatesButton.IsEnabled = false;
        DownloadUpdateButton.Visibility = Visibility.Collapsed;
        if (showProgress)
        {
            UpdateStatusText.Visibility = Visibility.Visible;
            UpdateStatusText.Text = "正在检查…";
        }
        else
        {
            UpdateStatusText.Visibility = Visibility.Collapsed;
        }
        try
        {
            using var response = await UpdateHttpClient.GetAsync(UpdateManifestUri);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync();
            var manifest = await JsonSerializer.DeserializeAsync<UpdateManifest>(stream,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (manifest is null || !Version.TryParse(manifest.Version, out var remoteVersion) ||
                !Uri.TryCreate(manifest.DownloadUrl, UriKind.Absolute, out var downloadUri) ||
                downloadUri.Scheme is not ("http" or "https") ||
                string.IsNullOrWhiteSpace(manifest.Sha256) || manifest.Sha256.Length != 64)
            {
                throw new InvalidDataException("更新清单格式无效。");
            }

            manifest.DownloadUrl = downloadUri.AbsoluteUri;
            var currentVersion = Version.Parse(GetCurrentVersion());
            if (remoteVersion > currentVersion)
            {
                _availableUpdate = manifest;
                UpdateStatusText.Text = $"发现新版本 {remoteVersion}：{manifest.Notes}";
                UpdateStatusText.Visibility = Visibility.Visible;
                DownloadUpdateButton.Visibility = Visibility.Visible;
                NotifyUpdateAvailable(remoteVersion, showProgress);
            }
            else
            {
                _availableUpdate = null;
                _notifiedUpdateVersion = null;
                UpdateStatusText.Text = $"已是最新版本（{currentVersion}）";
                UpdateStatusText.Visibility = Visibility.Visible;
            }
        }
        catch (Exception)
        {
            _availableUpdate = null;
            UpdateStatusText.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _isCheckingUpdates = false;
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void NotifyUpdateAvailable(Version remoteVersion, bool userInitiated)
    {
        var versionText = remoteVersion.ToString();
        if (string.Equals(_notifiedUpdateVersion, versionText, StringComparison.Ordinal))
        {
            return;
        }

        _notifiedUpdateVersion = versionText;
        if (userInitiated)
        {
            // 手动检查的结果已经显示在设置页，不再重复弹托盘提示。
            return;
        }

        try
        {
            _trayIcon?.ShowBalloonTip(
                6000,
                "DeskZone 有新版本",
                $"发现新版本 {versionText}，打开设置即可下载更新。",
                Forms.ToolTipIcon.Info);
        }
        catch
        {
            // 托盘气泡只是提醒，失败不影响后台检查结果。
        }
    }

    private async void DownloadUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            return;
        }

        var manifest = _availableUpdate;
        DownloadUpdateButton.IsEnabled = false;
        UpdateStatusText.Visibility = Visibility.Visible;
        UpdateStatusText.Text = "正在下载更新…";
        try
        {
            var updateDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DeskZone",
                "updates");
            Directory.CreateDirectory(updateDirectory);
            var safeVersion = string.Concat(manifest.Version.Where(char.IsLetterOrDigit).Take(32));
            var installerPath = Path.Combine(updateDirectory, $"DeskZone-Setup-{safeVersion}.exe");
            var partialPath = installerPath + ".download";

            using (var response = await UpdateDownloadClient.GetAsync(manifest.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync();
                await using var destination = new FileStream(
                    partialPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    useAsync: true);
                await source.CopyToAsync(destination);
            }

            string actualHash;
            await using (var installer = File.OpenRead(partialPath))
            {
                var hash = await SHA256.HashDataAsync(installer);
                actualHash = Convert.ToHexString(hash);
            }

            if (!string.Equals(actualHash, manifest.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(partialPath);
                throw new InvalidDataException("更新安装包校验失败，已删除下载文件。请稍后重试。");
            }

            File.Move(partialPath, installerPath, overwrite: true);
            UpdateStatusText.Text = "安装包校验通过，正在启动安装程序…";
            Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"下载更新失败：{ex.Message}";
            AppLog.Error("下载更新失败", ex);
        }
        finally
        {
            DownloadUpdateButton.IsEnabled = true;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // The next download overwrites the partial file.
        }
    }

    private static string GetCurrentVersion() =>
        Assembly.GetEntryAssembly()?.GetName().Version is { } version
            ? $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}"
            : "1.2.1";

    private sealed class UpdateManifest
    {
        public string Version { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
        public string Notes { get; set; } = string.Empty;
    }

    private void SettingsLockPosition_Click(object sender, RoutedEventArgs e)
    {
        if (!_applyingSettings && sender is System.Windows.Controls.CheckBox toggle)
        {
            ApplyLockedState(toggle.IsChecked == true);
            SyncSettingsControls();
        }
    }

    private async void SettingsTransparency_Click(object sender, RoutedEventArgs e)
    {
        if (_applyingSettings || sender is not System.Windows.Controls.CheckBox toggle)
        {
            return;
        }

        await SetTransparencyModeAsync(toggle.IsChecked == true);
    }

    private async void SettingsCloseToTray_Click(object sender, RoutedEventArgs e)
    {
        if (_applyingSettings || sender is not System.Windows.Controls.CheckBox toggle)
        {
            return;
        }

        _closeToTray = toggle.IsChecked == true;
        try
        {
            await _backend.Settings.SaveAsync(CloseToTraySettingKey, _closeToTray);
        }
        catch (Exception ex)
        {
            ShowError("保存关闭行为失败", ex);
        }

        SyncSettingsControls();
    }

    private async void SettingsStartWithWindows_Click(object sender, RoutedEventArgs e)
    {
        if (_applyingSettings || sender is not System.Windows.Controls.CheckBox toggle)
        {
            return;
        }

        var requestedValue = toggle.IsChecked == true;
        var previousValue = _startWithWindows;
        try
        {
            SetWindowsStartupRegistration(requestedValue);
            await _backend.Settings.SaveAsync(StartWithWindowsSettingKey, requestedValue);
            _startWithWindows = requestedValue;
        }
        catch (Exception ex)
        {
            try
            {
                SetWindowsStartupRegistration(previousValue);
            }
            catch
            {
                // The original error is the useful one to show to the user.
            }

            _startWithWindows = previousValue;
            ShowError("设置开机自动启动失败", ex);
        }

        SyncSettingsControls();
    }

    private async void SettingsAutoCheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_applyingSettings || sender is not System.Windows.Controls.CheckBox toggle)
        {
            return;
        }

        var requestedValue = toggle.IsChecked == true;
        try
        {
            await _backend.Settings.SaveAsync(AutoCheckUpdatesSettingKey, requestedValue);
        }
        catch (Exception ex)
        {
            ShowError("保存更新检查设置失败", ex);
            SyncSettingsControls();
            return;
        }

        _autoCheckUpdates = requestedValue;
        SyncSettingsControls();
        ApplyAutoUpdateCheckState(checkImmediately: _autoCheckUpdates);
    }

    private void SettingsOpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _backend.Paths.RootDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowError("打开数据文件夹失败", ex);
        }
    }

    private async void SettingsExportCategories_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择导出位置",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var result = await _backend.CategoryFolderExport.ExportAsync(dialog.FolderName);
            MessageBox.Show(
                this,
                $"已导出 {result.ExportedCategoryCount} 个分类、{result.ExportedItemCount} 个项目。\n\n导出位置：\n{result.OutputDirectory}\n\n每个自定义分类对应一个同名文件夹；最近打开等系统分类不重复导出。",
                "导出完成",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError("导出分类文件失败", ex);
        }
    }

    private async void SettingsBackupData_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfSaveFileDialog
        {
            Title = "备份分类与设置",
            Filter = "DeskZone 数据文件 (*.deskzone.zip)|*.deskzone.zip|ZIP 文件 (*.zip)|*.zip",
            DefaultExt = ".deskzone.zip",
            AddExtension = true,
            FileName = $"DeskZone-分类与设置-{DateTime.Now:yyyyMMdd-HHmmss}.deskzone.zip",
            OverwritePrompt = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            await _backend.DataTransfer.ExportAsync(dialog.FileName);
            MessageBox.Show(
                this,
                "分类、最近打开记录和应用设置已备份。\n\n真实文件不在备份包内；它们仍保留在原位置或 DeskZone 收纳目录中。",
                "备份完成",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError("备份数据失败", ex);
        }
    }

    private async void SettingsImportData_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "导入 DeskZone 数据",
            Filter = "DeskZone 数据文件 (*.deskzone.zip;*.zip)|*.deskzone.zip;*.zip|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var confirm = MessageBox.Show(
            this,
            "导入会替换当前分类、快捷方式引用、布局和应用设置。导入前会自动备份当前数据，是否继续？",
            "确认导入数据",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await _backend.DataTransfer.ImportAsync(dialog.FileName);
            await _backend.Initializer.InitializeAsync();
            await ApplyImportedStateAsync();

            SettingsOverlay.Visibility = Visibility.Collapsed;
            MessageBox.Show(
                this,
                "数据已导入并生效。原有数据已在本地备份中保留。",
                "导入完成",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError("导入数据失败，原有数据可能未被修改", ex);
        }
    }

    private async Task ApplyImportedStateAsync()
    {
        var savedTransparentMode = await _backend.Settings.LoadAsync<bool?>(TransparentModeSettingKey);
        _transparentMode = savedTransparentMode ?? _transparentMode;
        ApplyAppearance(_transparentMode);

        var savedCloseToTray = await _backend.Settings.LoadAsync<bool?>(CloseToTraySettingKey);
        _closeToTray = savedCloseToTray ?? _closeToTray;
        await RestoreStartWithWindowsPreferenceAsync();

        var savedAutoCheckUpdates = await _backend.Settings.LoadAsync<bool?>(AutoCheckUpdatesSettingKey);
        _autoCheckUpdates = savedAutoCheckUpdates ?? _autoCheckUpdates;
        ApplyAutoUpdateCheckState(checkImmediately: false);

        var panel = await _backend.Layout.GetPanelAsync(PanelId);
        if (panel is not null)
        {
            _applyingLayout = true;
            try
            {
                Width = Math.Max(MinWidth, panel.WidthDip);
                Height = Math.Max(430, panel.HeightDip);
                _expandedHeight = Height;
                Left = panel.LeftDip;
                Top = panel.TopDip;
                _panelCreatedAt = panel.CreatedAt;
                ApplyLockedState(panel.IsLocked, scheduleSave: false);
                ApplyPanelCollapsed(panel.IsCollapsed, restoreExpandedHeight: false);
            }
            finally
            {
                _applyingLayout = false;
            }
        }

        await _viewModel.ReloadFromStorageAsync();
        SyncSettingsControls();
        EnsureDesktopAttachment();
    }

    private async void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_closeToTray)
        {
            await HideToTrayAsync();
        }
        else
        {
            ExitFromTray();
        }
    }

    private void SyncSettingsControls()
    {
        if (SettingsOverlay is null)
        {
            return;
        }

        _applyingSettings = true;
        try
        {
            SettingsLockPositionToggle.IsChecked = _locked;
            SettingsTransparencyToggle.IsChecked = _transparentMode;
            SettingsCloseToTrayToggle.IsChecked = _closeToTray;
            SettingsStartWithWindowsToggle.IsChecked = _startWithWindows;
            SettingsAutoCheckUpdatesToggle.IsChecked = _autoCheckUpdates;
        }
        finally
        {
            _applyingSettings = false;
        }
    }

    private async Task RestoreStartWithWindowsPreferenceAsync()
    {
        var savedValue = await _backend.Settings.LoadAsync<bool?>(StartWithWindowsSettingKey);
        if (savedValue is null)
        {
            _startWithWindows = IsWindowsStartupRegistered();
            return;
        }

        try
        {
            SetWindowsStartupRegistration(savedValue.Value);
            _startWithWindows = savedValue.Value;
        }
        catch
        {
            // A stale or manually edited startup entry should not prevent DeskZone
            // from opening. Keep the setting UI aligned with the actual registry state.
            _startWithWindows = IsWindowsStartupRegistered();
        }
    }

    private static bool IsWindowsStartupRegistered()
    {
        using var startupKey = Registry.CurrentUser.OpenSubKey(WindowsStartupRegistryPath, writable: false);
        return startupKey?.GetValue(WindowsStartupRegistryValueName) is string command &&
            !string.IsNullOrWhiteSpace(command);
    }

    private static void SetWindowsStartupRegistration(bool enabled)
    {
        if (!enabled)
        {
            using var existingKey = Registry.CurrentUser.OpenSubKey(WindowsStartupRegistryPath, writable: true);
            existingKey?.DeleteValue(WindowsStartupRegistryValueName, throwOnMissingValue: false);
            return;
        }

        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathFullyQualified(executablePath))
        {
            throw new InvalidOperationException("无法确定 DeskZone 的可执行文件路径。");
        }

        using var startupKey = Registry.CurrentUser.CreateSubKey(WindowsStartupRegistryPath, writable: true)
            ?? throw new InvalidOperationException("无法访问 Windows 的开机启动配置。");
        startupKey.SetValue(
            WindowsStartupRegistryValueName,
            $"\"{executablePath}\"",
            RegistryValueKind.String);
    }

    private void ApplyLockedState(bool locked, bool scheduleSave = true)
    {
        _locked = locked;
        LockIconPath.Data = (Geometry)FindResource(locked ? "IconLockOpen" : "IconLockClosed");
        LockButton.ToolTip = locked ? "解锁位置" : "锁定位置";
        ApplyResizeMode();

        if (scheduleSave)
        {
            ScheduleLayoutSave();
        }
    }

    private void ApplyResizeMode()
    {
        var canResize = !_locked;
        ResizeMode = canResize ? ResizeMode.CanResize : ResizeMode.NoResize;
        SetResizeHandlesEnabled(canResize);
    }

    private void SetResizeHandlesEnabled(bool enabled)
    {
        var visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        foreach (var handle in new Thumb[]
                 {
                     ResizeTopThumb,
                     ResizeBottomThumb,
                     ResizeLeftThumb,
                     ResizeRightThumb,
                     ResizeTopLeftThumb,
                     ResizeTopRightThumb,
                     ResizeBottomLeftThumb,
                     ResizeThumb
                 })
        {
            handle.Visibility = visibility;
            handle.IsEnabled = enabled;
        }
    }

    private void ResizeTopThumb_DragDelta(object sender, DragDeltaEventArgs e) =>
        ResizeWindow(e.HorizontalChange, e.VerticalChange, resizeLeft: false, resizeTop: true, resizeRight: false, resizeBottom: false);

    private void ResizeBottomThumb_DragDelta(object sender, DragDeltaEventArgs e) =>
        ResizeWindow(e.HorizontalChange, e.VerticalChange, resizeLeft: false, resizeTop: false, resizeRight: false, resizeBottom: true);

    private void ResizeLeftThumb_DragDelta(object sender, DragDeltaEventArgs e) =>
        ResizeWindow(e.HorizontalChange, e.VerticalChange, resizeLeft: true, resizeTop: false, resizeRight: false, resizeBottom: false);

    private void ResizeRightThumb_DragDelta(object sender, DragDeltaEventArgs e) =>
        ResizeWindow(e.HorizontalChange, e.VerticalChange, resizeLeft: false, resizeTop: false, resizeRight: true, resizeBottom: false);

    private void ResizeTopLeftThumb_DragDelta(object sender, DragDeltaEventArgs e) =>
        ResizeWindow(e.HorizontalChange, e.VerticalChange, resizeLeft: true, resizeTop: true, resizeRight: false, resizeBottom: false);

    private void ResizeTopRightThumb_DragDelta(object sender, DragDeltaEventArgs e) =>
        ResizeWindow(e.HorizontalChange, e.VerticalChange, resizeLeft: false, resizeTop: true, resizeRight: true, resizeBottom: false);

    private void ResizeBottomLeftThumb_DragDelta(object sender, DragDeltaEventArgs e) =>
        ResizeWindow(e.HorizontalChange, e.VerticalChange, resizeLeft: true, resizeTop: false, resizeRight: false, resizeBottom: true);

    private void ResizeThumb_DragDelta(object sender, DragDeltaEventArgs e) =>
        ResizeWindow(e.HorizontalChange, e.VerticalChange, resizeLeft: false, resizeTop: false, resizeRight: true, resizeBottom: true);

    private void ResizeWindow(
        double horizontalChange,
        double verticalChange,
        bool resizeLeft,
        bool resizeTop,
        bool resizeRight,
        bool resizeBottom)
    {
        if (_locked)
        {
            return;
        }

        var currentWidth = double.IsNaN(Width) ? ActualWidth : Width;
        var currentHeight = double.IsNaN(Height) ? ActualHeight : Height;

        if (resizeLeft)
        {
            var resizedWidth = Math.Max(MinWidth, currentWidth - horizontalChange);
            Left += currentWidth - resizedWidth;
            Width = resizedWidth;
        }
        else if (resizeRight)
        {
            Width = Math.Max(MinWidth, currentWidth + horizontalChange);
        }

        if (resizeTop)
        {
            var resizedHeight = Math.Max(MinHeight, currentHeight - verticalChange);
            Top += currentHeight - resizedHeight;
            Height = resizedHeight;
        }
        else if (resizeBottom)
        {
            Height = Math.Max(MinHeight, currentHeight + verticalChange);
        }
    }

    private void EnsureDesktopAttachment()
    {
        if (!_desktopPinned)
        {
            ShowInTaskbar = true;
            Opacity = StablePanelOpacity;
            IsHitTestVisible = true;
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        Topmost = false;
        // Keep the WPF window out of the global topmost band. The native host
        // owns its desktop-layer placement so ordinary applications can cover it.
        EnsureWindowVisible();
        var attached = _desktopHost.IsAttached(handle);
        if (!attached)
        {
            attached = _desktopHost.TryAttach(handle) && _desktopHost.IsAttached(handle);
        }

        ShowInTaskbar = !attached;
        Opacity = StablePanelOpacity;
        IsHitTestVisible = true;
        if (attached)
        {
            return;
        }

        _ = SetWindowPos(
            handle,
            HwndBottom,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder | SwpShowWindow);
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized)
        {
            _userRequestedMinimize = false;
            return;
        }

        ScheduleDesktopWindowRestore();
    }

    private void ScheduleDesktopWindowRestore()
    {
        if (!_desktopPinned || _userRequestedMinimize || _desktopRestorePending)
        {
            return;
        }

        _desktopRestorePending = true;
        _desktopRestoreTimer.Stop();
        _desktopRestoreTimer.Start();
    }

    private void RestoreDesktopPinnedWindow()
    {
        _desktopRestoreTimer.Stop();
        _desktopRestorePending = false;

        if (!_desktopPinned || _userRequestedMinimize)
        {
            return;
        }

        EnsureDesktopAttachment();
    }

    private void EnsureWindowVisible()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        if (!IsVisible)
        {
            Show();
        }
    }

    private void ScheduleLayoutSave()
    {
        if (_applyingLayout || !IsLoaded)
        {
            return;
        }

        _layoutSaveTimer.Stop();
        _layoutSaveTimer.Start();
    }

    private async Task SaveLayoutAsync()
    {
        if (_applyingLayout || !IsLoaded)
        {
            return;
        }

        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var panel = new DesktopPanel(
                PanelId,
                null,
                dpi.PixelsPerInchX,
                dpi.PixelsPerInchY,
                Left,
                Top,
                Width,
                _isPanelCollapsed ? _expandedHeight : Height,
                Opacity,
                _isPanelCollapsed,
                _locked,
                _panelCreatedAt,
                DateTimeOffset.UtcNow);

            await _backend.Layout.SavePanelAsync(panel);
        }
        catch
        {
            // Layout persistence must never make the desktop panel unusable.
        }
    }

    private void ResetDropVisual(Border? border)
    {
        if (border is null)
        {
            return;
        }

        border.BorderBrush = (Brush)FindResource("CategoryBorderBrush");
        border.BorderThickness = (Thickness)FindResource("CategoryBorderThickness");
        border.Background = (Brush)FindResource("CategorySurfaceBrush");
    }

    private void ResetFileCardDropVisual(Border? border)
    {
        if (border is null)
        {
            return;
        }

        border.BorderBrush = (Brush)FindResource("FileItemBorderBrush");
        border.BorderThickness = (Thickness)FindResource("FileItemBorderThickness");
        border.Background = (Brush)FindResource("FileItemSurfaceBrush");
    }

    private void UpdateNewCategoryDropVisual(DragEventArgs e)
    {
        if (TryGetDroppedFolder(e, out _))
        {
            e.Effects = DragDropEffects.Move;
            NewCategoryButton.BorderBrush = (Brush)FindResource("SkyBrush");
            NewCategoryButton.BorderThickness = new Thickness(1);
            NewCategoryButton.Background = new SolidColorBrush(Color.FromRgb(238, 248, 255));
        }
        else
        {
            e.Effects = DragDropEffects.None;
            ResetNewCategoryDropVisual();
        }

        e.Handled = true;
    }

    private void ResetNewCategoryDropVisual()
    {
        NewCategoryButton.BorderBrush = (Brush)FindResource("NewCategoryBorderBrush");
        NewCategoryButton.BorderThickness = (Thickness)FindResource("NewCategoryBorderThickness");
        NewCategoryButton.Background = (Brush)FindResource("NewCategorySurfaceBrush");
    }

    private static bool TryGetDroppedFolder(DragEventArgs e, out string folderPath)
    {
        folderPath = string.Empty;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] paths ||
            paths.Length != 1)
        {
            return false;
        }

        var candidate = paths[0].Trim().Trim('"');
        if (!Directory.Exists(candidate))
        {
            return false;
        }

        folderPath = candidate;
        return true;
    }

    private static bool IsFileSystemPathPresent(string path) =>
        File.Exists(path) || Directory.Exists(path);

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        var current = source;
        while (current is not null)
        {
            if (current is T value)
            {
                return value;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private static T? FindVisualDescendant<T>(DependencyObject? source, Func<T, bool> predicate)
        where T : DependencyObject
    {
        if (source is null)
        {
            return null;
        }

        var childCount = VisualTreeHelper.GetChildrenCount(source);
        for (var index = 0; index < childCount; index++)
        {
            var child = VisualTreeHelper.GetChild(source, index);
            if (child is T candidate && predicate(candidate))
            {
                return candidate;
            }

            var nested = FindVisualDescendant(child, predicate);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static void ShowError(string title, Exception ex)
    {
        AppLog.Error(title, ex);
        MessageBox.Show(
            $"{ex.Message}\n\n详细信息已记录到：{AppLog.DirectoryPath}",
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }
}
