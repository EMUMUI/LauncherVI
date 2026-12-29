# Launcher VI 2.0 模块化交接

**当前为开发中间版本，暂缓合并。** 基线为 2.0.0-alpha.2 的 `fc0da0c`，业务代码截至 `d833ee1`。接手分支为 `EMUMUI/LauncherVI` 的 `refactor/module-boundaries-alpha2`。请保留后续文档提交。旧分支的 `84273bf` 已移植，无需重复合入。

## 接手步骤

在干净的 Windows 工作副本中执行。需要先按[开发验证说明](verification.md)准备桌面构建环境。

```powershell
git fetch https://github.com/EMUMUI/LauncherVI.git refs/heads/refactor/module-boundaries-alpha2
git switch -c work/module-isolation FETCH_HEAD
git log --oneline fc0da0c..HEAD
git diff --check fc0da0c...HEAD
dotnet build LauncherVI.csproj -c Debug -r win-x64 -p:LauncherSkipNativeBootstrap=true -warnaserror
dotnet run --project tests/module-isolation
dotnet run --project tests/settings-commit
dotnet run --project tests/launch-recovery
dotnet run --project tests/launch-progress
dotnet run --project tests/game-settings-session
dotnet run --project tests/shader-cleanup
```

上述启动器构建跳过原生引导，只覆盖托管桌面部分。需要复现窗口故障时，在独立测试目录执行以下命令。脚本会启动多个窗口，结束后重新构建普通版本。带注入开关的产物不得发布。

```powershell
dotnet build LauncherVI.csproj -c Debug -r win-x64 -p:LauncherModuleFaultTests=true -p:LauncherSkipNativeBootstrap=true
pwsh -File tests/module-isolation/verify-startup.ps1
dotnet build LauncherVI.csproj -c Debug -r win-x64 -p:LauncherSkipNativeBootstrap=true
```

## 下一步从游戏退出开始

先给 [WatchGameExitAsync](../../src/MainWindow/MainWindow.Launch.cs) 补行为回放。核对普通启动、自定义启动、Larp、Series S 和游戏设置会话入口。现有 [LaunchSessions](../../src/Launch/LaunchSessions.cs) 拥有会话，[GameExitTasks](../../src/Launch/GameExitTasks.cs) 分别观察记录、恢复快照和指标任务。保留这两个所有者。

1. 退出前捕获进程证据。强停或正常退出不得触发崩溃重试。自定义程序名不得进入公开诊断。
2. 释放进程前启动记录和快照写入。模拟写入异常与超时，确认释放只发生一次，托盘延迟退出可完成，基准采样等待必定结束。
3. 旧会话退出不能恢复新会话窗口。重试前先完成原采样，重试失败仍能显示原崩溃诊断。窗口关闭后禁止弹窗。
4. 再拆 RunLaunchFlowAsync，保留阶段顺序、用户取消和失败补偿。其余任务见[接手计划](module-isolation-plan.md#接手计划)。

## 回退

未合并时保留交接分支，另用独立工作副本构建上游基线进行对照。若已合并，按实际合并方式回退该 PR 的合并提交或对应提交组。保留存档、备份、用户设置和插件目录。旧版宿主可能不识别严格模式，回退前在隔离环境禁用第三方 DLL，并重新验证加载策略。

[开发总结](module-isolation-summary.md) · [历史审计](module-isolation-audit.md) · [开发约定](../../AGENTS.md)
