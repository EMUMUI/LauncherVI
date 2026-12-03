#!/usr/bin/env node
// 用 /tmp/repos.fixed.json 替换两份目录索引，替换前备份。只在服务端跑。
const fs = require('fs');

const source = process.argv[2] || '/tmp/repos.fixed.json';
// 目录索引通常有两份（服务端读取的 + 母版副本），按自己的部署改成实际路径。
const targets = (process.env.LAUNCHER_CATALOG_TARGETS || '/path/to/repos.json').split(';').filter(Boolean);

const raw = fs.readFileSync(source, 'utf8');
const catalog = JSON.parse(raw);
if (!Array.isArray(catalog) || catalog.length === 0) throw new Error('不是有效的目录数组');
const darner = catalog.find((repo) => String(repo.repo).toLowerCase() === 'trustno1/darner');
if (!darner) throw new Error('目录里没有 TrustNo1/Darner');
const latest = darner.versions[0];
if (!latest?.launch?.executable) throw new Error('新目录缺少 launch.executable');

const stamp = new Date().toISOString().replace(/[-:T]/g, '').slice(0, 12);
for (const target of targets) {
  if (fs.existsSync(target)) fs.copyFileSync(target, `${target}.bak-${stamp}-contract`);
  fs.writeFileSync(target, raw);
}

console.log(JSON.stringify({
  swapped: targets,
  backupSuffix: stamp,
  repos: catalog.length,
  darnerVersions: darner.versions.map((version) => version.name),
  settings: latest.settings.map((setting) => setting.key),
  launchArguments: latest.launch.arguments,
}, null, 2));
