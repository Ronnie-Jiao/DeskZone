# Installer

官方安装入口是仓库构建出的单文件 `桌序-DeskZone-Setup.exe`。它由 Inno Setup 负责解包，真正的安装与卸载界面、文件复制、升级备份、快捷方式和卸载注册项由仓库内的 WPF 程序 `DeskZone.Setup` 完成。所有安装方式都必须遵守
[`docs/INSTALLATION-AND-UPDATES.md`](../docs/INSTALLATION-AND-UPDATES.md) 中的数据保留约束。

## 组成

- `SetupUi/`：独立的 WPF 安装器项目 `DeskZone.Setup`，包含安装窗口、卸载窗口、共享样式和真实安装引擎。安装以当前用户权限运行，不请求管理员提权。安装/卸载窗口的标题栏与任务栏图标使用 `src\DeskZone.App\Assets\DeskZoneLogo.ico`（多尺寸 ICO，作为 WPF 资源嵌入 `Assets\DeskZoneLogo.ico`），窗口加载后再用同一图标资源发送 `WM_SETICON`，保证任务栏按钮、Alt+Tab 和标题栏都显示项目 Logo，而不是 PNG 缩放或系统默认图标。
- `Build-DeskZoneInstaller.ps1`：先发布自包含应用，再发布 `SetupUi`，把 `DeskZone.Setup.exe / .dll / .deps.json / .runtimeconfig.json` 合并进应用发布目录。安装器与应用共用同一套自包含 .NET 运行时，不会让安装包体积翻倍。
- `DeskZone.iss`：Inno Setup 外层包，只负责把发布目录和安装脚本解压到临时目录，不显示任何 Inno 自带向导页面（无边框 0×0 隐藏向导并自动跳过各页）。安装阶段先把解包出的载荷从 `{tmp}` 移到 `%LOCALAPPDATA%\DeskZone\SetupStaging\run-<时间>`，隐藏自身向导后以不等待方式启动 `DeskZone.Setup.exe --install --source "<暂存目录>" --cleanup-source`，然后外层安装器立即退出。这样等待安装窗口期间不会再留下 Inno 自带的默认图标任务栏按钮；暂存目录由 `DeskZone.Setup` 退出后调度清理（`--cleanup-source` 只允许清理 `SetupStaging` 目录下的子目录）。
- `Install-DeskZone.ps1`、`Start-DeskZoneInstaller.ps1`、`Install-DeskZone.cmd`：保留为开发期 CLI / 回退入口，官方安装包不再调用其中的 WinForms 向导。

安装器在 Windows“设置 → 应用 → 已安装的应用”注册 `桌序`，卸载命令指向已安装目录中的 `DeskZone.Setup.exe --uninstall`。开始菜单和桌面快捷方式均使用中文名 `桌序.lnk`，升级时会移除旧的 `DeskZone.lnk` 快捷方式。普通卸载只删除程序文件、快捷方式和注册项，分类、设置、数据库和备份保留在 `%LOCALAPPDATA%\DeskZone`。卸载窗口可以额外勾选“同时移除本地数据（设置、分类布局与备份）”，默认不勾选，勾选后会在确认框中显示将被删除的完整数据目录。

当 `DeskZone.Setup.exe` 本身就位于安装目录时，它会在退出后调度一条隐藏的 PowerShell，等待安装器进程结束再删除程序目录，避免 Windows 阻止运行中的程序删除自己。

## 使用方式

在仓库根目录执行：

```powershell
# 发布自包含运行包；默认不要求目标电脑预装 .NET 10 Desktop Runtime
powershell -ExecutionPolicy Bypass -File .\installer\Publish-DeskZone.ps1

# 生成 x64 自包含 EXE 安装包；内部会同时发布 DeskZone.Setup
powershell -ExecutionPolicy Bypass -File .\installer\Build-DeskZoneInstaller.ps1

# 编译器不在常见目录或 PATH 时，显式指定本机已有的 ISCC.exe
# powershell -ExecutionPolicy Bypass -File .\installer\Build-DeskZoneInstaller.ps1 -CompilerPath "C:\工具\Inno Setup 6\ISCC.exe"

# 如明确确认目标电脑已经安装对应运行时，才使用框架依赖版本
powershell -ExecutionPolicy Bypass -File .\installer\Publish-DeskZone.ps1 -SelfContained false
```

