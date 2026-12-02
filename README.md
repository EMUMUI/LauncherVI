# LauncherV

Ramirinko Launcher VI 的 Windows 桌面启动器与配套网站控制台源码。

- **桌面端：** C#、.NET 8、WinUI 3 / XAML（Windows x64）。
- **控制台和公开介绍页：** Node.js 服务与原生 HTML/CSS/JavaScript。
- **当前应用版本：** `0.1.0-alpha.1`（Windows 文件版本按项目版本映射规则维护）。

## 当前范围

本仓库包含桌面界面、账号授权客户端、连接和个性化设置、通知信息窗、更新客户端/辅助程序，以及 `server/` 下的 Launcher 管理控制台和更新服务。Xbox 游戏仓库、存档和游戏路径页面中的相应功能目前是**安全的前端预览**：演示进度仅存于内存，不会下载、解压、运行候选仓库代码或修改用户文件；不能将演示状态理解为真实安装/更新。

Launcher 介绍页和控制台服务可独立构建/部署；生产主机配置、凭据、签名私钥和实际发布包不属于源码仓库。更新发布服务只接受由受信签名密钥签署的包，签名密钥不得存入本仓库。

## 构建桌面端

环境：Windows、.NET 8 SDK、Windows App SDK 所需组件。使用 PowerShell：

```powershell
$env:DOTNET_CLI_HOME = Join-Path $PWD '.build-state/dotnet-home'
$env:NUGET_PACKAGES = Join-Path $PWD '.build-state/nuget-packages'
dotnet build .\LauncherVI.csproj -c Debug
```

构建输出、NuGet 缓存和测试临时文件均放在项目目录，已由 `.gitignore` 排除。不要将 `bin/`、`obj/`、`.build-state/` 或签名发布产物提交到 Git。

## 定向检查

```powershell
node --test .\server\test\server.test.js .\server\test\vi-console.test.js
node --test .\server\updates\test\update-feed.test.js
pwsh -File .\server\updates\test\deploy-plan.test.ps1
```

以上测试不部署服务，不接触生产账号或生产数据。WinUI 桌面端可通过 `dotnet build .\LauncherVI.csproj -c Debug` 单独验证。

## 目录概览

- `LauncherVI.csproj`、`launcher-strings.json`、`launcher-defaults.json`、`app.manifest`：桌面端工程与配置源文件（JSON 会被压成 `Resources/compiled/*.gz` 内嵌）。
- `src/`：桌面客户端源码，按部件分组。
  - `src/App/`：`App.xaml`、`Program.cs`。
  - `src/MainWindow/`：主窗口及其分部（首页卡片、快捷入口、账号、通知、主题、更新）。
  - `src/Settings/`：设置面板、各设置页控件、外观偏好与焦点霜化。
  - `src/Repository/`：仓库页与仓库选择器。
  - `src/Connection/`：连接源、代理与路由。
  - `src/Console/`：应用内日志面板。
  - `src/Theme/`：主题包、播放、键盘音效与等级徽章。
  - `src/Engine/`：适配清单、目录、构建与网络等引擎层。
  - `src/Shared/`：账号客户端、协议、窗口几何等公共部件。
- `site/`：介绍页的静态资源（`index.html`、`styles.css`、`app.js`）。
- `InfoHost/`：通知信息窗宿主。
- `Updates/`：签名更新清单验证和更新辅助程序。
- `server/`：Launcher 控制台、公开介绍页和只读更新服务。
- `tests/`：连接配置与版本显示定向检查。
- `docs/`：启动逻辑研究记录和协议说明。

## 授权与第三方资源

本仓库尚未授予通用开源许可证；除明确列出的第三方许可外，保留所有权利。`InfoHost/THIRD-PARTY-NOTICES.txt` 记录信息窗使用的第三方代码声明。游戏相关媒体/音效因无法在本次发布前确认再分发授权，未纳入 GitHub 版本。
