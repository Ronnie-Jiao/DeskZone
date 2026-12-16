namespace DeskZone.InstallerUi;

public sealed record InstallOptions(string Directory, bool CreateDesktopShortcut, bool LaunchAfterInstall);
public sealed record UninstallOptions(bool RemoveLocalSettings);
public sealed record SetupProgress(int Percent, string Message);
