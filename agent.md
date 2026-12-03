# 启动器前端改动约定（agent.md）

本文件约束 Launcher VI（WinUI 3，`LauncherVI.csproj`）的所有界面改动。改界面前先读完，再动手。

## 1. 必须先加载的技能

改界面前先加载这两个技能（各 agent 按自己的技能目录安装；名字一致）：

- `winui-design`：控制选择、布局、主题、无障碍、XAML 陷阱。
- `winapp-ui-automation`：用 `winapp ui` 实测键盘与控件状态，而不是"看着像对"。

没装技能时：

1. 先用本机技能管理器安装同名技能（DSH / Codex 都提供技能目录与安装入口），不要凭记忆手写；
2. 暂时装不上就按本文件第 2–5 节执行，并用 `winapp` CLI 做第 6 节的验证；
3. 在提交说明里写清"技能未加载，按 agent.md 手工执行"，别假装加载过。

工具版本要求：.NET 8 SDK（`dotnet --list-sdks` 能看到 8.0.x）、WinApp CLI 0.7+（`winapp --version`）。缺了先装，不要改项目去迁就旧工具链。

加载后按技能正文执行：`winapp find-ui` 先找控件样例，`winapp find-api --project-dir .` 核对 API，最后才写 XAML。

## 2. 键盘是第一交互，不是补充

每个页面（含弹出面板）都要满足：

| 按键 | 行为 |
|---|---|
| ↑ / ↓ | 在当前列表或控件组里移动焦点，不允许跳格 |
| → / Enter | 进入下一层（仓库 → 构建日期页 → 版本/构建） |
| ← | 返回上一层；没有上一层时才落到关闭 |
| Esc | 返回上一层；最外层再关闭面板/页面 |
| Backspace | 与 Esc 同义，只在焦点不在文本框时生效 |
| Tab | 保持平台默认，不拦截 |

细节要求：

- 文本框、搜索框获得焦点时，← / → / Backspace **不得**被页面拦截，交给 `TextBox` 自己处理。
- 面板里维护"当前层"状态；切层后焦点必须落到该层第一项，并播放对应音效。
- `FocusStops()` / `FindHorizontalStop()` 一类现有导航辅助要同步更新，别让新控件成为键盘孤岛。
- 焦点必须可见（现有 `LauncherFocusFrost` / `FocusVisual*`），高对比度下同样可见。

## 3. 音效：按控件语义选，不是每下都响

音效系统是 `LauncherThemeSoundPlayer`，入口 `PlayThemeSound("select" | "back" | "progress")`。

| 交互 | 音效 |
|---|---|
| 进入下一层、确认选择、切换分类 | `select` |
| 返回上一层、关闭面板、取消 | `back` |
| 滑块拖动、进度推进、连续调节（节流） | `progress` |

- 禁用态、校验失败、空列表不发声。
- 快速连按要节流，别叠成噪音；同一动作不要既 `select` 又 `back`。
- 面板通过 `SoundRequested`（`EventHandler<string>`）抛给外壳，由 `MainWindow` 调 `PlayThemeSound`，面板自身不 new 播放器。
- 静音/主题音效关闭时，所有声音必须一起消失。

## 4. 视觉与主题

- 颜色一律走调色板：外壳 `ApplyPalette(...)` 传入的 surface / line / text / muted / accent / accentSoft；状态色用系统语义刷（`SystemFillColorSuccessBrush`、`SystemFillColorCautionBrush`），不写 `#RRGGBB`。
- 每页实现 `ApplyPalette` + `ApplyLocalization`，切主题、切语言不重建页面也能刷新。
- 文案四语齐全（zh-CN / zh-Hant / en / ja），键加进 `launcher-strings.json` 四个 locale，缺一个都算没做完。
- 遵循 `prefers-reduced-motion` 的等价物：`ReduceMotion = true` 时不播 Storyboard、不做错峰入场。
- 布局沿用现有卡片/间距/字号，不要为单页发明新栅格；窄宽度下先保内容不横向溢出。

## 5. 动画：按 WinUI 动效规范做，该动的必须动

界面不是静态图。凡是状态变化、层级切换、列表更新，都要有符合 Fluent 动效语言的过渡；反过来，别给纯装饰加动画。

必须做动画的场景：

