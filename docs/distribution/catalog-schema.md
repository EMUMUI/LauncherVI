# 目录与版本契约

`GET /repos` 返回一个仓库对象数组。客户端解析时**必须容错**：缺字段当作"不支持"，坏条目跳过，绝不因为一条坏数据整份目录失效。

## 仓库对象

```json
{
  "repo": "Owner/Name",
  "gpuVendor": "Nvidia",
  "category": "Nvidia",
  "icon": "https://example.com/assets/repo-icons/name.png",
  "title":        { "zh-CN": "…", "zh-TW": "…", "en": "…", "ja": "…" },
  "description":  { "zh-CN": "…", "zh-TW": "…", "en": "…", "ja": "…" },
  "versions": [ /* 版本对象，新的在前 */ ]
}
```

`category` 只允许 `Nvidia` / `AMD` / `Intel`；四语标题与简介不可用简体自动生成其它语言。

## 版本对象

```json
{
  "name": "20261202_3",
  "builtAt": "2026-12-03T00:00:00Z",
  "builds": [ /* 构建对象 */ ],
  "executable": { /* 等于 builds[0].executable，供旧读者使用 */ },
  "settings": [ /* 可调设置 */ ],
  "launch": { /* 启动契约 */ },
  "shaderCache": { /* 预编译契约 */ },
  "extras": [ /* 首次启动可补的可选文件 */ ]
}
```

### 版本名

`<上游日期>_<当天第几次构建>`，例如 `20261202_3`。目录名、`assetId`、`storagePath` 都用同一个名字。
同一上游版本重新构建就递增次数；客户端会把它显示成「2026-12-02 第3次构建」。

### 构建对象

```json
{
  "id": "nvidia-rtx",
  "label": { "zh-CN": "NVIDIA 专用构建", "…": "…" },
  "gpuCompatibility": { "vendors": ["Nvidia"], "architectures": [], "models": [] },
  "requires": ["NVIDIA DLSS runtime"],
  "executable": {
    "assetId": "darner-20261202_3-exe",
    "fileName": "darner.exe",
    "sizeBytes": 20221952,
    "sha256": "59ec4f75…",
    "entryPoint": "darner.exe",
    "storagePath": "launcher_repo/Darner/20261202_3/darner.exe",
    "configFile": "launcher_repo/Darner/20261202_3/version.json"
  }
}
```

- 只有**产物确实不同**（编译期 feature、厂商 SDK）才拆 `builds[]`；同一份字节不许包成两个厂商版本。
- `gpuCompatibility` 的空数组表示该维度不限，不表示探测成功。

## settings[]：可调设置

```json
{
  "key": "resolution",
  "label":       { "zh-CN": "分辨率", "…": "…" },
  "description": { "zh-CN": "…", "…": "…" },
  "type": "select",
  "default": "1440",
  "options": ["1440", "1080to1440", "4k"],
  "apply": { "kind": "argument", "name": "--res" }
}
```

`type`：`select` / `boolean` / `integer` / `number` / `text` / `path`。
`apply.kind`：

| kind | 行为 |
|---|---|
| `argument` | 生成独立 argv 项。`boolean` 为真时推 `apply.value`（缺省用 `apply.name`）；其它类型推 `apply.name` + 值 |
| `environment` | 写进子进程环境变量，值为设置的当前值 |

**硬要求**：这些开关必须能在二进制自己的 `--help` 里找到。写不存在的开关，客户端会报 `unexpected argument`。

## launch：启动契约

```json
{
  "workingDirectory": "{installDir}",
  "executable": "{installDir}/darner.exe",
  "arguments": ["play", "{gameExe}"],
  "environment": { "DARNER_HOME": "{dataDir}" },
  "readyMarker": { "mode": "window", "timeoutSeconds": 120 },
  "singleInstance": true,
  "installLayout": "insideGame"
}
```

占位符：`{installDir}` `{gameDir}` `{gameExe}` `{cacheDir}` `{dataDir}` `{userCacheDir}` `{repoSlug}` `{setting:<key>}`。
参数顺序是「子进程命令 → 设置派生开关」：`darner.exe play <exe> --res 1440` 合法，反过来会被 clap 拒绝。

## shaderCache：预编译契约

```json
{
  "supported": true,
  "settingKey": "",
  "environmentVariable": "DARNER_CACHE_DIR",
  "defaultPath": "{cacheDir}",
  "precompile": {
    "arguments": ["preload", "{gameDir}", "--all"],
    "workingDirectory": "{installDir}",
    "environment": { "DARNER_WINDOW_OFFSCREEN": "1" }
  }
}
```

- `supported: false` + `precompile: null` 表示这个端口没有预编译步骤（它自己在启动时翻译），客户端就不显示「编译着色器」。
- 少写 `--all` 只会预热"用得着的那部分"，剩下的在游戏里现编译，直接掉到个位数帧率。

## extras[]：首次启动可补的可选文件

```json
{
  "id": "dlss",
  "title": { "zh-CN": "需要 NVIDIA DLSS 文件", "…": "…" },
  "body":  { "zh-CN": "…", "…": "…" },
  "downloading": { "zh-CN": "正在下载 NVIDIA DLSS 文件…", "…": "…" },
  "target": "{dataDir}/nvidia-sdk",
  "marker": "sl.interposer.dll",
  "command": ["get-dlss"],
  "settingKey": "dlss",
  "skipWhen": ["off"]
}
```

客户端在启动前检查 `target/marker` 是否存在；不存在且 `settingKey` 的取值不在 `skipWhen` 里，就弹窗询问，用户同意后跑 `command`（端口自己的子命令）。用户选「跳过」会被记住，不再追问。

## 进度契约（可选，按需补）

```json
"progress": [
  { "stage": "precompile", "pattern": "(?<current>\\d+)\\s+of\\s+(?<total>\\d+)", "band": [30, 95], "indeterminate": false },
  { "stage": "startup",    "pattern": "(?<percent>\\d+)\\s*%",                 "band": [95, 99], "indeterminate": true }
]
```

端口不打这些也能用——客户端的解析器已经认常见形态（`N shaders in the cache`、`file x of y`、`N of M pipelines`、`x %`）。写了 `progress` 就自动套用，不必改客户端。
