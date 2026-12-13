# Hatchable 交互原型

这是 DeskZone Windows 桌面组件的浏览器交互原型，用于查看桌面浮层、分类、文件卡片和设置页面，不是 Windows 客户端运行时。

## 本地预览

先下载 React、ReactDOM 和 htm 的 UMD 文件：

```powershell
./setup-vendor.ps1
python -m http.server 8080 -d public
```

然后访问 `http://localhost:8080`。

## Hatchable 在线版本

- 当前维护项目：`deskzone-0o8n`（Hatchable 项目 ID：`proj_Rrh37X6pmn6N`）。
- 在线地址：`https://deskzone-0o8n.hatchable.site`。项目当前为个人私有；给访客临时预览时使用 Hatchable 的短期预览链接。
- 当前已部署版本：v7（2026-11-26 核对）；该版本包含官方 DeskZone 小图标和桌面山景背景。
- 另有旧原型 `deskzone`（项目 ID：`proj_CsT4lKdG0LRF`，版本 1）；本次继续维护较新的 `deskzone-0o8n`，不改旧项目。
- 部署前将本目录的 `public/` 文件同步到上述 Hatchable 项目，运行平台预部署检查，再部署。每次部署都要填写清楚的 intent 和 summary。
- Hatchable 不运行打包构建；页面脚本依赖从项目自身的 `public/vendor/` 加载。

## 原型边界

分类展开/折叠、搜索、重命名、分类内拖动、模式切换和设置开关都在浏览器内演示。原型不读取、上传、移动或删除本机文件，也不连接 DeskZone 的本地数据库、Windows Shell、通知区域或开机启动。显示文件后缀开关默认关闭，用于演示用户要求的界面；Windows 客户端源码是否具备同一控件，以当前 WPF 源码为准。
