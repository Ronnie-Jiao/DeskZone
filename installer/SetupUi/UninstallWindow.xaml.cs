using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace DeskZone.InstallerUi;

public partial class UninstallWindow : Window
{
    private CancellationTokenSource? _operation;
    private bool _completed;

    public Func<UninstallOptions, IProgress<SetupProgress>, CancellationToken, Task>? ExecuteAsync { get; set; }
    public bool Succeeded => _completed;
    public bool Failed { get; private set; }
    public bool WasCancelled { get; private set; }
    private string _dataDirectory = string.Empty;

    public UninstallWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            WindowIcon.Apply(this);
            WindowCorners.Apply(this);
            WindowLayer.ApplyNormal(this);
        };
    }

    public void SetDataDirectory(string directory)
    {
        _dataDirectory = directory;
        DataPathText.Text = directory;
    }

    private void Action_Click(object sender, RoutedEventArgs e)
    {
        UninstallCore(sender, e);
    }

    private async void UninstallCore(object sender, RoutedEventArgs e)
    {
        if (_completed) { Close(); return; }
        if (_operation is not null) return;
        Failed = false;
        var execute = ExecuteAsync;
        if (execute is null)
        {
            StatusText.Text = "尚未接入卸载服务";
            return;
        }
        var options = new UninstallOptions(RemoveDataBox.IsChecked == true);
        if (options.RemoveLocalSettings && MessageBox.Show(this,
                $"将移除以下目录中的全部数据（不可恢复）：\n{_dataDirectory}\n\n继续卸载？", "确认卸载",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        using var operation = new CancellationTokenSource();
        _operation = operation;
        OptionsPanel.IsEnabled = false;
        ActionButton.IsEnabled = false;
        ActionButton.Content = "卸载中…";
        StatusText.Text = "正在卸载…";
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
            StatusText.Text = "卸载成功";
            OptionsPanel.Visibility = Visibility.Collapsed;
            CompletedPanel.Visibility = Visibility.Visible;
            ResultText.Text = options.RemoveLocalSettings
                ? "本地数据已移除。程序文件将在窗口关闭后清理完成。"
                : "本地数据已保留。程序文件将在窗口关闭后清理完成。";
            ActionButton.Content = "完成";
            CancelButton.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            WasCancelled = true;
            StatusText.Text = "已取消卸载";
        }
        catch (Exception ex)
        {
            Failed = true;
            StatusText.Text = "卸载失败";
            MessageBox.Show(this, ex.Message, "卸载失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _operation = null;
            ActionButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
            if (!_completed)
            {
                OptionsPanel.IsEnabled = true;
                ActionButton.Content = "卸载";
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
        if (MessageBox.Show(this, "确定停止卸载？", "取消卸载", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _operation.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "正在取消…";
    }
}
