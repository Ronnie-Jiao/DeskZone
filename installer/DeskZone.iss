; Extraction/launch only; the PowerShell wizard owns installation and user data.
#ifndef PublishSource
  #error PublishSource is required. Use Build-DeskZoneInstaller.ps1.
#endif
#ifndef InstallerSource
  #error InstallerSource is required. Use Build-DeskZoneInstaller.ps1.
#endif
#ifndef IconFile
  #error IconFile is required. Use Build-DeskZoneInstaller.ps1.
#endif
#ifndef LanguageFile
  #error LanguageFile is required. Use Build-DeskZoneInstaller.ps1.
#endif
#ifndef SmallImageFile
  #error SmallImageFile is required. Use Build-DeskZoneInstaller.ps1.
#endif

[Setup]
AppId=DeskZone.InstallerBootstrap
AppName=桌序 DeskZone
AppVersion={#GetVersionNumbersString(PublishSource + "\DeskZone.exe")}
AppPublisher=DeskZone 项目组
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
DisableWelcomePage=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
ShowLanguageDialog=no
WizardStyle=modern dynamic
DefaultDialogFontName=Microsoft YaHei UI
WizardSmallImageFile="{#SmallImageFile}"
SetupIconFile={#IconFile}
Compression=lzma2/fast
SolidCompression=yes
SetupLogging=yes
CloseApplications=no
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "{#LanguageFile}"

[Files]
Source: "{#PublishSource}\*"; DestDir: "{tmp}\DeskZone"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#InstallerSource}\*"; DestDir: "{tmp}\DeskZone"; Flags: ignoreversion

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  ExitCode: Integer;
  PowerShellPath: String;
  PayloadPath: String;
  Arguments: String;
begin
  if CurStep = ssPostInstall then
  begin
    PayloadPath := ExpandConstant('{tmp}\DeskZone');
    PowerShellPath := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
    Arguments := '-NoLogo -NoProfile -NonInteractive -STA -WindowStyle Hidden ' +
      '-ExecutionPolicy Bypass -File "' + PayloadPath + '\Start-DeskZoneInstaller.ps1"';
    WizardForm.Hide;
    try
      { Wait so temporary payload files remain available throughout the wizard. }
      if not Exec(PowerShellPath, Arguments, PayloadPath, SW_HIDE,
        ewWaitUntilTerminated, ExitCode) then
        RaiseException('无法启动桌序 DeskZone 安装向导（系统错误代码：' + IntToStr(ExitCode) + '）。');
      if ExitCode <> 0 then
        RaiseException(Format('桌序 DeskZone 安装向导未能完成（退出代码：%d）。详细信息请查看 %%LOCALAPPDATA%%\DeskZone\logs\installer-*.log。', [ExitCode]));
    finally
      WizardForm.Show;
    end;
  end;
end;
