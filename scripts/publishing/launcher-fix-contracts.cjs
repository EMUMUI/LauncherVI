#!/usr/bin/env node
// 按每个端口二进制的真实 --help 修正 version 契约（settings / launch / shaderCache / extras）。
// 这些都是「猜出来的」旧值：Mandy 没有 play/preload，VIctory 与 Darner 是同一套 play 选项。
const fs = require('fs');
const path = process.argv[2] || '../.preview/repos.live.json';
const out = process.argv[3] || 'repos.fixed.json';

const label = (zh, tw, en, ja) => ({ 'zh-CN': zh, 'zh-TW': tw, en, ja });

// Darner / VIctory 同款 `play` 选项（对照 play --help）
const playSettings = (envPrefix) => [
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
];

// Mandy 的 `run` 只有这些开关（对照 run --help）
const mandySettings = () => [
  {
    key: 'console',
    label: label('主机模式', '主機模式', 'Console mode', 'コンソールモード'),
    description: label('标题看到的机型（设备类型与内存）。', '標題看到的機型（裝置類型與記憶體）。',
      'The console model the title sees (device type and memory).', 'タイトルに見える本体モデル（デバイス種別とメモリ）。'),
    type: 'select',
    default: 'series-x',
    options: ['series-x', 'series-s'],
    apply: { kind: 'argument', name: '--console' },
  },
  {
    key: 'strict',
    label: label('严格模式', '嚴格模式', 'Strict mode', '厳格モード'),
    description: label('关闭宿主直通，所有导入都必须由运行时实现（排错用）。', '關閉宿主直通，所有匯入都必須由執行階段實作（除錯用）。',
      'Disable host pass-through: every import must be implemented by the runtime (troubleshooting).', 'ホストのパススルーを無効化し、すべてのインポートをランタイム実装にします（調査用）。'),
    type: 'boolean',
    default: false,
    apply: { kind: 'argument', value: '--strict' },
  },
];

const catalog = JSON.parse(fs.readFileSync(path, 'utf8'));

const patch = (repoName, mutate) => {
  const repo = catalog.find((item) => String(item.repo).toLowerCase() === repoName.toLowerCase());
  if (!repo) {
    console.log('MISS repo', repoName);
    return;
  }
  for (const version of repo.versions) mutate(version);
};

patch('TrustNo1/Darner', (version) => {
  version.settings = playSettings('DARNER');
  version.launch = {
    workingDirectory: '{installDir}',
    executable: '{installDir}/darner.exe',
    arguments: ['play', '{gameExe}'],
    environment: { DARNER_HOME: '{dataDir}' },
  };
  version.shaderCache = {
    supported: true,
    settingKey: '',
    environmentVariable: 'DARNER_CACHE_DIR',
    defaultPath: '{cacheDir}',
    precompile: {
      arguments: ['preload', '{gameDir}', '--all'],
      workingDirectory: '{installDir}',
      environment: { DARNER_WINDOW_OFFSCREEN: '1', DARNER_HOME: '{dataDir}' },
    },
  };
  version.extras = [{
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
  }];
});

for (const name of ['trustno1-coder/VIctory-NVIDIA', 'ReTerryDavis/ReVIctory']) {
  patch(name, (version) => {
    const amd = name.toLowerCase().includes('revictory');
    version.settings = playSettings('VICTORY');
    if (amd) {
      // AMD 机器上没有 DLSS 文件：默认不启用 DLSS，帧生成走 FSR。
      for (const setting of version.settings) {
        if (setting.key === 'dlss') setting.default = 'off';
        if (setting.key === 'fgType') setting.default = 'fsr';
      }
    }
    version.launch = {
      workingDirectory: '{installDir}',
      executable: '{installDir}/victory.exe',
      arguments: ['play', '{gameExe}'],
      environment: {
        VICTORY_HOME: '{dataDir}',
        // AMD 向的那份把 FidelityFX 目录指到我们这边，get-fsr 下到这里 play 才找得到。
        ...(amd ? { VICTORY_FIDELITYFX_DIR: '{dataDir}/fidelityfx' } : {}),
      },
    };
    version.shaderCache = {
      supported: true,
      settingKey: '',
      environmentVariable: 'VICTORY_CACHE_DIR',
      defaultPath: '{cacheDir}',
      precompile: {
        arguments: ['preload', '{gameDir}', '--all'],
        workingDirectory: '{installDir}',
        environment: { VICTORY_WINDOW_OFFSCREEN: '1', VICTORY_HOME: '{dataDir}' },
      },
    };
    version.extras = amd
      ? [{
          id: 'fsr',
          title: label('需要 AMD FidelityFX 文件', '需要 AMD FidelityFX 檔案', 'AMD FidelityFX files needed', 'AMD FidelityFX ファイルが必要です'),
          body: label(
            'FSR 3 帧生成需要 AMD 官方的 FidelityFX 文件（约 30 MB，来自 GPUOpen 的 FidelityFX-SDK，只需一次）。',
            'FSR 3 畫格生成需要 AMD 官方的 FidelityFX 檔案（約 30 MB，來自 GPUOpen 的 FidelityFX-SDK，只需一次）。',
            "FSR 3 frame generation needs AMD's own FidelityFX files (about 30 MB, from GPUOpen's FidelityFX-SDK, once).",
            'FSR 3 フレーム生成には AMD 公式の FidelityFX ファイル（約 30 MB、初回のみ）が必要です。'),
          downloading: label('正在下载 AMD FidelityFX 文件…', '正在下載 AMD FidelityFX 檔案…', 'Downloading AMD FidelityFX files…',
            'AMD FidelityFX ファイルをダウンロード中…'),
          target: '{dataDir}/fidelityfx',
          marker: 'amd_fidelityfx_dx12.dll',
          command: ['get-fsr'],
          settingKey: 'fgType',
          skipWhen: ['off'],
        }]
      : [{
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
        }];
  });
}

patch('ProjectLeonida/mandy', (version) => {
  version.settings = mandySettings();
  version.launch = {
    workingDirectory: '{installDir}',
    executable: '{installDir}/leonida.exe',
    // Mandy 没有 play / preload，只有 `run <EXE> --execute`（不带 --execute 只做绑定）。
    arguments: ['run', '{gameExe}', '--execute'],
    environment: { LEONIDA_HOME: '{dataDir}' },
  };
  // Mandy 没有 preload 子命令，着色器是 `run` 启动时自己翻译的（README：首次启动先翻译全部着色器），
  // 缓存位置由脚本的 -Data 决定、没有对外环境变量。所以这里如实声明"不支持预编译"，
  // 免得我们往一个它不认的目录里翻译一遍。
  version.shaderCache = {
    supported: false,
    settingKey: '',
    environmentVariable: '',
    defaultPath: '',
    precompile: null,
  };
  version.extras = [];
});

fs.writeFileSync(out, JSON.stringify(catalog, null, 2) + '\n');
console.log('written', out);
for (const repo of catalog) {
  const v = repo.versions[0];
  console.log(`${repo.repo}: launch=${(v.launch.arguments || []).join(' ')} | precompile=${(v.shaderCache.precompile?.arguments || []).join(' ')} | settings=${(v.settings || []).map((s) => s.key).join(',')}`);
}
