#!/usr/bin/env node
// 清理旧版本：按台账删掉索引里的老版本条目，并删除对应的制品目录（可保留最近 N 个）。
// 用法：node prune.cjs /tmp/prune-spec.json
// spec: { catalogPath, mirrorCatalogPath, assetsRoot, keepRecent: 1, dryRun: true|false }
const fs = require('fs');
const path = require('path');

const spec = JSON.parse(fs.readFileSync(process.argv[2], 'utf8'));
const catalogPath = spec.catalogPath || process.env.LAUNCHER_CATALOG || '/path/to/repos.json';
const mirrorPath = spec.mirrorCatalogPath || '';
const assetsRoot = spec.assetsRoot || process.env.LAUNCHER_ASSETS || '/path/to/launcher-assets';
const keepRecent = Number.isFinite(spec.keepRecent) ? spec.keepRecent : 1;
const dryRun = spec.dryRun !== false;

const catalog = JSON.parse(fs.readFileSync(catalogPath, 'utf8'));
const removed = [];
const kept = [];

for (const entry of catalog) {
  if (!Array.isArray(entry.versions) || entry.versions.length <= keepRecent) {
    kept.push({ repo: entry.repo, versions: (entry.versions || []).map((v) => v.name) });
    continue;
  }
  // versions 已经按新→旧排列；超出 keepRecent 的都是要清的。
  const drop = entry.versions.slice(keepRecent);
  entry.versions = entry.versions.slice(0, keepRecent);
  kept.push({ repo: entry.repo, versions: entry.versions.map((v) => v.name) });
  const repoDir = String((drop[0].executable.storagePath || '').split('/')[1] || '').trim();
  for (const version of drop) {
    const storage = version.executable && version.executable.storagePath ? version.executable.storagePath : '';
    const relative = storage.replace(/^launcher_repo\//u, '');
    const segments = relative.split('/');
    const dirName = segments.length >= 2 ? segments[0] : repoDir;
    const dir = path.join(assetsRoot, dirName, version.name);
    let bytes = 0;
    let exists = false;
    if (relative && !relative.includes('..')) {
      exists = fs.existsSync(dir);
      if (exists) {
        for (const file of fs.readdirSync(dir)) {
          try { bytes += fs.statSync(path.join(dir, file)).size; } catch { /* 忽略单个文件的读取失败 */ }
        }
      }
    }
    removed.push({ repo: entry.repo, version: version.name, dir, exists, bytes });
    if (!dryRun && exists) fs.rmSync(dir, { recursive: true, force: true });
  }
}

if (!dryRun) {
  const stamp = new Date().toISOString().replace(/[-:T]/g, '').slice(0, 12);
  fs.copyFileSync(catalogPath, `${catalogPath}.bak-${stamp}-prune`);
  fs.writeFileSync(catalogPath, JSON.stringify(catalog, null, 2) + '\n');
  if (mirrorPath) fs.writeFileSync(mirrorPath, JSON.stringify(catalog, null, 2) + '\n');
}

console.log(JSON.stringify({
  dryRun,
  kept,
  removed: removed.map((item) => ({ ...item, bytes: `${(item.bytes / 1048576).toFixed(1)} MB` })),
  freedBytes: removed.reduce((sum, item) => sum + item.bytes, 0),
}, null, 2));
