#!/usr/bin/env node
// 按 darner.exe 20261202_3 的真实 CLI（play --help / config）修正版本契约：
// 旧 settings 里的 console / rayTracing / vSync / frameGeneration / frameRateLimit 全是猜的，
// 二进制根本不认 --console。这里只保留二进制真的支持的开关。
const fs = require('fs');
const path = require('path');

const label = (zh, tw, en, ja) => ({ 'zh-CN': zh, 'zh-TW': tw, en, ja });

const settings = [
  {
    key: 'seriesS',
    label: label('Series S 模式', 'Series S 模式', 'Series S profile', 'Series S プロファイル'),
    description: label('按 Series S 的档位运行（1280x720 内部渲染）。', '按 Series S 的檔位執行（1280x720 內部算繪）。',
      'Run with the Series S profile (1280x720 internal).', 'Series S 相当（内部 1280x720）で動かします。'),
    type: 'boolean',
    default: false,
    apply: { kind: 'argument', value: '--series-s' },
  },
  {
    key: 'resolution',
    label: label('分辨率', '解析度', 'Resolution', '解像度'),
    description: label('输出与场景分辨率。', '輸出與場景解析度。', 'Output and scene resolution.', '出力とシーン解像度。'),
    type: 'select',
    default: '1440',
    options: ['1440', '1080to1440', '4k'],
    apply: { kind: 'argument', name: '--res' },
  },
  {
    key: 'dlss',
    label: label('DLSS', 'DLSS', 'DLSS', 'DLSS'),
    description: label('用 DLSS 取代游戏自身的升采样（需要 NVIDIA 文件）。', '用 DLSS 取代遊戲自身的升採樣（需要 NVIDIA 檔案）。',
      'DLSS in place of the title upscaling (needs NVIDIA files).', 'タイトルのアップスケールの代わりに DLSS を使います（NVIDIA のファイルが必要）。'),
    type: 'select',
    default: 'quality',
    options: ['off', 'dlaa', 'quality', 'balanced', 'performance', 'ultraperformance'],
    apply: { kind: 'argument', name: '--dlss' },
  },
  {
    key: 'fgType',
    label: label('帧生成方式', '影格生成方式', 'Frame generation', 'フレーム生成'),
    description: label('选择帧生成后端。', '選擇影格生成後端。', 'Which frame generation backend to use.', 'フレーム生成のバックエンド。'),
    type: 'select',
    default: 'auto',
    options: ['auto', 'dlss', 'fsr', 'fsr4'],
    apply: { kind: 'argument', name: '--fg-type' },
  },
  {
    key: 'fps',
    label: label('帧率上限', '影格率上限', 'Frame-rate limit', 'フレームレート上限'),
    description: label('1000 表示不限制。', '1000 表示不限制。', '1000 means no cap.', '1000 は上限なし。'),
    type: 'integer',
    default: 1000,
    min: 1,
    max: 1000,
    step: 1,
    apply: { kind: 'argument', name: '--fps' },
  },
  // preload（--preload）不再作为端口选项暴露：预编译由启动器的「编译着色器」阶段负责，
  // 端口自己再 preload 一遍只是重复劳动。
];

const launch = {
  workingDirectory: '{installDir}',
  executable: '{installDir}/darner.exe',
  arguments: ['play', '{gameExe}'],
  // DARNER_HOME 指向启动器数据目录：端口的 logs / settings / warmed 标记都落在我们这边。
  environment: { DARNER_HOME: '{dataDir}' },
};

const shaderCache = {
  supported: true,
  settingKey: '',
  // 端口的缓存目录只看这个环境变量；不传就会用 %LOCALAPPDATA%\darner 的默认位置。
  environmentVariable: 'DARNER_CACHE_DIR',
  defaultPath: '{cacheDir}',
  precompile: {
    // 端口自己首次启动用的也是 preload --all；不加 --all 只会预热用得着的那部分，
    // 剩下的会在游戏里现编译，直接掉到 0 fps。
    arguments: ['preload', '{gameDir}', '--all'],
    workingDirectory: '{installDir}',
    // DARNER_WINDOW_OFFSCREEN=1：预编译时把窗口挪到屏幕外、不占任务栏、不抢焦点，
    // 启动器只靠 stdout 回执显示进度（正在编译着色器 x / y）。
    environment: { DARNER_WINDOW_OFFSCREEN: '1', DARNER_HOME: '{dataDir}' },
  },
};

// 首次启动缺文件时，启动器用自己的弹窗问，再跑端口的下载子命令。
const extras = [
  {
    id: 'dlss',
    title: label('需要 NVIDIA DLSS 文件', '需要 NVIDIA DLSS 檔案', 'NVIDIA DLSS files needed', 'NVIDIA DLSS ファイルが必要です'),
    body: label(
      'DLSS 与帧生成需要 NVIDIA 官方的 Streamline 文件（约 70 MB，来自 NVIDIA-RTX/Streamline 仓库，只需一次）。',
      'DLSS 與畫格生成需要 NVIDIA 官方的 Streamline 檔案（約 70 MB，來自 NVIDIA-RTX/Streamline，只需一次）。',
      "DLSS and frame generation need NVIDIA's own Streamline files (about 70 MB, from the NVIDIA-RTX/Streamline repository, once).",
      'DLSS とフレーム生成には NVIDIA 公式の Streamline ファイル（約 70 MB、初回のみ）が必要です。'),
    downloading: label('正在下载 NVIDIA DLSS 文件…', '正在下載 NVIDIA DLSS 檔案…', 'Downloading NVIDIA DLSS files…',
      'NVIDIA DLSS ファイルをダウンロード中…'),
    target: '{dataDir}/nvidia-sdk',
    marker: 'sl.interposer.dll',
    command: ['get-dlss'],
    settingKey: 'dlss',
    skipWhen: ['off'],
  },
];
const source = process.argv[2];
const catalog = JSON.parse(fs.readFileSync(source, 'utf8'));
const repo = catalog.find((item) => String(item.repo).toLowerCase() === 'trustno1/darner');
if (!repo) throw new Error('目录里没有 TrustNo1/Darner');

for (const version of repo.versions) {
  version.settings = JSON.parse(JSON.stringify(settings));
  version.launch = JSON.parse(JSON.stringify(launch));
  version.shaderCache = JSON.parse(JSON.stringify(shaderCache));
  version.extras = JSON.parse(JSON.stringify(extras));
}

fs.writeFileSync('repos.fixed.json', JSON.stringify(catalog, null, 2) + '\n');

const latest = repo.versions[0];
const targetDir = path.join('data', 'launcher-catalog', 'Darner', latest.name);
fs.mkdirSync(targetDir, { recursive: true });
fs.writeFileSync(path.join(targetDir, 'version.json'), JSON.stringify(latest, null, 2) + '\n');
fs.writeFileSync(path.join(targetDir, 'builds.json'), JSON.stringify({
  builds: [{
    id: 'universal',
    label: label('通用构建', '通用建置', 'Universal build', 'ユニバーサルビルド'),
    gpuCompatibility: { vendors: ['Nvidia', 'AMD'], architectures: [], models: [] },
    file: 'darner.exe',
    fileName: 'darner.exe',
    assetId: latest.builds[0].executable.assetId,
  }],
}, null, 2) + '\n');

console.log(JSON.stringify({
  versions: repo.versions.map((v) => v.name),
  settings: latest.settings.map((s) => s.key),
  launch: latest.launch,
  wrote: [path.join(targetDir, 'version.json'), path.join(targetDir, 'builds.json'), 'repos.fixed.json'],
}, null, 2));
