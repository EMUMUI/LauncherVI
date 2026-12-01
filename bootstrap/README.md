# Launcher VI：本机运行时与修复

此启动引导只用于发布的 Windows x64 目录；开发用 `dotnet build` 仍使用 SDK 的 apphost。健康的完整包离线运行，不要求用户预先安装 .NET。

- 发布入口 `LauncherVI.exe` 是原生程序。它检查随包的 .NET 文件清单，再在**原进程**中调用安装目录的 hostfxr，保留命令行参数、文件版本和更新握手需要的进程身份。`LauncherVI.exe --probe-runtime` 只检查，不打开界面或联网（就绪 0、缺运行时 110、安装包或清单异常 111）。
- 正常启动发现缺失的 .NET 文件时，先询问；取消即退出。确认后启动独立的 Windows .NET Framework 4.x 下载小程序（不依赖待修复的 .NET 8 或 PowerShell 脚本），不安装系统组件或请求管理员权限。只补已锁定版本的 x64 .NET 文件；启动器自身、Windows App SDK、主题等损坏时用完整包修复。下载失败或安装目录不可写时，不自动降低安全要求。
- 发布构建除项目原有 SDK 外需要 PowerShell 7、Windows 自带的 .NET Framework 4.x C# 编译器和 Windows x64 MinGW-w64 C++17 (`g++.exe` 在 `PATH` 或 `LAUNCHER_MINGW_BIN` 指向其目录)。构建会比对发布目录中受管理文件的 SHA-256 与已提交的微软运行时清单；升级 SDK 或 runtime pack 后如不匹配应更新清单，不能跳过校验。
- 升级运行时版本时，从微软官方 .NET 8 发布元数据下载相应 `releases.json` 和 win-x64 Runtime ZIP，然后运行 `python bootstrap/refresh-runtime-catalog.py <releases.json> <runtime.zip> <干净的自包含构建输出>`。脚本验证 ZIP 的 SHA-512，逐项比对 .NET 文件，成功才更新本目录的两个 `LauncherVI.runtime-*` 文件；将它们和项目版本一起审阅。日常构建直接使用提交的清单，不需要重新下载运行时。

此功能与启动器版本更新分开：修复下载不使用更新 Feed；应用自更新仍需内置的正式信任配置、验证过的 ZIP、进程交接与健康检查。
