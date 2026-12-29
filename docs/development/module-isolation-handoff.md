# Launcher VI 2.0 模块化交接

**[PR #281](https://github.com/YunxiRamito/LauncherVI/pull/281) 保留草稿。** 以 2.0.0-alpha.2 的 `fc0da0c` 为基线，首轮 Core 接入已在 [`88e44c2` 上通过 CI](https://github.com/YunxiRamito/LauncherVI/actions/runs/52547073163)。本轮继续核对退出采样、下载交接、工坊通知、外观写入和插件授权。后续改动先查 [Core 与十二个业务模块](module-architecture.md)，按 [计划表](module-isolation-plan.md#接手计划) 选专项。旧分支的 `84273bf` 已移植，无需重复合入。

## 接手步骤

在干净的 Windows 工作副本中执行。先按[开发验证说明](verification.md)准备桌面构建环境，给 `GTAVI_TMP` 分配本轮独占的测试目录。托管工作区由运行器提供。旧着色器用例会应用实际的隐私路径规则，请使用普通目录名，避免包含 `session` 等敏感关键字。

```powershell
git fetch https://github.com/EMUMUI/LauncherVI.git refs/heads/refactor/module-boundaries-alpha2
git switch -c work/module-isolation FETCH_HEAD
git log --oneline fc0da0c..HEAD
git diff --check fc0da0c...HEAD
dotnet build LauncherVI.csproj -c Debug -r win-x64 -p:LauncherSkipNativeBootstrap=true -warnaserror
dotnet run --project tests/module-isolation
dotnet run --project tests/launch-actions -- $env:GTAVI_TMP
dotnet run --project tests/game-exit
dotnet run --project tests/account-session -- --callback-only
dotnet run --project tests/workshop-store -- --mod-menu
dotnet run --project tests/workshop-store -- --packs
dotnet run --project tests/workshop-store -- --mod-updates
dotnet run --project tests/workshop-store -- --update-notifications
dotnet run --project tests/workshop-store -- --install-notifications
dotnet run --project tests/appearance-accent
dotnet run --project tests/connection-smoke -- --settings-commit
dotnet run --project tests/plugin-manifest -- --startup-policy
dotnet run --project tests/plugin-manifest -- --launch-contract
dotnet run --project tests/plugin-manifest/host
dotnet run --project Updates/test/UpdateChecks.csproj -- $env:GTAVI_TMP --coordinator-only
dotnet run --project tests/settings-commit
dotnet run --project tests/launch-recovery
dotnet run --project tests/launch-progress
dotnet run --project tests/game-settings-session
dotnet run --project tests/shader-cleanup
```

上述命令按改动选用。插件宿主探针需要先构建 Debug win-x64。上述启动器构建跳过原生引导，只覆盖托管桌面部分。需要复现窗口故障时，在独立测试目录执行以下命令。脚本会启动多个窗口，结束后重新构建普通版本。带注入开关的产物不得发布。

```powershell
dotnet build LauncherVI.csproj -c Debug -r win-x64 -p:LauncherModuleFaultTests=true -p:LauncherSkipNativeBootstrap=true
pwsh -File tests/module-isolation/verify-startup.ps1
dotnet build LauncherVI.csproj -c Debug -r win-x64 -p:LauncherSkipNativeBootstrap=true
```

只复测一个故障点时可执行 `pwsh -File tests/module-isolation/verify-startup.ps1 -ModuleName InitializeLauncherNotices`。该脚本设置 `LAUNCHER_VI_PROBE=repository`，会主动跳过开场动画。验收默认动画时应关闭测试探针，使用默认动效、已完成引导的隔离数据冷启动。托盘恢复和协议唤起不适合作为默认开场的验收依据。

## 本轮之后从哪里继续

1. [GameLaunchFlow](../../src/Launch/GameLaunchFlow.cs) 接管准备期，[GameProcessHandoff](../../src/Launch/GameProcessHandoff.cs) 负责进程交接。[运行采样](../../src/Launch/GameRunSampling.cs)、[退出判定](../../src/Launch/GameExitFlow.cs) 与 [重试](../../src/Launch/GameExitRetry.cs) 共用 [同一次启动](../../src/Launch/LaunchSessions.cs)。后续拆分窗口里的启动计划衔接和弹窗协调时，保留准备中断后继续观察进程的路径。
2. [账号偏好](../../src/Account/AccountPreferences.cs)、[更新发现](../../src/Updates/UpdateDiscovery.cs) 和 [包传输](../../src/Updates/UpdatePackageTransfer.cs) 已有迟到响应与取消回放。检查剩余窗口逻辑时区分网络下载和已验签的本地暂存包，后者可离线交接。
3. [工坊绑定](../../src/Settings/SettingsPane.WorkshopBindings.cs) 有检查、安装及解绑的回放。新增通知要标明接收方，保留主动请求的返回值。[外观写入](../../src/Settings/LauncherAppearance.Commit.cs) 在替换主文件后才轮换备份。桌面与 MCP 共用写入锁，第三方编辑器不参与该锁，替换前的内容复核无法彻底消除外部竞争。
4. 转正式评审前，用隔离游戏副本验证窗口交接、停止、崩溃、重试失败、选档与恢复。使用候选安装包验证升级后启动及回滚。按[验证说明](verification.md)核对插件开关的四语交互并检查实际窗口布局。子进程、离屏控件、模拟 HTTP 和合成安装目录只覆盖各自场景。远端 CI、注入结果和实机验收都要记录对应的提交号。

## 回退

本轮增量以 `88e44c2` 为对照。旧版无法核验新的 `mods-dir` 核心 DLL 清单。回退前先用支持该清单的版本备份个人配置并卸载对应模组包，保留其他工坊安装记录。详见[模组包中的菜单](../mod-menu.md#模组包中的菜单)。

未合并时保留交接分支，另用独立工作副本构建上游基线进行对照。若已合并，按实际合并方式回退该 PR 的合并提交或对应提交组。保留存档、备份、用户设置和插件目录。旧版宿主可能不识别严格模式，回退前在隔离环境禁用第三方 DLL，并重新验证加载策略。

[开发总结](module-isolation-summary.md) · [历史审计](module-isolation-audit.md) · [开发约定](../../AGENTS.md)
