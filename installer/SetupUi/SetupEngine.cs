using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DeskZone.InstallerUi;

/// <summary>
/// Real install/uninstall engine for the DeskZone setup windows. Program files
/// and user data stay separated: upgrades never touch %LOCALAPPDATA%\DeskZone,
/// and normal uninstall keeps the database, settings and backups.
/// </summary>
internal sealed class SetupEngine
{
    private const string ProductName = "桌序";
    private const string PublisherName = "深圳市曜构智能科技有限公司";
    private const string ShortcutFileName = "桌序.lnk";
    private const string LegacyShortcutFileName = "DeskZone.lnk";
    private const string StartupValueName = "DeskZone";
    private static readonly string[] UserDataFiles =
    {
        "deskzone.db",
        "deskzone.db-wal",
        "deskzone.db-shm",
        "settings.json"
    };

    private readonly SetupPaths _paths;
    private readonly string _sourceDirectory;

    public SetupEngine(SetupPaths paths, string sourceDirectory)
    {
        _paths = paths;
        _sourceDirectory = Path.GetFullPath(sourceDirectory);
    }

    public Task InstallAsync(InstallOptions options, IProgress<SetupProgress> progress, CancellationToken token) =>
        Task.Run(() => Install(options, progress, token), token);

    public Task UninstallAsync(UninstallOptions options, IProgress<SetupProgress> progress, CancellationToken token) =>
        Task.Run(() => Uninstall(options, progress, token), token);

    private void Install(InstallOptions options, IProgress<SetupProgress> progress, CancellationToken token)
    {
        var installPath = _paths.NormalizeInstallPath(options.Directory);
        if (!Directory.Exists(_sourceDirectory))
        {
            throw new InvalidOperationException(
                $"安装源目录不存在：{_sourceDirectory}\n请运行打包生成的 桌序-DeskZone-Setup.exe，或用 --source 指定发布目录。");
        }
        if (!File.Exists(Path.Combine(_sourceDirectory, "DeskZone.exe")))
        {
            throw new InvalidOperationException(
                $"安装源不完整：目录中没有 DeskZone.exe。\n{_sourceDirectory}\n请运行打包生成的 桌序-DeskZone-Setup.exe，或用 --source 指定包含 DeskZone.exe 的发布目录。");
        }

        Report(progress, 0, "准备安装");
        token.ThrowIfCancellationRequested();

        Report(progress, 5, "正在关闭桌序…");
        StopDeskZone();

        var previousInstallPath = ResolvePreviousInstallPath(installPath);

        Report(progress, 15, "正在备份现有数据…");
        var backupPath = BackupUserData(installPath);

        var stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
        var parentDirectory = Path.GetDirectoryName(installPath)
            ?? throw new InvalidOperationException("安装目录无效。");
        Directory.CreateDirectory(parentDirectory);
        var stagingPath = Path.Combine(parentDirectory, $".DeskZone-staging-{Environment.ProcessId}-{stamp}");
        var previousPath = Path.Combine(parentDirectory, $".DeskZone-previous-{Environment.ProcessId}-{stamp}");
        Directory.CreateDirectory(stagingPath);

        var hadExistingInstall = Directory.Exists(installPath);
        var hadPriorInstallation = hadExistingInstall || previousInstallPath is not null;
        try
        {
            Report(progress, 25, "正在复制程序文件…");
            CopyDirectory(_sourceDirectory, stagingPath, progress, token);

            Report(progress, 70, "正在替换程序文件…");
            token.ThrowIfCancellationRequested();
            if (hadExistingInstall)
            {
                Directory.Move(installPath, previousPath);
            }

            try
            {
                Directory.Move(stagingPath, installPath);
            }
            catch
            {
                if (hadExistingInstall && Directory.Exists(previousPath))
                {
                    Directory.Move(previousPath, installPath);
                }

                throw;
            }

            Report(progress, 78, "正在写入安装信息…");
            WriteInstallMetadata(installPath);
            WriteInstallLocation(installPath);

            Report(progress, 84, "正在注册卸载入口…");
            RegisterUninstallEntry(installPath);

            if (Directory.Exists(previousPath))
            {
                TryDeleteDirectory(previousPath);
            }

            Report(progress, 88, "正在创建快捷方式…");
            CreateStartMenuShortcut(installPath);
            SyncDesktopShortcuts(installPath, options.CreateDesktopShortcut);

            if (!hadPriorInstallation)
            {
                Report(progress, 94, "正在设置开机自动启动…");
                SetStartupRegistration(installPath);
            }
            else
            {
                // Preserve the user's choice, but retarget the value when the
                // program directory changes during an upgrade.
                RefreshStartupRegistration(installPath);
            }

            Report(progress, 100, "安装完成");

            if (previousInstallPath is not null && Directory.Exists(previousInstallPath))
            {
                if (IsCurrentProcessInside(previousInstallPath))
                {
                    ScheduleDirectoryDelete(previousInstallPath);
                }
                else
                {
                    TryDeleteDirectory(previousInstallPath);
                }
            }

            if (options.LaunchAfterInstall)
            {
                TryLaunch(installPath);
            }
        }
        finally
        {
            if (Directory.Exists(stagingPath))
            {
                TryDeleteDirectory(stagingPath);
            }
        }

        _ = backupPath;
    }

