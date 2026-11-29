# Launcher VI 协议链接

## 注册

从启动器发布目录运行 `Register-LauncherProtocol.ps1`。脚本只为当前 Windows 用户写入 `HKCU\Software\Classes\ramirinkovi`，不需要管理员权限。脚本应与 `LauncherVI.exe` 放在同一目录；构建和发布会自动复制脚本。

卸载协议时，在同一目录运行 `Unregister-LauncherProtocol.ps1`。它会核对注册标记和可执行文件路径，只移除属于当前目录的 Launcher VI 注册。

## 支持的链接

- `ramirinkovi://`、`ramirinkovi://open` 或 `ramirinkovi://launcher`：回到当前安装目录已打开的启动器窗口；若未运行则打开主界面。
- `ramirinkovi://account`：打开设置中的账号页。

浏览器可能在打开桌面应用前显示系统确认。未注册协议或未安装启动器时，链接无法打开应用。

账号授权仍使用 PKCE 和随机本机回环地址。网页同意授权后，回执页尝试通过 `ramirinkovi://` 回到已打开的启动器，也保留「打开 Launcher VI」链接。若浏览器拦截自动跳转，请点击该链接并按提示确认。应将协议注册到正在使用的新版 Launcher VI。

协议只处理上述固定路由，不接受查询参数、片段或任意路径。不要把授权码、令牌或个人资料放进 `ramirinkovi://` 链接。
