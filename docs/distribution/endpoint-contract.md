# 下载端点契约

客户端只通过 `assetId` 下载，端点负责鉴权、额度和字节流。URL 前缀可以换（对象存储/CDN），**语义不能变**。

## 请求

```
GET  /api/launcher/downloads/<assetId>      # 取字节
HEAD /api/launcher/downloads/<assetId>      # 只取元数据，不计额度
GET  /api/launcher/quota                    # 额度快照
```

## 状态码

| 码 | 场景 |
|---|---|
| `200` | 完整文件；`Content-Length` 必须等于目录里的 `sizeBytes` |
| `206` | 带 `Range` 的单段续传，回 `Content-Range` |
| `302` | 分流到对象存储/CDN 的直链（客户端会跟随；跨域跳转时不要指望客户端带 `Range` 过去） |
| `401` | 令牌失效：`launcher_authorization_expired`，**不得**降级成游客 |
| `404` | `assetId` 不在目录里 |
| `416` | `Range` 越界 |
| `429` | 额度不足，带 `Retry-After` 与 `quota`（含 `remainingBytes`、`resetAt`） |
| `503` | 制品缺失，或磁盘大小与目录不一致（`asset_unavailable` / `asset_mismatch`） |

## 额度

- 游客按客户端地址计，账号按不可变账号 ID 计，两者额度独立。
- 按**实际成功写出的字节**结算，不按点击次数、不按整包大小预估。
- `Range`、并发、重试共享同一份额度。
- 响应头带 `X-Quota-Scope`（`account` / `guest`）与 `X-Quota-Remaining`。

> 包里最好别超过游客额度（默认 50 MiB/小时），否则游客一小时下不完一个包。剥离符号通常就够进额度了。

## 存储解析（服务端内部）

目录里的 `storagePath` 是**本站私有存储键，不是 URL**：

- 老后端：去掉开头的 `launcher_repo/`，拼到制品根目录下；
- 对象存储：用 `objectKey` 取对象，`storage` 字段区分后端，迁移期允许两种共存；
- 越界路径（`..`、绝对路径）在装载目录时就要丢弃。

## 客户端侧行为（供对照）

1. 先读目录拿到 `assetId` / `sizeBytes` / `sha256`；
2. 下载时发 `Range` 续传，落盘后整体校验 SHA-256；
3. `429` 按 `Retry-After` 重试或提示额度，`401` 提示重新登录，`503` 报制品不可用并保留本地已装版本；
4. 校验通过才登记安装记录，失败不登记。