    private void Uninstall(UninstallOptions options, IProgress<SetupProgress> progress, CancellationToken token)
    {
        Report(progress, 5, "正在关闭桌序…");
        StopDeskZone();
        token.ThrowIfCancellationRequested();

        Report(progress, 20, "正在移除开机启动与快捷方式…");
        RemoveStartupRegistration();
        RemoveStartMenuShortcut();
        RemoveDesktopShortcuts();

        Report(progress, 45, "正在移除安装注册信息…");
        RemoveUninstallEntry();

        var installPath = ResolveInstalledDirectory();
        if (options.RemoveLocalSettings)
        {
            Report(progress, 65, "正在移除本地设置与分类布局…");
            if (Directory.Exists(_paths.DataDirectory))
            {
                Directory.Delete(_paths.DataDirectory, recursive: true);
            }
        }
        else if (Directory.Exists(_paths.DataDirectory))
        {
            // Keep the data root, but drop the stale install location so a later
            // fresh install starts from the default directory again.
            try
            {
                if (File.Exists(_paths.InstallLocationFile))
                {
                    File.Delete(_paths.InstallLocationFile);
                }
            }
            catch
            {
                // A locked settings file must never block uninstall.
            }
        }

        Report(progress, 80, "正在移除程序文件…");
        if (Directory.Exists(installPath))
        {
            if (IsCurrentProcessInside(installPath))
            {
                ScheduleDirectoryDelete(installPath);
            }
            else
            {
                try
                {
                    Directory.Delete(installPath, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ScheduleDirectoryDelete(installPath);
                }
            }
        }

        Report(progress, 100, "卸载完成");
    }

    private string ResolveInstalledDirectory()
    {
        var saved = _paths.TryReadSavedInstallDirectory();
        if (!string.IsNullOrWhiteSpace(saved))
        {
            try
            {
                return _paths.NormalizeInstallPath(saved);
            }
            catch
            {
                // Fall through to the directory that contains this setup exe.
            }
        }

        var executableDirectory = Path.GetFullPath(AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (File.Exists(Path.Combine(executableDirectory, "DeskZone.exe")) &&
            string.Equals(Path.GetFileName(executableDirectory), "DeskZone", StringComparison.OrdinalIgnoreCase))
        {
            return executableDirectory;
        }

        return _paths.DefaultInstallDirectory;
    }

    private bool IsCurrentProcessInside(string installPath)
    {
        var executableDirectory = Path.GetFullPath(AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(executableDirectory, installPath, StringComparison.OrdinalIgnoreCase);
    }

    private string? ResolvePreviousInstallPath(string installPath)
    {
        var saved = _paths.TryReadSavedInstallDirectory();
        if (string.IsNullOrWhiteSpace(saved))
        {
            return null;
        }

        try
        {
            var normalized = _paths.NormalizeInstallPath(saved);
            if (!string.Equals(normalized, installPath, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(normalized) &&
                File.Exists(Path.Combine(normalized, "DeskZone.exe")))
            {
                return normalized;
            }
        }
        catch
        {
            // An unreadable or unsafe saved path must not block a fresh install.
        }

        return null;
    }

    private static void StopDeskZone()
    {
        var processes = Process.GetProcessesByName("DeskZone");
        foreach (var process in processes)
        {
            try
            {
                var executablePath = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(executablePath) && File.Exists(executablePath))
                {
                    try
                    {
                        // The panel lives under Explorer's WorkerW window, so the
                        // normal close message cannot reach it; ask a fresh
                        // process to signal the running instance to exit.
                        using var quitProcess = Process.Start(new ProcessStartInfo(executablePath, "--quit")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            WindowStyle = ProcessWindowStyle.Hidden
                        });
                        if (quitProcess is not null && !quitProcess.WaitForExit(5000))
                        {
                            quitProcess.Kill();
                        }
                    }
                    catch
                    {
                        // Fall back to the forced stop below.
                    }
                }
            }
            catch
            {
                // A process that cannot be inspected still gets the wait/kill path.
            }
            finally
            {
                process.Dispose();
            }
        }

        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < deadline)
        {
            if (Process.GetProcessesByName("DeskZone").Length == 0)
            {
                return;
            }

            Thread.Sleep(250);
        }

        foreach (var process in Process.GetProcessesByName("DeskZone"))
        {
            try
            {
                process.Kill();
                process.WaitForExit(1000);
            }
            catch
            {
                // Ignore processes that already exited.
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private string? BackupUserData(string installPath)
    {
        if (!Directory.Exists(_paths.DataDirectory))
        {
            return null;
        }

        var backupRoot = Path.Combine(_paths.DataDirectory, "backups");
        var backupPath = Path.Combine(backupRoot, $"installer-before-update-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(backupPath);

        foreach (var name in UserDataFiles)
        {
            var source = Path.Combine(_paths.DataDirectory, name);
            if (File.Exists(source))
            {
                File.Copy(source, Path.Combine(backupPath, name), overwrite: true);
            }
        }

        var manifest = new
        {
            CreatedAtUtc = DateTime.UtcNow.ToString("O"),
            Reason = "Before installer update",
            DataDirectory = _paths.DataDirectory,
            InstallDirectory = installPath
        };
        File.WriteAllText(
            Path.Combine(backupPath, "backup-manifest.json"),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        return backupPath;
    }

    private static void CopyDirectory(
        string sourceDirectory,
        string targetDirectory,
        IProgress<SetupProgress> progress,
        CancellationToken token)
    {
        var files = Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var total = Math.Max(files.Count, 1);

        for (var index = 0; index < files.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var sourceFile = files[index];
            var relativePath = sourceFile.Substring(sourceDirectory.Length)
                .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var targetFile = Path.Combine(targetDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            File.Copy(sourceFile, targetFile, overwrite: true);

            if (index % Math.Max(1, total / 20) == 0 || index == files.Count - 1)
            {
                var percent = 25 + (int)Math.Round(45.0 * (index + 1) / total);
                Report(progress, Math.Min(percent, 69), $"正在复制程序文件…（{index + 1}/{total}）");
            }
        }
    }

    private void WriteInstallMetadata(string installPath)
    {
        var metadata = new
        {
            InstalledAtUtc = DateTime.UtcNow.ToString("O"),
            InstallDirectory = installPath,
            DataDirectory = _paths.DataDirectory,
            DataPolicy = "User data is never removed by update or normal uninstall."
        };
        File.WriteAllText(
            Path.Combine(installPath, ".deskzone-install.json"),
            JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true }));
    }

    private void WriteInstallLocation(string installPath)
    {
        Directory.CreateDirectory(_paths.DataDirectory);
        var location = new
        {
            InstallDirectory = installPath,
            UpdatedAtUtc = DateTime.UtcNow.ToString("O")
        };
        File.WriteAllText(
            _paths.InstallLocationFile,
            JsonSerializer.Serialize(location, new JsonSerializerOptions { WriteIndented = true }));
    }

    private void RegisterUninstallEntry(string installPath)
    {
        var setupExecutable = Path.Combine(installPath, "DeskZone.Setup.exe");
        var appExecutable = Path.Combine(installPath, "DeskZone.exe");
        if (!File.Exists(setupExecutable))
        {
            throw new InvalidOperationException($"安装包缺少卸载入口：{setupExecutable}");
        }

        using var key = Registry.CurrentUser.CreateSubKey(_paths.UninstallRegistryKey, writable: true)
            ?? throw new InvalidOperationException("无法写入卸载注册信息。");
        key.SetValue("DisplayName", ProductName);
        key.SetValue("DisplayIcon", appExecutable);
        key.SetValue("InstallLocation", installPath);
        key.SetValue("Publisher", PublisherName);
        key.SetValue("UninstallString", $"\"{setupExecutable}\" --uninstall");

        var version = FileVersionInfo.GetVersionInfo(appExecutable).FileVersion;
        if (!string.IsNullOrWhiteSpace(version))
        {
            key.SetValue("DisplayVersion", version);
        }

        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    private void RemoveUninstallEntry()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(_paths.UninstallRegistryKey, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("无法移除卸载注册信息，请稍后重试。", ex);
        }
    }

    private void SetStartupRegistration(string installPath)
    {
        var executable = Path.Combine(installPath, "DeskZone.exe");
        if (!File.Exists(executable))
        {
            throw new InvalidOperationException($"无法设置开机自动启动：找不到 DeskZone.exe：{executable}");
        }

        using var key = Registry.CurrentUser.CreateSubKey(_paths.RunRegistryKey, writable: true)
            ?? throw new InvalidOperationException("无法写入开机启动设置。");
        key.SetValue(StartupValueName, $"\"{executable}\"");
    }

    private void RefreshStartupRegistration(string installPath)
    {
        var executable = Path.Combine(installPath, "DeskZone.exe");
        using var key = Registry.CurrentUser.OpenSubKey(_paths.RunRegistryKey, writable: true);
        var current = key?.GetValue(StartupValueName) as string;
        if (key is null || string.IsNullOrWhiteSpace(current) || !File.Exists(executable))
        {
            return;
        }

        key.SetValue(StartupValueName, $"\"{executable}\"");
    }

    private void RemoveStartupRegistration()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_paths.RunRegistryKey, writable: true);
        key?.DeleteValue(StartupValueName, throwOnMissingValue: false);
    }

    private void CreateStartMenuShortcut(string installPath)
    {
        var shortcutPath = Path.Combine(_paths.ProgramsDirectory, ShortcutFileName);
        CreateShortcut(
            shortcutPath,
            Path.Combine(installPath, "DeskZone.exe"),
            installPath);
        TryDeleteFile(Path.Combine(_paths.ProgramsDirectory, LegacyShortcutFileName));
    }

    private void RemoveStartMenuShortcut()
    {
        foreach (var fileName in new[] { ShortcutFileName, LegacyShortcutFileName })
        {
            var shortcutPath = Path.Combine(_paths.ProgramsDirectory, fileName);
            if (File.Exists(shortcutPath))
            {
                File.Delete(shortcutPath);
            }
        }
    }

    private void SyncDesktopShortcuts(string installPath, bool createIfMissing)
    {
        var desktopDirectory = _paths.DesktopDirectory;
        if (string.IsNullOrWhiteSpace(desktopDirectory))
        {
            if (createIfMissing)
            {
                throw new InvalidOperationException("找不到当前用户的桌面目录，无法创建桌序快捷方式。");
            }

            return;
        }

        Directory.CreateDirectory(desktopDirectory);
        var existing = GetDeskZoneDesktopShortcuts();
        if (existing.Count == 0 && !createIfMissing)
        {
            return;
        }

        var canonicalPath = Path.Combine(desktopDirectory, ShortcutFileName);
        CreateShortcut(canonicalPath, Path.Combine(installPath, "DeskZone.exe"), installPath);

        foreach (var duplicate in existing.Where(shortcut =>
                     !string.Equals(shortcut.Path, canonicalPath, StringComparison.OrdinalIgnoreCase)))
        {
            TryDeleteFile(duplicate.Path);
        }
    }

    private void RemoveDesktopShortcuts()
    {
        foreach (var shortcut in GetDeskZoneDesktopShortcuts())
        {
            TryDeleteFile(shortcut.Path);
        }
    }

    private List<DesktopShortcut> GetDeskZoneDesktopShortcuts()
    {
        var shortcuts = new List<DesktopShortcut>();
        var desktopDirectory = _paths.DesktopDirectory;
        if (string.IsNullOrWhiteSpace(desktopDirectory) || !Directory.Exists(desktopDirectory))
        {
            return shortcuts;
        }

        foreach (var file in Directory.EnumerateFiles(desktopDirectory, "*.lnk"))
        {
            try
            {
                var target = ReadShortcutValue(file, "TargetPath");
                var arguments = ReadShortcutValue(file, "Arguments");
                var targetName = Path.GetFileName(target);
                var isPreview = Regex.IsMatch(arguments, @"(^|\s)--preview(\s|$)", RegexOptions.IgnoreCase);
                if (string.Equals(targetName, "DeskZone.exe", StringComparison.OrdinalIgnoreCase) && !isPreview)
                {
                    shortcuts.Add(new DesktopShortcut(
                        file,
                        Path.GetFileName(file),
                        target,
                        arguments,
                        File.GetCreationTimeUtc(file)));
                }
            }
            catch
            {
                // Corrupt or temporarily unavailable shortcuts must not block setup.
            }
        }

        return shortcuts;
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);
        RunOnStaThread(() =>
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell")
                ?? throw new InvalidOperationException("无法创建 Windows 快捷方式服务。");
            object? shell = null;
            object? shortcut = null;
            try
            {
                shell = Activator.CreateInstance(shellType)!;
                shortcut = shellType.InvokeMember(
                    "CreateShortcut",
                    BindingFlags.InvokeMethod,
                    null,
                    shell,
                    new object[] { shortcutPath }) ?? throw new InvalidOperationException("无法创建快捷方式对象。");
                var shortcutType = shortcut!.GetType();
                shortcutType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath });
                shortcutType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { string.Empty });
                shortcutType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDirectory });
                shortcutType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath + ",0" });
                shortcutType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { ProductName });
                shortcutType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, Array.Empty<object>());
            }
            finally
            {
                if (shortcut is not null)
                {
                    Marshal.FinalReleaseComObject(shortcut);
                }

                if (shell is not null)
                {
                    Marshal.FinalReleaseComObject(shell);
                }
            }

            return 0;
        });
    }

    private static string ReadShortcutValue(string shortcutPath, string propertyName)
    {
        return RunOnStaThread(() =>
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell")
                ?? throw new InvalidOperationException("无法创建 Windows 快捷方式服务。");
            object? shell = null;
            object? shortcut = null;
            try
            {
                shell = Activator.CreateInstance(shellType)!;
                shortcut = shellType.InvokeMember(
                    "CreateShortcut",
                    BindingFlags.InvokeMethod,
                    null,
                    shell,
                    new object[] { shortcutPath }) ?? throw new InvalidOperationException("无法创建快捷方式对象。");
                var value = shortcut!.GetType().InvokeMember(
                    propertyName,
                    BindingFlags.GetProperty,
                    null,
                    shortcut,
                    null);
                return value as string ?? string.Empty;
            }
            finally
            {
                if (shortcut is not null)
                {
                    Marshal.FinalReleaseComObject(shortcut);
                }

                if (shell is not null)
                {
                    Marshal.FinalReleaseComObject(shell);
                }
            }
        });
    }

    private static T RunOnStaThread<T>(Func<T> action)
    {
        Exception? failure = null;
        T result = default!;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new InvalidOperationException("快捷方式操作失败。", failure);
        }

        return result;
    }

    private static void TryLaunch(string installPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(installPath, "DeskZone.exe"))
            {
                WorkingDirectory = installPath,
                UseShellExecute = true
            });
        }
        catch
        {
            // Installation succeeded; a failed auto-launch must not turn it into
            // a failed install. The user can still start DeskZone from the shortcut.
        }
    }

    internal static void ScheduleDirectoryDelete(string directoryPath)
    {
        var escapedPath = directoryPath.Replace("'", "''");
        var script = string.Join(
            "; ",
            $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue",
            "Start-Sleep -Milliseconds 500",
            $"Remove-Item -LiteralPath '{escapedPath}' -Recurse -Force -ErrorAction SilentlyContinue");
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        var powerShell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32",
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");

        Process.Start(new ProcessStartInfo(
            File.Exists(powerShell) ? powerShell : "powershell.exe",
            $"-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }

    private static void TryDeleteDirectory(string directoryPath)
    {
        try
        {
            Directory.Delete(directoryPath, recursive: true);
        }
        catch
        {
            // Leftovers are harmless and can be removed by a later install.
        }
    }

    private static void TryDeleteFile(string filePath)
    {
        try
        {
            File.Delete(filePath);
        }
        catch
        {
            // A shortcut that cannot be removed must not fail the whole setup.
        }
    }

    private static void Report(IProgress<SetupProgress> progress, int percent, string message) =>
        progress.Report(new SetupProgress(Math.Clamp(percent, 0, 100), message));

    private sealed record DesktopShortcut(
        string Path,
        string Name,
        string TargetPath,
        string Arguments,
        DateTime CreationTimeUtc);
}