构建脚本默认把安装包写到新的 `artifacts\windows-installer-yyyyMMdd-HHmmss\`，保留旧产物；显式指定的安装包或发布目录已存在时会拒绝覆盖。安装包图标在编译时嵌入，不再对完成后的 EXE 修改资源。

不经过 Inno、直接调试安装窗口：

```powershell
dotnet run --project .\installer\SetupUi -- --install --source <发布目录>
dotnet run --project .\installer\SetupUi -- --uninstall
```

## 默认目录

新用户首次安装默认使用：

```text
%LOCALAPPDATA%\Programs\DeskZone
```

默认用户数据目录为：

```text
%LOCALAPPDATA%\DeskZone
```

两个目录严格分离。安装目录会记录在 `%LOCALAPPDATA%\DeskZone\install-location.json`，后续升级默认继续使用该目录。升级前会关闭正在运行的 DeskZone、备份现有用户数据、把旧程序目录移入 `.DeskZone-previous-*`，再从临时目录替换；替换失败时恢复旧程序目录。首次安装默认启用开机自动启动并创建桌面和开始菜单快捷方式；升级会保留用户原来的开机启动状态，更新已有快捷方式且不重复创建。

安装目录必须满足：

- 末级文件夹名为 `DeskZone`。
- 不得位于 `%LOCALAPPDATA%\DeskZone` 数据目录内。
- 不得是磁盘根目录。

## 不可违反的安装器规则

- 升级时只替换程序文件，不删除或覆盖 `%LOCALAPPDATA%\DeskZone`。
- 普通卸载只移除程序、快捷方式和注册项，不删除用户数据库、设置和备份。
- “卸载并清除数据”必须是单独、明确确认的操作，并显示完整数据目录。
- 安装器必须保留稳定的产品标识和升级标识，避免升级被识别成另一份独立安装。

## 免打扰验证

安装引擎支持沙箱参数，用于在不碰真实桌面、开始菜单和注册表的情况下走完整流程：

```powershell
.\installer\SetupUi\bin\Debug\net10.0-windows\DeskZone.Setup.exe `
  --silent --install --source <发布目录> --sandbox <沙箱根目录> `
  --log <日志路径>

.\installer\SetupUi\bin\Debug\net10.0-windows\DeskZone.Setup.exe `
  --silent --uninstall --sandbox <沙箱根目录> --log <日志路径>
```

沙箱会把数据、程序目录、桌面、开始菜单和 Run/Uninstall 注册表都重定向到 `<沙箱根目录>` 下，路径规则与真实安装一致。`--silent` 不显示窗口，退出码 0 表示成功，1 表示失败；窗口模式额外用 2 表示用户取消。

## 构建核对与启动诊断

- 构建仅接受编译器正常退出且生成非空 EXE；同目录保留 `compiler.log`、全部文件的长度/SHA-256 清单 `package-manifest.json` 和安装包哈希回执 `build-receipt.json`。编译失败留下的文件不能交付。
- `DeskZone.Setup` 的窗口和引擎在构建时一起编译；发布前至少要通过一次 `--silent --sandbox` 的首次安装、覆盖升级和卸载流程。
- 构建、静态文件清单核对不等同于真实用户环境验收。未获明确授权时，不启动安装包覆盖用户现有安装。
- 在线更新检查读取 `http://106.55.34.191/deskzone/manifest.json`；发现新版本时提供自包含安装包下载链接。安装器仍需用户手动运行以完成升级。

DeskZone 更新文件存放在服务器的 `/var/www/html/deskzone/`。服务器 IP 同时用于 HotKeyHub，其 Nginx 站点 `/etc/nginx/sites-available/hotkeyhub` 必须保留 `/deskzone/` 路由；相应配置模板位于 `C:\develop\HotKeyHub\installer\server\hotkeyhub.nginx.conf`。发布新版时先上传安装包，核对其 SHA-256，再更新 `manifest.json` 中的版本、下载地址和哈希。更新通道目前使用 HTTP，客户端只打开下载地址，不会验证下载文件的签名或自动安装。
