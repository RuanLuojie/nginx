// 這台電腦的外掛換成本機編好的那一份（還沒推，先在這台用一段時間），或換回發布的那一版。
// 用法：node tools/machine.js local ｜ node tools/machine.js release ｜ node tools/machine.js <out/machine 底下以前裝過的那一份，例：out/machine/20261228100930/nginx>
// 換成本機的之前，要先組好 out/release/nginx（Windows 跑 sh tools/prepush.sh 會組）。
// 做的事：Claude Code 設定（settings.json）裡這個市集的來源改成那一份（發布的那一版是 GitHub；本機編好的是 out/machine 底下複製的那一份）、
//        用同一個來源重新加一次市集（只改設定 Claude Code 不會換）、更新市集裡的每個外掛，最後列出裝著的版本。
// 外掛的資料不動。開著的對話閒下來就換過去，正在跑的那一輪照原來的版本跑完。
// 有一步沒成就停在那一步、結束碼 1；再跑一次是從頭做，做過的步驟再做一次結果一樣。
const fs = require('fs');
const os = require('os');
const path = require('path');
const { execFileSync } = require('child_process');

const root = path.resolve(__dirname, '..');
const json = file => JSON.parse(fs.readFileSync(file, 'utf8'));
const market = json(path.join(root, '.claude-plugin', 'marketplace.json'));
const copy = path.join(root, 'out', 'machine', new Date().toISOString().slice(0, 19).replace(/\D/g, ''), market.name);
const repo = new URL(json(path.join(root, market.plugins[0].source, '.claude-plugin', 'plugin.json')).repository).pathname.slice(1);

// 來源：設定裡寫的樣子、加市集時給的地址
const sources = {
  release: { declared: { source: 'github', repo }, address: repo },
  local: { declared: { source: 'directory', path: copy }, address: copy },
};
const where = process.argv[2] || '';
const before = path.resolve(where);
if (where && !(where in sources) && fs.existsSync(path.join(before, '.claude-plugin', 'marketplace.json'))) {
  sources[where] = { declared: { source: 'directory', path: before }, address: before };
}
if (!(where in sources)) {
  console.error('用法：node tools/machine.js local ｜ node tools/machine.js release ｜ node tools/machine.js <以前裝過的那一份>');
  process.exit(1);
}

const home = process.env.CLAUDE_CONFIG_DIR || path.join(os.homedir(), '.claude');
const claude = (...words) => execFileSync('claude', ['plugin', ...words], { stdio: ['ignore', 'inherit', 'inherit'] });

// 本機編好的：複製一份來裝，因為 Claude Code 直接讀這個資料夾，之後再編就不會動到開著的對話
if (where === 'local') {
  const placed = market.plugins.map(one => {
    const ready = path.join(root, 'out', 'release', market.name, one.source);
    const source = `./${one.name}/${json(path.join(ready, '.claude-plugin', 'plugin.json')).version}`;
    fs.cpSync(ready, path.join(copy, source), { recursive: true });
    return { ...one, source };
  });
  fs.mkdirSync(path.join(copy, '.claude-plugin'), { recursive: true });
  fs.writeFileSync(path.join(copy, '.claude-plugin', 'marketplace.json'), JSON.stringify({ ...market, plugins: placed }, null, 2) + '\n');
}

// 設定裡有宣告這個市集的話，來源要先改成一樣的，不然 Claude Code 說來源對不上、不給加
const settings = json(path.join(home, 'settings.json'));
const declared = (settings.extraKnownMarketplaces || {})[market.name];
if (declared) {
  declared.source = sources[where].declared;
  fs.writeFileSync(path.join(home, 'settings.json.new'), JSON.stringify(settings, null, 2) + '\n');
  fs.renameSync(path.join(home, 'settings.json.new'), path.join(home, 'settings.json'));
}

claude('marketplace', 'add', sources[where].address);
market.plugins.forEach(({ name }) => claude('update', `${name}@${market.name}`));

const installed = json(path.join(home, 'plugins', 'installed_plugins.json')).plugins;
console.log(`這台現在裝的（${where}）：` + market.plugins.map(({ name }) => {
  const [{ version, gitCommitSha }] = installed[`${name}@${market.name}`];
  return `${name} ${version}（${gitCommitSha ? gitCommitSha.slice(0, 7) : '本機'}）`;
}).join('、'));
