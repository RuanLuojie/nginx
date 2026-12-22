// 這台電腦的外掛換成候選版（自動建置過了、還沒發布、要先實際用過的那一份），或換回發布的那一版。
// 用法：node tools/machine.js candidate ｜ node tools/machine.js release
// 做的事：Claude Code 設定（settings.json）裡這個市集的來源改成那個分支（發布的那一版是不寫分支）、
//        用同一個來源重新加一次市集（只改設定 Claude Code 不會換）、更新市集裡的每個外掛，最後列出裝著的版本。
// 外掛的資料不動。開著的對話閒下來就換過去，正在跑的那一輪照原來的版本跑完。
// 有一步沒成就停在那一步、結束碼 1；再跑一次是從頭做，做過的步驟再做一次結果一樣。
const fs = require('fs');
const os = require('os');
const path = require('path');
const { execFileSync } = require('child_process');

const branches = { candidate: 'candidate', release: '' };
const where = process.argv[2];
if (!(where in branches)) {
  console.error('用法：node tools/machine.js candidate ｜ node tools/machine.js release');
  process.exit(1);
}

const home = process.env.CLAUDE_CONFIG_DIR || path.join(os.homedir(), '.claude');
const market = JSON.parse(fs.readFileSync(path.resolve(__dirname, '..', '.claude-plugin', 'marketplace.json'), 'utf8'));
const json = file => JSON.parse(fs.readFileSync(path.join(home, file), 'utf8'));
const claude = (...words) => execFileSync('claude', ['plugin', ...words], { stdio: ['ignore', 'inherit', 'inherit'] });

// 來源：這台加這個市集時記下的那一個（GitHub 的 owner/repo，或 git 網址）
const source = json(path.join('plugins', 'known_marketplaces.json'))[market.name].source;
const address = { github: () => source.repo, git: () => source.url }[source.source]() + (branches[where] && '#' + branches[where]);

// 設定裡有宣告這個市集的話，分支要先改成一樣的，不然 Claude Code 說來源對不上、不給加
const settings = json('settings.json');
const declared = (settings.extraKnownMarketplaces || {})[market.name];
if (declared) {
  delete declared.source.ref;
  if (branches[where]) declared.source.ref = branches[where];
  fs.writeFileSync(path.join(home, 'settings.json.new'), JSON.stringify(settings, null, 2) + '\n');
  fs.renameSync(path.join(home, 'settings.json.new'), path.join(home, 'settings.json'));
}

claude('marketplace', 'add', address);
market.plugins.forEach(({ name }) => claude('update', `${name}@${market.name}`));

const installed = json(path.join('plugins', 'installed_plugins.json')).plugins;
console.log(`這台現在裝的（${where}）：` + market.plugins.map(({ name }) => {
  const [{ version, gitCommitSha }] = installed[`${name}@${market.name}`];
  return `${name} ${version}（${String(gitCommitSha).slice(0, 7)}）`;
}).join('、'));
