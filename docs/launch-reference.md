# VILauncher 启动逻辑研究与部署脚本规约

研究日期：2026-11-28
上游：[`dazacode/vilauncher`](https://github.com/dazacode/vilauncher)
固定源码提交：[`cf31e79d21713b7390ceb84ba60c73b6b8ff0ead`](https://github.com/dazacode/vilauncher/commit/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead)

本文只记录对该固定提交的静态源码阅读结果，没有运行上游程序或其构建脚本，没有下载游戏文件或上游二进制。后续实现本项目启动/部署功能前，应重新审阅当前脚本和其输入；本文不是对上游安全性的认证。

## 实际启动链路

1. React 前端通过 `PrimaryAction` 计算当前按钮状态。Play 状态点击后发出 `play` action；Install/Update 状态发出 `install` action。Play 可先要求选择启动预设，随后按流程处理存档，再进入启动。源码：[primary-action.tsx](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src/features/library/primary-action.tsx#L23-L53)、[actions.rs](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/launcher/actions.rs#L392-L496)。
2. 前端 API 在 Tauri 环境通过 `invoke("act", { action })` 把 action 交给 Rust 后端；纯浏览器开发预览使用 mock backend，不直接启动程序。源码：[api.ts](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src/lib/api.ts#L20-L52)。
3. 安装 Git 项目时，后端先将源码浅克隆到启动器 workspace 的 `repos/<repo-slug>`。初次克隆指定项目分支（若有），否则采用 Git 默认 HEAD；更新时 `git fetch --depth 1 origin <branch-or-HEAD>`，保存未提交改动补丁后将工作树 reset 到 `FETCH_HEAD`。之后初始化子模块并调用 Cargo 构建。源码：[launcher.rs install](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/launcher.rs#L2142-L2236)、[build_project](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/launcher.rs#L2302-L2378)。因此上游通常记录构建后的 Git HEAD，但**首次安装并非天然固定到一个预审 commit**。
4. ZIP 导入支持两类输入：含可识别程序的预构建包，或含 `Cargo.toml` 的源码树。解包限制条目数和总展开大小，拒绝不安全路径；ZIP 源码不会执行伴随脚本来构建。源码：[build_zip.rs](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/build_zip.rs#L36-L156)。
5. 已有本地构建以本机可执行文件路径登记，不由启动器下载或重建。上游区分 Git、ZIP 与 local 项目；预构建 ZIP 和本地项目可由其程序直接运行；Victory 类构建则由其 runner 传入游戏可执行文件及参数。源码：[Project 类型](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/launcher.rs#L55-L105)、[可执行文件选择](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/launcher.rs#L2679-L2720)、[play](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/launcher.rs#L3990-L4127)。
6. Play 前会检查项目可执行文件、运行可快速修复的已知问题，并检查游戏文件。默认 Victory 路径由 launcher runner 启动，再传入用户游戏目录下的 `game_scarlett_master.exe`；该目录必须含程序、配置和若干 RPF 档案。游戏目录来自用户保存/选择的路径；源码另有查找已移动游戏文件的流程。源码：[游戏文件检查](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/launcher.rs#L3190-L3240)、[启动参数](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/launcher.rs#L4044-L4127)。README 明确声明不包含、不下载游戏文件：[README](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/README.md#L11-L16)。

## 更新、校验与回滚

- 项目更新在覆盖构建前保留当前构建和 commit 标记；构建失败时尝试恢复旧构建。用户未提交的源码改动会先保存成补丁。手动回滚交换当前与上一个构建，并交换对应 commit 标记；这是单层回滚，不是任意版本历史。[更新与失败恢复](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/launcher.rs#L2173-L2235)、[回滚](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/previous.rs#L67-L163)。
- 启动器自身的 Windows/macOS 更新从 GitHub Release 读取资产大小与 SHA-256 digest，下载后校验；替换前再次校验落盘文件。此校验机制用于启动器发布资产，不能推断为每个项目 Git 源码或导入 ZIP 都做了密码学来源校验。[更新下载校验](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/updater.rs#L132-L212)、[Windows 替换](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/src-tauri/src/updater.rs#L215-L265)。
- 授权：固定提交 README 标示 GPL-3.0-or-later，并说明修改后分发需遵守 GPL、保留版权/许可/致谢并标注改动。我们只参考行为和安全属性，不复制其代码；若以后复制或改编代码，需先完成许可证兼容审查并履行对应义务。[LICENSE](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/LICENSE)、[README 许可说明](https://github.com/dazacode/vilauncher/blob/cf31e79d21713b7390ceb84ba60c73b6b8ff0ead/README.md#L27-L40)。

## 未核实事项

- 本次没有实际执行任何安装、更新、启动、回滚流程；行为结论来自源码静态追踪。
- 没有审查每种项目各自的构建产物、运行时依赖或任意上游项目的自定义脚本。导入内容和外部项目本身仍可能不可信。
- 此处不推断 Rockstar/Rockstar Games Launcher/Steam/Epic 的授权语义、文件完整性或自动发现覆盖范围；若本项目需要这些能力，应针对获准使用的安装路径单独设计和验证。
- Git 默认分支随远端变化；源码中 fetch 到的分支头也可能移动。构建记录 commit 不能替代在执行前审核来源、固定输入并校验输出。

## GTAVI_LAUNCHER 部署脚本规约

目标是每个仓库配置一份**经审阅、显式调用**的本地部署脚本。启动器管理面板可以展示仓库和脚本状态，但仓库目录 API、仓库 README、远程配置或用户提供的任意命令都不得成为自动执行入口。

1. 使用稳定且唯一的 `repositoryId` 绑定配置，不能用可变显示名、目录扫描结果或 URL 临时拼接脚本路径。每个 ID 在本地受控注册表中明确指向一个审核过的脚本、允许的参数 schema、仓库根目录及部署目标。
2. 执行前要求用户选择/确认目标仓库与绝对路径；规范化路径并验证其位于允许的目标根目录内。拒绝空路径、相对路径、路径穿越、重解析点逃逸和未登记目标。不要从远端读取路径后直接写入。
3. 源码部署必须配置完整 commit SHA（40 位十六进制），先获取并确认该对象属于登记的远端，再 detached checkout 固定 commit；不允许 `main`、`latest`、tag 未解析值或 README 命令充当部署版本。记录 repositoryId、远端、commit、脚本版本、目标路径和执行结果。
4. ZIP/Release 资产需固定版本及预期 SHA-256；校验下载字节和解压清单，限制文件数、展开大小、路径穿越及符号链接逃逸。已有本地版本则要求用户显式选取并校验可执行文件/必要结构，不静默覆盖。
5. 部署前对目标做备份或建立可恢复的版本目录；先写入临时 staging 目录，在校验成功后原子切换。失败时恢复旧版本，并保留明确日志。回滚只操作该 repositoryId 登记的目标及其本次备份，不能递归删除未确认的路径。
6. 启动游戏前将“选择/部署”和“启动”分开。由仓库配置声明准确 exe、工作目录、参数和环境变量；绝对路径启动，不依赖当前进程目录或 PATH 偶然命中。工作目录必须显式验证，参数使用参数数组而非 shell 拼接；环境变量采用 allowlist。不得静默从不相关目录搜索或下载游戏文件。
7. 部署脚本仅能由本地受信配置显式调用。任何更新都先显示仓库、固定 commit/版本、目标路径、预期变更和回滚方案，再由用户确认；管理后台的元数据只能提供展示信息，不能提供可执行命令或覆盖本地审核配置。

初期建议注册表只包含 `repositoryId`、本地脚本相对路径、脚本 SHA-256、固定来源与 commit、允许目标根目录、部署版本目录规则、启动 exe/working directory/参数 schema、验证和回滚入口。注册、配置格式和具体脚本需逐仓库审阅；本文不创建或运行真正的部署/启动逻辑。
