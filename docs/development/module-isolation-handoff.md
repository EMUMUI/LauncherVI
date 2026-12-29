# Launcher VI 2.0 模块化交接

**[PR #281](https://github.com/YunxiRamito/LauncherVI/pull/281) 保留草稿。** 以 2.0.0-alpha.2 的 `fc0da0c` 为基线，`445b71c` 接续 `b6621b4`。后续改动先查 [Core 与十二个业务模块](module-architecture.md)，按 [计划表](module-isolation-plan.md#接手计划) 选专项。旧分支的 `84273bf` 已移植，无需重复合入。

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

## 本轮之后从哪里继续

1. [GameLaunchFlow](../../src/Launch/GameLaunchFlow.cs) 已接管准备期、失败归类与监视器收尾。[GameProcessHandoff](../../src/Launch/GameProcessHandoff.cs) 负责进程交接，[GameExitFlow](../../src/Launch/GameExitFlow.cs) 与 [GameExitRetry](../../src/Launch/GameExitRetry.cs) 负责退出与重试。保留 [LaunchSessions](../../src/Launch/LaunchSessions.cs) 的单一会话所有权。后续继续提取窗口中的启动计划衔接、采样和弹窗协调。
2. [账号偏好](../../src/Account/AccountPreferences.cs)、[更新发现](../../src/Updates/UpdateDiscovery.cs) 和 [包传输](../../src/Updates/UpdatePackageTransfer.cs) 已有迟到响应与取消回放。继续检查设置写入的拒绝路径、外观共享状态及其他工坊订阅。
3. 用隔离的游戏副本验证真实窗口交接、停止、崩溃、重试失败、选档与恢复。另验插件开关的四语界面、触发真实升级后的启动及回滚。子进程、模拟 HTTP 和合成安装目录只覆盖对应协议与状态机。按当前 PR 提交核对远端 CI，再决定是否转正式评审。

## 回退

未合并时保留交接分支，另用独立工作副本构建上游基线进行对照。若已合并，按实际合并方式回退该 PR 的合并提交或对应提交组。保留存档、备份、用户设置和插件目录。旧版宿主可能不识别严格模式，回退前在隔离环境禁用第三方 DLL，并重新验证加载策略。

[开发总结](module-isolation-summary.md) · [历史审计](module-isolation-audit.md) · [开发约定](../../AGENTS.md)
