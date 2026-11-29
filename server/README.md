# Launcher VI 管理服务

独立 Node.js 18+ 服务，无第三方运行时依赖。公开介绍页为 `/vi/`，管理控制台为 `/vi/console/`；旧 `/console` 路径保留兼容。匿名 `GET /api/launcher/config` 供启动器读取；`/api/launcher/notes` 仅提供已发布的四语更新日志。机器接入文档位于 `/vi/console/api/`，OpenAPI JSON 位于 `/vi/console/openapi.json`。生产请使用仍受支持的 Node.js LTS。

## 本地启动

在此 `server` 目录运行 `node .\server.js`（PowerShell）或 `node server.js`。默认入口为 `http://127.0.0.1:8788/vi/console/`（本地同时提供 `/vi/` 介绍页）；未设置管理密钥时，只有公开配置可读，管理数据不可读、不可写。

需要试编辑时，另开 PowerShell 7，在此目录执行以下命令。使用仅本地测试的临时密钥，不要复用生产密钥：

```powershell
$env:LAUNCHER_ADMIN_KEY = Read-Host '输入一次性测试密钥（至少 32 字节）' -MaskInput
$env:LAUNCHER_DEFAULTS_FILE = 'server/test/fixtures/launcher-defaults.json'
$env:LAUNCHER_DATA_DIR = "server/.test-tmp/manual-$([Guid]::NewGuid().ToString('N'))"
$env:LAUNCHER_HOST = '127.0.0.1'
$env:LAUNCHER_PORT = '8789'
Remove-Item Env:LAUNCHER_PUBLIC_ORIGIN, Env:LAUNCHER_COOKIE_SECURE -ErrorAction SilentlyContinue
node .\server.js
```

打开 `http://127.0.0.1:8789/vi/console/`，用刚输入的密钥登录。测试后关闭该终端；要继续使用同一测试数据，保留其 `LAUNCHER_DATA_DIR` 路径。

## 环境变量

| 变量 | 默认 | 用途 |
| --- | --- | --- |
| `LAUNCHER_HOST` | `127.0.0.1` | 只接受回环地址 `127.0.0.1` 或 `::1`。 |
| `LAUNCHER_PORT` | `8788` | 本地监听端口。 |
| `LAUNCHER_ADMIN_KEY` | 未设置 | 管理密钥。生产由服务管理器注入，建议用 32 个随机字节生成；不写入源码、日志或版本库。 |
| `LAUNCHER_PUBLIC_ORIGIN` | 未设置 | 生产设为 `https://launcher.vi.ramirinko.top`。未设时，仅允许匹配本地端口的回环地址。 |
| `LAUNCHER_COOKIE_SECURE` | 跟随 Origin | HTTPS 时自动启用；可显式设 `true`，不能关。 |
| `LAUNCHER_DATA_DIR` | `server/data` | 持久化目录，相对路径以 `GTAVI_LAUNCHER` 为基准。生产建议使用发布目录之外可备份的本地数据目录，仅服务帐号可写。 |
| `LAUNCHER_DEFAULTS_FILE` | `launcher-defaults.json` | 种子 JSON，相对路径以 `GTAVI_LAUNCHER` 为基准；只读。 |

首次启动读取种子；首次保存生成数据目录下的 `config.json`，以后优先读该文件。存盘先在同目录写入临时文件并刷盘，再原子替换。HTTPS 模式下，没有有效的种子或持久文件就不启动。一个数据目录只运行一个服务进程，不共享给多个副本。

## 配置约定

- 公开配置仍是约定的 `version: 1` 格式；仓库和问候语只返回启用项，并保留列表顺序。`id` 建立后不随编辑或排序改变，不额外增加 `priority` 字段。
- 问候语的简体中文存入 `text`，已启用条目必须保存英语与日语译文。繁体中文由客户端从简体转换。问候语按客户端本地时间与列表顺序匹配。`days` 用 `0` 表示周日、`6` 表示周六；空数组表示每天。
- 开始时刻算入，结束时刻不算入。两项均留空表示全天，相同时间不允许。跨午夜按周期的**开始日**匹配星期，例如周六 `22:00–02:00` 覆盖周日凌晨两点前。
- 仓库地址可空，是元数据，不执行。背景使用 `#RRGGBB`，也可填写公开 HTTPS 图片；只有主动点「预览图片」时，控制台浏览器才发起请求，不带 Referer，服务端不会抓图。不要在公开配置的 URL 中放私密链接或令牌。
- 管理接口 `/api/launcher/admin/config` 文件读写都要求登录。登录后 `GET` 取得配置和强 `ETag`；`PUT` 必须在 `If-Match` 中带回该标签，缺失返回 `428`，过期返回 `412` 并保留本地草稿。公开响应最多 384 KiB。

## 生产反代与回滚

为目标域名单独配置 HTTPS 虚拟主机，由反代转发到同机回环端口，保留 `Host`、请求本身的 `Origin`、`Cookie`、`ETag` 和 `If-Match`。不要伪造 `Origin`；应用不信任 `Forwarded` 或 `X-Forwarded-*`。示例放在已配置证书的 Nginx 虚拟主机内，不是部署脚本：

```nginx
location / {
    proxy_pass http://127.0.0.1:8788;
    proxy_set_header Host $http_host;
    proxy_cache off;
    gzip off;
    client_max_body_size 512k;
}
```

管理路由在反代及 CDN 均需绕过缓存，不改写会话 Cookie 或把强 ETag 降为弱 ETag。登录失败在单进程内共享限额，建议另在反代收紧 `/console` 和 `/api/launcher/admin/` 的访问来源或加限流，不限制公开配置。HTTPS 会话使用 `__Host-`、`Secure`、`HttpOnly`、`SameSite=Strict` Cookie；重启后需重新登录。

上线前备份有效的 `config.json`，同时记录服务版本与反代配置。紧急冻结写入可先取消管理密钥并重启，公开读取仍可用。要回退数据，停止服务，保留现行文件的备份，在同一数据目录原子替换为旧版本，再启动并读回公开接口；要回退程序，则还原之前的服务版本及其兼容的数据。不删除共享默认配置或持久化文件来代替回滚。

## 定向测试

在此目录运行 `node --test test/server.test.js`。测试使用 `test/fixtures` 和项目内临时目录，不写共享默认配置或正式数据。此版本仅本地验证，未部署。
