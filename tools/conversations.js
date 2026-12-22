// 這台電腦上實際開著的每一段對話，換到現在裝著的這一版外掛之後，進來的第一則訊息有沒有拿到規則、private 有沒有留版。
// 用法：node tools/conversations.js [要發布的那一份候選的提交]（只讀 Claude Code 自己的紀錄和 private 的 git 紀錄，不改任何東西、不送訊息）
// 給了提交（發布前 tools/prepush.sh 會給）：這台裝著的每個外掛都要是從那一份裝的，不是就不算確認過。
// 一段對話什麼時候換到這一版：Claude Code 在外掛資料夾的 .in_use/<行程編號> 記的時間（對話閒下來才換，正在跑的那一輪照舊版跑完）；
// 行程一開起來就是這一版的（重開、新開的對話），從行程開始的時間算，開對話時交的規則才算得到。
// 每段一行：對話｜換到這一版的時間｜之後第一則訊息（時間、誰送的）｜規則｜private。
// 算確認過（結束碼 0）：沒有一段是「沒到」「沒留」，而且三種都至少看到一段：使用者打字的、別的對話傳來的、分兩格的專案留了版的；缺哪一種會列出來。
const fs = require('fs');
const os = require('os');
const path = require('path');
const readline = require('readline');
const { execFileSync } = require('child_process');

const repo = path.resolve(__dirname, '..');
const home = process.env.CLAUDE_CONFIG_DIR || path.join(os.homedir(), '.claude');
const market = JSON.parse(fs.readFileSync(path.join(repo, '.claude-plugin', 'marketplace.json'), 'utf8'));
const installed = JSON.parse(fs.readFileSync(path.join(home, 'plugins', 'installed_plugins.json'), 'utf8')).plugins;
const read = file => { try { return fs.readFileSync(file, 'utf8'); } catch { return null; } };
const clock = time => new Date(time).toLocaleTimeString('zh-TW', { hour12: false });

// 每個外掛：裝在哪、哪一版、每段對話要有幾筆「這一版交過了」的紀錄（wei 是每個 hook 一筆）
const plugins = market.plugins.map(({ name }) => {
  const [{ installPath, version, gitCommitSha }] = installed[`${name}@${market.name}`];
  const hooks = JSON.parse(fs.readFileSync(path.join(installPath, 'hooks', 'hooks.json'), 'utf8')).hooks;
  const running = JSON.parse(fs.readFileSync(path.join(installPath, 'text', 'running.json'), 'utf8')).dir;
  const parts = hooks.UserPromptSubmit.reduce((count, group) => count + group.hooks.length, 0);
  return { name, installPath, version, gitCommitSha, parts, marks: path.join(home, 'plugins', 'data', `${name}-${market.name}`, running) };
});

// 這個行程從什麼時候起用這個外掛的這一版；還沒用到是 0。
// .in_use/<行程編號> 的內容有行程開始的時間（procStartFt，Windows 的時間格式）：別的版本的資料夾裡有同一個行程，就是中途換過來的，從這個檔的時間算；沒有就從行程開始算
function loaded(plugin, pid) {
  const own = read(path.join(plugin.installPath, '.in_use', pid));
  if (!own) return 0;
  const born = String(JSON.parse(own).procStartFt);
  const versions = path.dirname(plugin.installPath);
  const moved = fs.readdirSync(versions).filter(version => path.join(versions, version) !== plugin.installPath)
    .some(version => { const other = read(path.join(versions, version, '.in_use', pid)); return other && String(JSON.parse(other).procStartFt) === born; });
  const changed = fs.statSync(path.join(plugin.installPath, '.in_use', pid)).mtimeMs;
  return moved || !/^\d{17,18}$/.test(born) ? changed : Math.min(changed, Number(BigInt(born) / 10000n) - 11644473600000);
}

