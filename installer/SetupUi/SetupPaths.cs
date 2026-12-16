using System;
using System.IO;
using System.Text.Json;

namespace DeskZone.InstallerUi;

/// <summary>
/// Locations used by the setup engine. The production instance mirrors the
/// paths used by the DeskZone client; the sandbox instance lets installer tests
/// run without touching the current user's shortcuts or registry entries.
/// </summary>
internal sealed class SetupPaths
{
    private const string InstallLocationFileName = "install-location.json";

    private SetupPaths(
        string dataDirectory,
        string defaultInstallDirectory,
        string desktopDirectory,
        string programsDirectory,
        string runRegistryKey,
        string uninstallRegistryKey)
    {
        DataDirectory = dataDirectory;
        DefaultInstallDirectory = defaultInstallDirectory;
        DesktopDirectory = desktopDirectory;
        ProgramsDirectory = programsDirectory;
        RunRegistryKey = runRegistryKey;
        UninstallRegistryKey = uninstallRegistryKey;
    }

    public string DataDirectory { get; }

    public string DefaultInstallDirectory { get; }

    public string DesktopDirectory { get; }

    public string ProgramsDirectory { get; }

    public string RunRegistryKey { get; }

    public string UninstallRegistryKey { get; }

    public string InstallLocationFile => Path.Combine(DataDirectory, InstallLocationFileName);

    public static SetupPaths CreateDefault()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new SetupPaths(
            Path.Combine(localAppData, "DeskZone"),
            Path.Combine(localAppData, "Programs", "DeskZone"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskZone");
    }

    public static SetupPaths CreateSandbox(string root)
    {
        var fullRoot = Path.GetFullPath(root);
        return new SetupPaths(
            Path.Combine(fullRoot, "data"),
            Path.Combine(fullRoot, "install", "DeskZone"),
            Path.Combine(fullRoot, "desktop"),
            Path.Combine(fullRoot, "start-menu"),
            @"Software\DeskZoneSetupSandbox\Run",
            @"Software\DeskZoneSetupSandbox\Uninstall\DeskZone");
    }

    public string ResolveInstallDirectory(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return NormalizeInstallPath(requested);
        }

        var saved = TryReadSavedInstallDirectory();
        return string.IsNullOrWhiteSpace(saved) ? DefaultInstallDirectory : NormalizeInstallPath(saved);
    }

    public string? TryReadSavedInstallDirectory()
    {
        try
        {
            if (!File.Exists(InstallLocationFile))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(InstallLocationFile));
            if (!document.RootElement.TryGetProperty("InstallDirectory", out var property))
            {
                return null;
            }

            var value = property.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch
        {
            return null;
        }
    }

    public string NormalizeInstallPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("请选择安装目录。");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidOperationException("安装目录无效。", ex);
        }

        if (!string.Equals(Path.GetFileName(fullPath), "DeskZone", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("安装目录必须是名为 DeskZone 的专用目录。");
        }

        var dataPath = Path.GetFullPath(DataDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(fullPath, dataPath, StringComparison.OrdinalIgnoreCase) ||
            fullPath.StartsWith(dataPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"安装目录不能位于用户数据目录中：{dataPath}");
        }

        var rootPath = (Path.GetPathRoot(fullPath) ?? string.Empty)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrEmpty(rootPath) &&
            string.Equals(fullPath, rootPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("不允许把磁盘根目录作为安装目录。");
        }

        return fullPath;
    }
}
