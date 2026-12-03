# 启动器仓库接入交接（2026-12-03）

写给下一个会话。当前上下文已用尽，代码能编译、能启动，但**键盘链路与观感还没实机验收**，这是第一件要做的事。

## 1. 目标回顾

让 Launcher VI 用本站仓库目录（`api.ramirinko.top/repos`）替代旧的「云档案 + 适配清单 + GitHub Release」部署路径，支持：

- 同版本多构建（NVIDIA / AMD 分开的 EXE），按本机显卡自动匹配、允许用户覆盖；
- 受鉴权下载（账号 500 MiB/h，游客按地址 50 MiB/h），Range 续传、SHA-256 校验；
- 主界面仓库面板和设置里的仓库页共用同一份数据；
- 键盘操作（↑↓←→ / Enter / Backspace / Esc）+ `LauncherThemeSoundPlayer` 音效 + WinUI 动效。

完整约定见仓库根目录 [agent.md](../agent.md)（已推到 GitHub `fc3a841`），改界面之前必须先读。

## 2. 服务端已完成（线上）

| 项 | 状态 |
|---|---|
| `GET https://api.ramirinko.top/repos` | 4 个仓库，版本级 `builds[]` |
| `GET/HEAD https://console.vi.ramirinko.top/api/launcher/downloads/<assetId>` | 200/206、Range 续传、429 带 `Retry-After` + `quota`、401 授权失败 |
| `GET .../api/launcher/quota` | 额度快照（`scope` = `guest`/`account`） |
| 额度账本 | `/var/lib/port-tracker/launcher-downloads/quota.json` |
| 制品存储 | `/var/lib/port-tracker/launcher-assets`（母版在 `/root/GTAVI WEB/launcher_repo`） |
| 主站生产 | `danmaku-flow-ad887770ec0c924f`，回滚 `.preview/launcher-downloads-20261203-r3` |

当前索引（版本名 = `<上游日期>_<次数>`）：

| 仓库 | 版本 | build | 兼容 |
|---|---|---|---|
| `trustno1-coder/VIctory-NVIDIA` | `20261130_1` | `nvidia-rtx` | NVIDIA |
| `ReTerryDavis/ReVIctory` | `20261129_1` | `amd-rdna4` | AMD RDNA 4 |
| `ProjectLeonida/mandy` | `20261202_1` | `universal-no-dlss-sdk` | NVIDIA + AMD |
| `TrustNo1/Darner` | `20261202_1` | `universal` | NVIDIA + AMD |

已知约束：生产启动器鉴权仍是旧一代（`token()` 只返回 profile，没有 Bearer 令牌），所以**账号额度目前空转，客户端只能按游客 50 MiB 下载**。等新版鉴权上线后 `identity` 特性探测会自动接上，端点不用改。

站点 `/launcher/` 已能渲染 `builds[]`，但**下载按钮仍是禁用态**（网站会话侧接线没做）。

## 3. 客户端已完成（未提交）

新增引擎：

- `src/Engine/LauncherRepositories.cs`：目录解析、`RepositoryBuildMatcher`（model > architecture > vendor > 通用）、`RepositoryDownloader`（令牌、续传、429/401、哈希校验）。
- `src/Engine/LauncherGpuInventory.cs`：枚举全部非虚拟显卡，解析 vendor/model/architecture。
- `src/Engine/LauncherInstalledBuilds.cs`：已部署记录（`launcher-builds.json`）。
- `src/Engine/LauncherSettings.cs`：新增 `ShaderRoot`、`EffectivePortsDir`（默认 `游戏位置\repo`）、`EffectiveShaderDir`（默认 `游戏位置\cache`）、`RepoDirFor` / `ShaderDirFor`。
- `src/Engine/LauncherPaths.cs`：`DataDir` 可改（指针文件 `%LOCALAPPDATA%\LauncherVI\data-root.txt`）+ `MigrateData()` 复制迁移。

界面：