// 開著的對話：每個 Claude Code 行程的編號和它的對話編號
function conversations() {
  const lines = process.platform === 'win32'
    ? execFileSync('powershell', ['-NoProfile', '-Command', "Get-CimInstance Win32_Process -Filter \"Name='claude.exe'\" | ForEach-Object { \"$($_.ProcessId) $($_.CommandLine)\" }"], { encoding: 'utf8' })
    : execFileSync('ps', ['-eo', 'pid=,args='], { encoding: 'utf8' });
  return lines.split('\n').map(line => {
    const session = line.match(/--(?:resume|session-id)[= ]+"?([0-9a-f]{8}-[0-9a-f-]{27})/);
    return session && { pid: line.trim().split(/\s+/)[0], session: session[1] };
  }).filter(Boolean);
}

// 這段對話換到這一版之後的紀錄：第一則進來的訊息，和到那一則為止 hook 交給 Claude 的字
async function after(session, since) {
  const folder = fs.readdirSync(path.join(home, 'projects')).find(name => fs.existsSync(path.join(home, 'projects', name, session + '.jsonl')));
  const found = { message: null, given: [] };
  if (!folder) return found;
  const lines = readline.createInterface({ input: fs.createReadStream(path.join(home, 'projects', folder, session + '.jsonl')), crlfDelay: Infinity });
  for await (const line of lines) {
    const stamp = line.match(/"timestamp":"([^"]+)"/);
    if (!stamp || Date.parse(stamp[1]) < since) continue;
    const entry = JSON.parse(line);
    const content = entry.message && entry.message.content;
    const text = typeof content === 'string' ? content : (content || []).filter(item => item.type === 'text').map(item => item.text).join('\n');
    if (entry.type === 'user' && text && !found.message) {
      found.message = { time: Date.parse(stamp[1]), cwd: entry.cwd, from: /<cross-session-message/.test(text) ? '別的對話傳來' : '使用者打字' };
    }
    const attached = entry.attachment || {};
    if (entry.type === 'attachment' && attached.type === 'hook_additional_context' && /^(UserPromptSubmit|SessionStart)/.test(attached.hookName || '')) {
      found.given.push(...[].concat(attached.content));
    }
    if (found.message && Date.parse(stamp[1]) > found.message.time + 5000) break;
  }
  lines.close();
  return found;
}

// 規則到了沒：每個外掛的紀錄都寫著這一版，而且紀錄裡看得到 wei 交的第一份
function rules(session, given) {
  const missing = plugins.flatMap(plugin => Array.from({ length: plugin.parts }, (_, part) => path.join(plugin.marks, session + (part ? '.' + part : '')))
    .filter(mark => read(mark) !== plugin.version).map(() => plugin.name));
  const first = given.some(text => String(text).startsWith('wei：'));
  if (missing.length || !first) return { ok: false, text: '沒到（' + [...new Set(missing)].map(name => name + ' 沒有這一版的紀錄').concat(first ? [] : ['紀錄裡沒有 wei 交的第一份']).join('；') + '）' };
  return { ok: true, text: `到了（${given.length} 份，${given.reduce((sum, text) => sum + String(text).length, 0)} 字）` };
}

// private 留版了沒：對話開在分兩格的專案裡才看；那一則訊息之後有新的一版，或沒有還沒留的變動
function kept(message) {
  const project = [message.cwd, path.dirname(message.cwd || '')].find(folder => folder && fs.existsSync(path.join(folder, 'public')) && fs.existsSync(path.join(folder, 'private')));
  if (!project) return { ok: true, text: '這個專案沒有分兩格' };
  const git = (...words) => { try { return execFileSync('git', ['-C', path.join(project, 'private'), ...words], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim(); } catch { return null; } };
  const last = Number(git('log', '-1', '--format=%ct')) * 1000;
  if (!last) return { ok: false, text: '沒留（private 沒有版本紀錄）' };
  if (last >= message.time - 2000) return { ok: true, kept: true, text: `留了（${clock(last)}）` };
  if (git('status', '--porcelain') === '') return { ok: true, text: `沒有變動，上一版 ${clock(last)}` };
  return { ok: false, text: `沒留（上一版 ${clock(last)}，之後有變動）` };
}

(async () => {
  const rows = [];
  const seen = new Set();
  for (const { pid, session } of conversations()) {
    const times = plugins.map(plugin => loaded(plugin, pid));
    const since = Math.max(...times);
    if (times.includes(0)) { rows.push([session.slice(0, 8), '還沒換到這一版', '', '', '', true]); continue; }
    const { message, given } = await after(session, since);
    if (!message) { rows.push([session.slice(0, 8), clock(since), '還沒有訊息進來', '', '', true]); continue; }
    const [rule, history] = [rules(session, given), kept(message)];
    if (rule.ok) seen.add(message.from);
    if (history.kept) seen.add('分兩格的專案留了版');
    rows.push([session.slice(0, 8), clock(since), `${clock(message.time)} ${message.from}`, rule.text, history.text, rule.ok && history.ok]);
  }
  console.log(`這一版：${plugins.map(plugin => `${plugin.name} ${plugin.version}`).join('、')}`);
  console.log('對話｜換到這一版｜之後第一則訊息｜規則｜private');
  rows.forEach(row => console.log(row.slice(0, 5).join('｜')));
  const unseen = ['使用者打字', '別的對話傳來', '分兩格的專案留了版'].filter(kind => !seen.has(kind));
  if (unseen.length) console.log(`還沒看到：${unseen.join('、')}`);
  const wanted = process.argv[2];
  const others = plugins.filter(plugin => wanted && plugin.gitCommitSha !== wanted);
  if (others.length) console.log(`這台裝的不是要發布的那一份（${wanted}）：${others.map(plugin => `${plugin.name} 是從 ${plugin.gitCommitSha} 裝的`).join('、')}`);
  process.exit(rows.every(row => row[5]) && !unseen.length && !others.length ? 0 : 1);
})();
