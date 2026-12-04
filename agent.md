# agent.md · 界面控件开发约定

给以后动前端的人（和 AI）看的。这里只写**必须遵守的硬约定**和它们对应的真实 API，
不写设计理念。违反其中任何一条，界面上都会出现肉眼可见的不一致：

- 圆角不跟窗口风格（Win10 还留着圆角）
- 图标在 Win11 上变成实心/方框
- 换了主题色但某个面板还是旧色
- 键盘走位跳格、按 Enter 打不开
- 面板开了没声音、或连按 ESC 叠音

---

## 1. 创建按钮与容器

**用现成样式，别自己拼**：

| 用途 | 用什么 |
|---|---|
| 主界面实心按钮 | `Template="{StaticResource SolidSurfaceButtonTemplate}"` |
| 设置页卡片 | `Style="{StaticResource AppearanceCardStyle}"` |
| 设置左栏分类按钮 | `Style="{StaticResource CategoryButtonStyle}"` |
| 设置页标签文字 | `Style="{StaticResource AppearanceLabelStyle}"` |
| 设置页下拉 | `Style="{StaticResource AppearanceComboBoxStyle}"` |
| 日志页按钮 | `Style="{StaticResource SavesActionButtonStyle}"`（仓库页同名风格） |

**颜色一律从调色板取**，不要写死色值：

```csharp
SetBrush(Root.Resources, "LineBrush", _palette.Line);      // MainWindow.Appearance.cs
var line = (Brush)Root.Resources["LineBrush"];
```

调色板来源是 `LauncherPalette`，主题色由 `LauncherAppearanceSettings` 决定。
写死颜色在切换主题色（罪城粉 / 蓝调 / 用户自选）时会被漏掉。

**AutomationId 必须给**，且要稳定：

```xml
AutomationProperties.AutomationId="SettingsGeneralButton"
```

不要依赖自动生成的 `btn-xxx-1a2b`（每次运行都会变，UI 自动化会失效）。

---

## 2. 圆角：一律不写死

窗口风格切 Win10 时全局要变直角，切 Win11 恢复设计圆角。硬编码 `CornerRadius` 是
漏网的主要原因。

**XAML 里**：能不加就不加。需要卡片/按钮造型时用样式，不要逐个元素写 `CornerRadius`。
确实必须写死的（例如图标底、标记条），保持字面量即可 —— 圆角引擎会把它当"设计值"登记。

**代码里动态创建的控件**，建完立刻过一遍：

```csharp
LauncherCornerStyle.Sweep(row.Card);                 // 整棵子树
LauncherCornerStyle.Apply(badge, Border.CornerRadiusProperty, 6);  // 单个属性
```

`LauncherCornerStyle`（`src/MainWindow/LauncherCornerStyle.cs`）只登记**设计值**，
Win11 切回来靠这张表还原；主题资源与 `TemplateBinding` 驱动的元素不进表，跟着
`ControlCornerRadius` / `OverlayCornerRadius` 走。

**弹出层**（Popup / Flyout / 覆盖层）不在主可视树上，要在打开时补一次：
参考 `MainWindow.Tasks.cs` 里 `SyncCornerRadiiAfterLayout(ParamsFlyout)`、
`MainWindow.Themes.cs` 的 `DropDownOpened` 补扫。

---

## 3. 图标字体

```xml
<FontIcon Glyph="&#xE713;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="21" />
```

- **必须**写这个带回退的字体栈，不要写死 `Segoe MDL2 Assets`
- 运行时会按窗口风格覆盖：Win11 → Fluent Icons，Win10 → 纯 MDL2
- **要"两种风格看起来一致"的图标**（例如存档图标，同一码位在 Fluent 里是实心），
  加 `Tag="KeepLegacyIconFont"`，表示不要跟随窗口风格：

```xml
<FontIcon x:Name="SavesIcon" Glyph="&#xE8B7" FontFamily="Segoe MDL2 Assets"
          Tag="KeepLegacyIconFont" />
```