- **进页 / 退页 / 换分类**：内容淡入 + 小幅位移（现有 `ShowSection` / 分类切换的 Storyboard），退场先淡出再换内容，不能"啪"地替换。
- **打开 / 关闭面板**：遮罩淡入到固定不透明度（现有 `ScrimTargetOpacity`），面板本体位移 + 透明度收放，关闭要等动画结束再隐藏。
- **列表重建 / 搜索过滤**：保留错峰入场（每项 18ms 左右、延迟封顶 ~120ms），但只在面板首次打开时播；打字过滤时立即重排，不做逐项动画。
- **悬停 / 按下 / 获得焦点**：按钮缩放与颜色过渡走共享的 `Control` 动画，不要自绘关键帧。
- **进入下一层（仓库 → 构建日期页）**：用横向位移 + 淡入表达前进，返回反向；有 `ConnectedAnimation` 合适时就地复用元素。
- **下载进度**：进度条数值变化用缓动，不用瞬时跳变；完成时给一次轻量的确认动画。

硬性约束：

- 时长：微交互 120–220ms，面板/页面 240–320ms；缓动优先 `CubicEase` / 平台默认 Fluent 曲线，不用线性。
- 只动 `Opacity` / `TranslateTransform` / `ScaleTransform` 等合成友好属性，动画期间不触发重新布局。
- `ReduceMotion`（系统"减少动态效果"）为真时：所有 Storyboard 直接落到终态，只保留状态变化本身；错峰入场、位移、缩放一律跳过。
- 动画不得延迟可操作性：进入动画期间键盘输入仍要立即生效。
- 同一元素不要叠加互相抢的属性动画；重入时先停旧 Storyboard。
- 动画结束后清理 `RenderTransform`、`Opacity` 等临时值，避免影响后续布局与命中测试。

## 6. 数据与工程边界

- 仓库/版本/构建数据只来自 `https://api.ramirinko.top/repos`，下载只走 `console.vi.ramirinko.top/api/launcher/downloads/<assetId>`；不要把 `storagePath` 当 URL。
- 安装目录用 `LauncherRuntime.Settings.RepoDirFor(repo, version, buildId)`，着色器用 `ShaderDirFor(repo, version)`，不要自己拼路径。
- 界面不直接发 HTTP：用 `RepositoryDownloader`（已含 Range 续传、429 额度、401 授权、SHA-256 校验）。
- 不改 `src/Engine/LauncherRepositories.cs`、`LauncherGpuInventory.cs`、`LauncherInstalledBuilds.cs` 的公开契约；需要新字段先改引擎并补 `tests/repository-builds/`。
- 不提交 `bin/`、`obj/`、`.build-state/`，不写死本机绝对路径。

## 7. 验收（缺一不可）

```powershell
dotnet build LauncherVI.csproj -c Debug
dotnet run --project tests/repository-builds/RepositoryBuildChecks.csproj -c Release
dotnet run --project tests/adapter-contract/AdapterContractChecks.csproj -c Release
```

要求：0 错误；两个检查工程打印 `PASS`。SDK 不在 PATH 时按本机方式解析（`dotnet --list-sdks`、`global.json`、Visual Studio 的 MSBuild），不要把某个人的绝对路径写进仓库。

实机键盘验收（必须给记录，不能只写"应该可以"）：

```powershell
$env:WINAPP_UI_WORKFLOW_ID = [guid]::NewGuid().ToString()
winapp ui list-windows -a LauncherVI
winapp ui inspect -a LauncherVI --interactive --depth 8
winapp ui send-keys "down right" -a LauncherVI --via send-input   # WinUI 必须 send-input
winapp ui search "2026" -a LauncherVI
winapp ui screenshot -a LauncherVI --output .preview/ui-check.png
winapp ui yield
```

- 交付说明写清：改了哪些文件、键盘路径走通到哪一层、哪些没验。看不到图就明说"观感未验收"，不要拿截图充数。
- 仓库会公开发布：不提交绝对路径、机器名、私有目录、账号信息、日志与运行数据；`.preview/` 只作本地证据，不进提交。

- 新控件要有稳定 `AutomationProperties.AutomationId`，行控件还要 `AutomationProperties.Name`（含仓库名/版本号），否则键盘与读屏都读不出来。
- 交付说明写清楚：改了哪些文件、键盘路径走通到哪一层、哪些没验（例如无法看图时明说观感未验收）。

## 8. 不要做

- 不为了好看引入自定义 ControlTemplate 替代平台控件。
- 不在 XAML 里写死颜色、字号魔法数字、绝对路径。
- 不用 `ContentDialog` 做非阻塞提示（用 `InfoBar` / 行内状态）。
- 不删旧逻辑的同时把新逻辑留成半截：删掉旧数据源就要同时接上新数据源、新空态与新错误态。
