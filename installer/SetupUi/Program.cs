using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace DeskZone.InstallerUi;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        SetupRequest request;
        try
        {
            request = SetupRequest.Parse(args);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "桌序 DeskZone 安装器", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }

        SetupPaths paths;
        try
        {
            paths = string.IsNullOrWhiteSpace(request.SandboxRoot)
                ? SetupPaths.CreateDefault()
                : SetupPaths.CreateSandbox(request.SandboxRoot);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法初始化安装环境：{ex.Message}", "桌序 DeskZone 安装器", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }

        var sourceDirectory = string.IsNullOrWhiteSpace(request.SourceDirectory)
            ? AppContext.BaseDirectory
            : request.SourceDirectory;
        var engine = new SetupEngine(paths, sourceDirectory);

        if (request.Silent)
        {
            var silentCode = RunSilent(request, paths, engine);
            CleanupStagedSource(request);
            return silentCode;
        }

        var application = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };

        try
        {
            if (request.Uninstall)
            {
                var window = new UninstallWindow
                {
                    ExecuteAsync = engine.UninstallAsync
                };
                window.SetDataDirectory(paths.DataDirectory);
                window.ShowDialog();
                return window.Failed ? 1 : window.WasCancelled ? 2 : 0;
            }
            else
            {
                var window = new InstallWindow
                {
                    ExecuteAsync = engine.InstallAsync
                };
                window.SetSuggestedDirectory(paths.ResolveInstallDirectory(request.InstallDirectory));
                if (!HasInstallPayload(sourceDirectory))
                {
                    window.SetSourceUnavailable();
                }

                window.ShowDialog();
                return window.Failed ? 1 : window.WasCancelled ? 2 : 0;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"安装器无法继续：{ex.Message}",
                "桌序 DeskZone 安装器",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return 1;
        }
        finally
        {
            CleanupStagedSource(request);
            application.Shutdown();
        }
    }

    private static bool HasInstallPayload(string sourceDirectory)
    {
        try
        {
            return File.Exists(Path.Combine(Path.GetFullPath(sourceDirectory), "DeskZone.exe"));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static void CleanupStagedSource(SetupRequest request)
    {
        if (!request.CleanupSource || string.IsNullOrWhiteSpace(request.SourceDirectory))
        {
            return;
        }

        string source;
        try
        {
            source = Path.GetFullPath(request.SourceDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        var stagingRoot = Path.GetFullPath(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DeskZone",
                "SetupStaging"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!source.StartsWith(stagingRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            // Only remove the outer launcher's own staged payload, never an
            // arbitrary --source directory chosen by the caller.
            return;
        }

        if (IsInsideDirectory(AppContext.BaseDirectory, source))
        {
            SetupEngine.ScheduleDirectoryDelete(source);
        }
        else
        {
            try
            {
                Directory.Delete(source, recursive: true);
            }
            catch
            {
                // Leftovers in the staging root are harmless.
            }
        }
    }

    private static bool IsInsideDirectory(string path, string directory)
    {
        try
        {
            var fullPath = Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return fullPath.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static int RunSilent(SetupRequest request, SetupPaths paths, SetupEngine engine)
    {
        using var writer = string.IsNullOrWhiteSpace(request.LogPath)
            ? null
            : new StreamWriter(request.LogPath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var progress = new InlineProgress(message => writer?.WriteLine($"{message.Percent,3}% {message.Message}"));

        try
        {
            if (request.Uninstall)
            {
                engine.UninstallAsync(
                    new UninstallOptions(RemoveLocalSettings: false),
                    progress,
                    CancellationToken.None).GetAwaiter().GetResult();
            }
            else
            {
                var installDirectory = paths.ResolveInstallDirectory(request.InstallDirectory);
                engine.InstallAsync(
                    new InstallOptions(installDirectory, CreateDesktopShortcut: true, LaunchAfterInstall: false),
                    progress,
                    CancellationToken.None).GetAwaiter().GetResult();
            }

            writer?.WriteLine("OK");
            return 0;
        }
        catch (Exception ex)
        {
            writer?.WriteLine("ERROR: " + ex);
            return 1;
        }
    }

    private sealed class InlineProgress : IProgress<SetupProgress>
    {
        private readonly Action<SetupProgress> _report;

        public InlineProgress(Action<SetupProgress> report) => _report = report;

        public void Report(SetupProgress value) => _report(value);
    }
}