---

## 4. 音效接入

面板不自己播声音，只发事件，由主窗口统一播：

```csharp
// 面板侧
public event EventHandler<string>? SoundRequested;
SoundRequested?.Invoke(this, "selected");

// 主窗口侧（已接好，新增面板照抄一行）
ParamsFlyout.SoundRequested += (_, id) => PlayThemeSound(id);
```

**action id 语义**（`src/Theme/LauncherThemeSoundPlayer.cs` 的 `FindSound`）：

| id | 用在哪 |
|---|---|
| `selected` | 按下/点击，**含一级进二级** |
| `select` | 同层内移动选中项 |
| `progress` | 拖动进度 |
| `back` | 返回 / 关闭 / ESC |
| `toggle` | 开关 |

规则：

- 换层：一级 → 二级用 `selected`，二级 → 一级用 `back`
- 不要在同一次交互里叠发两声音效
- 面板已在关闭中时不要再发（连按 ESC 不许叠音）
- 确认/提交类操作不套 `back`

---

## 5. 键盘与焦点

**主界面**的走位是登记制的：

```csharp
_spatialControls.AddRange(new Control[] { GreetingAvatarButton, RepositoryPicker,
    SettingsButton, LaunchButton, ForceStopButton, ParamsButton });
_mainFocusFrost.Attach(control);        // 焦点霜化，否则键盘焦点没视觉
```

新增可聚焦控件要同时做三件事，少一件就会跳格或没焦点框：

1. 加进 `_spatialControls`
2. `_mainFocusFrost.Attach(...)`
3. 需要特例走向时在 `FindSpatialNeighbor` 里显式返回（例如快捷栏关闭时
   「一键部署 ← 设置 ← 账号」这条链）

**面板**打开后要把焦点交给第一个可操作项，且必须延后到布局之后
（刚撕掉 `Collapsed` 的元素立刻 `Focus` 会被丢掉）：

```csharp
DeferFocus(SearchToggle, FocusState.Programmatic);   // LauncherRepositoryPickerPanel
```

**Enter 打开**：自定义 `ControlTemplate` 的按钮要自己处理 `KeyDown`，不要指望
默认行为；处理完把 `args.Handled = true`，否则同一个键会被下层再消费一次。

**返回键**：二级页面先回一级，再退出（见 `SettingsPane.ShowCategoryList()`）。
不要一步退到底。

---

## 6. 文案本地化

四条语言表都要加：`launcher-strings.json` 的 `zh-CN` / `en` / `ja` / `zh-Hant`，
键名风格跟随现有前缀（`settingsXxx` / `appearanceXxx` / `repositoryXxx` / `consoleXxx`）。

改完**必须重压内嵌资源**，否则界面显示的是原始键名：

```powershell
pwsh -NoProfile -File tools/Compress-Resources.ps1 -Root "."
```

`Resources/compiled/*.gz` 是内嵌资源，是要提交的（不是构建产物）。

---

## 7. 提交前自检

```
dotnet build LauncherVI.csproj -c Debug            # 0 error 0 warning
dotnet run --project tests/repository-builds/RepositoryBuildChecks.csproj -c Debug
dotnet run --project tests/adapter-contract/AdapterContractChecks.csproj -c Debug
pwsh -NoProfile -File tools/Compress-Resources.ps1 -Root "."
```

然后真机看一眼：**Win11 与 Win10 各切一次**，确认这张表里没有一项是坏的：

| 检查项 | 期望 |
|---|---|
| 圆角 | Win10 全直角，切回 Win11 恢复设计圆角 |
| 图标 | 两个风格都不出现方框/实心错位 |
| 主题色 | 换成罪城粉/其它预设，面板颜色跟着变 |
| 键盘 | Tab/方向键不跳格，Enter 能打开，ESC 能退一层 |
| 音效 | 按下有声、返回有声，连按 ESC 不叠音 |
