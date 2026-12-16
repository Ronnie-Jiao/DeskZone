; Extraction/launch only; DeskZone.Setup owns installation and user data.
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
AppPublisher=深圳市曜构智能科技有限公司
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
DisableWelcomePage=yes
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
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := True;
end;

procedure InitializeWizard;
begin
  // 外层只负责解包并拉起 WPF 安装器，不向用户展示 Inno 自带向导页面。
  WizardForm.BorderStyle := bsNone;
  WizardForm.ClientWidth := ScaleX(0);
  WizardForm.ClientHeight := ScaleY(0);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  WizardForm.ClientWidth := ScaleX(0);
  WizardForm.ClientHeight := ScaleY(0);
  if CurPageID = wpWelcome then
    WizardForm.NextButton.OnClick(WizardForm);
  if CurPageID >= wpInstalling then
    WizardForm.Visible := False
  else
    WizardForm.Visible := True;
end;

function CopyDirectoryTree(const SourceDir, DestDir: String): Boolean;
var
  FindRec: TFindRec;
  SourcePath: String;
  DestPath: String;
begin
  Result := ForceDirectories(DestDir);
  if Result and FindFirst(AddBackslash(SourceDir) + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          SourcePath := AddBackslash(SourceDir) + FindRec.Name;
          DestPath := AddBackslash(DestDir) + FindRec.Name;
          if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
          begin
            if not CopyDirectoryTree(SourcePath, DestPath) then
              Result := False;
          end
          else if not CopyFile(SourcePath, DestPath, False) then
            Result := False;
        end;
      until (not Result) or (not FindNext(FindRec));
    finally
      FindClose(FindRec);
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ExitCode: Integer;
  PayloadPath: String;
  StagingRoot: String;
  StagingPath: String;
  SetupPath: String;
  Arguments: String;
begin
  if CurStep = ssPostInstall then
  begin
    PayloadPath := ExpandConstant('{tmp}\DeskZone');
    StagingRoot := ExpandConstant('{localappdata}\DeskZone\SetupStaging');
    StagingPath := StagingRoot + '\run-' + GetDateTimeString('yyyymmdd-hhnnss', '-', ':');

    // Setup deletes {tmp} when this wizard exits, so the extracted payload moves
    // to a stable staging directory first. The wizard then launches the WPF
    // installer without waiting and closes right away: while it waited, Setup
    // kept a window-disabler taskbar button (default icon) next to the WPF
    // installer's own taskbar button. DeskZone.Setup deletes the staging
    // directory after it exits.
    WizardForm.Hide;
    if not ForceDirectories(StagingRoot) then
      RaiseException('无法创建安装暂存目录：' + StagingRoot + '。');
    if not RenameFile(PayloadPath, StagingPath) then
    begin
      if not CopyDirectoryTree(PayloadPath, StagingPath) then
        RaiseException('无法暂存安装文件：' + StagingPath + '。');
    end;

    SetupPath := StagingPath + '\DeskZone.Setup.exe';
    if not FileExists(SetupPath) then
      RaiseException('安装包不完整，缺少 DeskZone.Setup.exe。');

    Arguments := '--install --source "' + StagingPath + '" --cleanup-source';
    if not Exec(SetupPath, Arguments, StagingPath, SW_SHOW, ewNoWait, ExitCode) then
      RaiseException('无法启动桌序 DeskZone 安装窗口（系统错误代码：' + IntToStr(ExitCode) + '）。');
  end;
end;
