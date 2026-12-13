# AI 接入与本机文件

`LauncherVI.exe --mcp` 提供本机工具。官网 Remote MCP 提供公开网页资料。`get_local_hardware` 返回处理器、显卡、内存和系统摘要，`get_all_settings` 返回脱敏的启动器设置。

## 文件访问权限

- **只读**允许列目录和读 UTF-8 文本。外部目录需要授权。
- **总是询问（默认）**允许在明确识别的启动器目录内进行普通操作。外部目录需要确认。删除或覆盖还需单独确认。
- **完全放行**跳过逐次确认。首次启用须勾选确认。设置和聊天中会显示 Microsoft Fluent 的盾牌警告图标。

会话授权绑定目录、操作和方向（来源或目标），在新对话时清除。始终保护系统目录和已知凭据位置。拒绝网络路径、重解析点、硬链接和备用数据流。外部 stdio MCP 没有启动器内置确认弹窗，因此只允许无需确认的操作，也不继承内置对话的完全放行设置。

`file_list`、`file_read`、`file_create_directory`、`file_delete` 接收 `path`。`file_write` 另接收 `text`。`file_copy` 和 `file_move` 接收 `source` 与 `destination`。移动支持同卷普通文件，跨卷可分别复制和删除。删除接受单个文件或空目录。使用官方 AI 时，工具结果可能成为发送到站点的对话内容。

## 刷新 Skill

在 **设置 → AI 接入** 中点击 **刷新本地 MCP 与 Skill**。启动器重新扫描安装目录下的 `.agents/skills`，将新快照用于同一会话的下一轮。可用 `list_local_skills` 和 `read_local_skill` 查看和分页读取 Skill。外部 stdio 客户端可重连以重新获取工具清单。