- `src/Repository/LauncherRepositoryPane.xaml(.cs)`：设置「仓库」页重做，行内「版本 ComboBox（已部署=成功色 / 可部署=警示色）+ 多构建时的构建 ComboBox + 下载并安装」。
- `src/Repository/LauncherRepositoryPickerPanel.xaml.cs`：主界面仓库面板改数据源为 API，两级（仓库 → 构建日期页），行可聚焦，↑↓ 换行、Enter/Space/→ 进入、←/Backspace/Esc 返回，进层 `select` / 返回 `back` 音效，层级切换带动画。
- `src/Settings/GameDirectoryPane.xaml(.cs)`：目录页四项（游戏位置 / 仓库位置 / 着色器位置 / 启动器数据目录），数据目录可改 + 「迁移到此目录」。
- `src/Settings/SettingsPane.xaml(.cs)` + `launcher-strings.json`：新增「仓库」分类、四语文案、语言透传。
- `LauncherVI.csproj`：资源压缩 target 改为优先 `pwsh`、失败直接报错（不再静默用旧资源）。

测试：`tests/repository-builds/`（41 项）。

## 4. 本轮验证结果

```
dotnet build LauncherVI.csproj -c Debug      → 0 错误、0 警告
tests/repository-builds  (Release)           → PASS 41
tests/adapter-contract   (Release)           → PASS 55
应用启动                                      → 进程存活，未见崩溃
```

UIA 已确认：

- 设置「目录」页显示 目录 / 游戏位置 / 仓库位置 / 着色器位置 / 打开数据目录；
- 设置「仓库」页能渲染 Mandy、ReVIctory 行，带 `ComboBox "… · 版本"` 与「下载并安装」按钮；
- 主界面面板能打开、焦点落在搜索框。

## 5. 未验证 / 待办（按优先级）

1. **主界面面板键盘链路**：`winapp ui send-keys "down right" --via send-input` 是否真的翻到构建日期页、← 是否退回、Enter 是否关面板回填。行是自绘控件，UIA 文本可能读不到，要多用 `get-focused` + `inspect`。
2. **构建日期页渲染**：版本行是否显示 `20261130_1` 这类名字与「已部署/可部署」状态。
3. **下载落盘与登记**：点「下载并安装」后文件是否到 `仓库位置\<仓库>\<版本>\<构建>\`，`launcher-builds.json` 是否写入，重开页面是否变绿。
4. **迁移实跑**：改数据目录 → 迁移动画/提示 → 重启后 `LauncherPaths.DataDir` 是否指向新目录（旧目录应保留）。
5. **观感**：当前模型看不了图，需要人眼看一遍间距、层级、窄宽度表现；必要时按 `agent.md` 第 4/5 节调整。
6. **网站下载按钮**：会话侧身份接入（同源路由或 CORS + CSP）。
7. 镜像与 GitHub 公版同步：本批只推了 `agent.md`，其余改动未提交。

## 6. 环境与坑

```powershell
# 构建（本机便携 SDK；别的机器用 PATH 里的 dotnet）
$env:DOTNET_ROOT="G:\DeepSeek DSH\.tools\dotnet"
$env:NUGET_PACKAGES="G:\DeepSeek DSH\.nuget-packages"
& "$env:DOTNET_ROOT\dotnet.exe" build LauncherVI.csproj -c Debug
```

- **改 `launcher-strings.json` 后必须重新打包**：`pwsh -NoProfile -File tools\Compress-Resources.ps1 -Root .`，否则界面显示键名（本轮踩过：分类一直显示「游戏目录」）。csproj 现在会在构建时自动跑，但确认一下 gz 时间戳更稳。
- **构建前先关掉 LauncherVI**：exe 被占用会 MSB3021。
- `winapp ui -a LauncherVI` 可能匹配到标题含 LauncherVI 的资源管理器窗口；先用 `list-windows` 拿 PID/HWND，后面统一用 `-w <hwnd>`。
- WinUI 3 收不到 post-message 按键，`send-keys` 必须 `--via send-input`。
- 静态初始化顺序坑：`LauncherPaths.DataDir` 不能在 `DefaultDataDir` 之前初始化（曾导致启动 0xC000027B）。现在是懒加载属性。
- 数据目录迁移只复制不删除，旧目录留作备份；迁移后要重启才生效。

## 7. 未提交的改动

`git status`（相对 `GTAVI_LAUNCHER`）里除 `agent.md` 外全部为本地改动：`launcher-strings.json`、`src/Engine/*`、`src/Repository/*`、`src/Settings/*`、`src/MainWindow/MainWindow.xaml.cs`、`LauncherVI.csproj`、`tests/repository-builds/*`。提交前按 `agent.md` 第 7 节过一遍，再决定是否拆分引擎/界面两个提交。
