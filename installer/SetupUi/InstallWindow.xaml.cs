using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace DeskZone.InstallerUi;

public partial class InstallWindow : Window
{
    private CancellationTokenSource? _operation;
    private bool _completed;

    public Func<InstallOptions, IProgress<SetupProgress>, CancellationToken, Task>? ExecuteAsync { get; set; }
    public bool Succeeded => _completed;
    public bool Failed { get; private set; }
    public bool WasCancelled { get; private set; }

    public InstallWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            WindowIcon.Apply(this);
            WindowCorners.Apply(this);
            WindowLayer.ApplyNormal(this);
        };
        DirectoryBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DeskZone");
    }

    public void SetSuggestedDirectory(string directory)
    {
        if (!string.IsNullOrWhiteSpace(directory))
        {
            DirectoryBox.Text = directory;
        }
    }

    /// <summary>
    /// 单独运行安装器界面、旁边没有 DeskZone.exe 时，提前说明原因并禁止安装，
    /// 避免点击安装后才弹出“安装源不完整”的原始异常。
    /// </summary>
    public void SetSourceUnavailable()
    {
        ActionButton.IsEnabled = false;
        ActionButton.ToolTip = "当前目录没有 DeskZone.exe。请运行打包生成的 DeskZone-Setup.exe，或用 --source 指定包含 DeskZone.exe 的发布目录。";
        StatusText.Text = "未找到 DeskZone 程序文件，无法安装。请运行打包后的 DeskZone-Setup.exe。";
        StatusText.Foreground = (System.Windows.Media.Brush)FindResource("SetupWarning");
        PercentText.Text = string.Empty;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择安装目录" };
        if (Directory.Exists(DirectoryBox.Text)) dialog.InitialDirectory = DirectoryBox.Text;
        if (dialog.ShowDialog(this) != true) return;

        var folder = dialog.FolderName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        DirectoryBox.Text = string.Equals(Path.GetFileName(folder), "DeskZone", StringComparison.OrdinalIgnoreCase)
            ? folder
            : Path.Combine(folder, "DeskZone");
    }

    private async void Action_Click(object sender, RoutedEventArgs e)
    {
        if (_completed) { Close(); return; }
        if (_operation is not null) return;
        Failed = false;
        var execute = ExecuteAsync;
        if (execute is null)
        {
            StatusText.Text = "尚未接入安装服务";
            return;
        }
        var directory = DirectoryBox.Text.Trim();
        if (!Path.IsPathFullyQualified(directory))
        {
            StatusText.Text = "请输入有效的安装目录";
            DirectoryBox.Focus();
            return;
        }
        try { directory = Path.GetFullPath(directory); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            StatusText.Text = "安装目录无效";
            return;
        }
        if (!string.Equals(Path.GetFileName(directory), "DeskZone", StringComparison.OrdinalIgnoreCase))
        {
            directory = Path.Combine(directory, "DeskZone");
            DirectoryBox.Text = directory;
        }
        var options = new InstallOptions(directory, ShortcutBox.IsChecked == true, LaunchBox.IsChecked == true);

        using var operation = new CancellationTokenSource();
        _operation = operation;
        OptionsPanel.IsEnabled = false;
        ActionButton.IsEnabled = false;
        ActionButton.Content = "安装中…";
        StatusText.Text = "正在安装…";
        Progress.Value = 0;
        PercentText.Text = "0%";
        var progress = new Progress<SetupProgress>(update =>
        {
            if (_operation != operation || _completed) return;
            Progress.Value = Math.Clamp(update.Percent, 0, 100);
            PercentText.Text = $"{Progress.Value:0}%";
            StatusText.Text = update.Message;
        });
        try
        {
            await execute(options, progress, operation.Token);
            _completed = true;
            Progress.Value = 100;
            PercentText.Text = "100%";
            StatusText.Text = "安装成功";
            OptionsPanel.Visibility = Visibility.Collapsed;
            CompletedPanel.Visibility = Visibility.Visible;
            ResultText.Text = options.CreateDesktopShortcut
                ? $"已安装到 {options.Directory}，桌面快捷方式已创建。"
                : $"已安装到 {options.Directory}。";
            ActionButton.Content = "完成";
            CancelButton.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            WasCancelled = true;
            StatusText.Text = "已取消安装";
        }
        catch (Exception ex)
        {
            Failed = true;
            StatusText.Text = "安装失败";
            MessageBox.Show(this, ex.Message, "安装失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _operation = null;
            ActionButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
            if (!_completed)
            {
                OptionsPanel.IsEnabled = true;
                ActionButton.Content = "安装";
            }
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_completed) WasCancelled = true;
        Close();
    }

    private void WindowDragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // The pointer may already have been released before DragMove starts.
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_operation is null)
        {
            if (!_completed) WasCancelled = true;
            return;
        }
        e.Cancel = true;
        if (_operation.IsCancellationRequested) return;
        if (MessageBox.Show(this, "确定停止安装？", "取消安装", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _operation.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "正在取消…";
    }
}
