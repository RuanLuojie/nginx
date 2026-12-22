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
  // 交規則的 hook：最後一個參數是第幾份（數字）；別的 hook（例：管 private 版本紀錄的）不交規則
  const parts = hooks.UserPromptSubmit.flatMap(group => group.hooks).filter(hook => /^\d+$/.test(hook.args[hook.args.length - 1])).length;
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

// 紀錄裡寫的送訊息的人 → 表上寫的字；不在這裡的（例：背景工作做完的通知）照列，但不算看過使用者打字或別的對話傳來
const senders = { human: '使用者打字', peer: '別的對話傳來' };

// 紀錄檔一行一筆，一筆一筆交出來。只照 \n 切：內容裡可能有別的換行字元（例：U+2028），readline 連那些也切；
// 分段讀：檔可能大到放不進一個字串；最後一行可能還沒寫完，不讀
function* records(file) {
  const handle = fs.openSync(file, 'r');
  try {
    const chunk = Buffer.alloc(16 * 1024 * 1024);
    let rest = [];
    for (let size; (size = fs.readSync(handle, chunk, 0, chunk.length, null)) > 0;) {
      let start = 0;
      for (let end; (end = chunk.indexOf(10, start)) !== -1 && end < size; start = end + 1) {
        yield Buffer.concat([...rest, chunk.subarray(start, end)]).toString('utf8');
        rest = [];
      }
      rest.push(Buffer.from(chunk.subarray(start, size)));
    }
  } finally {
    fs.closeSync(handle);
  }
}

// 這段對話換到這一版之後第一則進來的訊息，和 Claude 回那一則時讀得到的、hook 交的字：
// 從那一則往回走到上一次壓縮（更早的 Claude 已經讀不到），加上跟那一則一起交的
function after(session, since) {
  const folder = fs.readdirSync(path.join(home, 'projects')).find(name => fs.existsSync(path.join(home, 'projects', name, session + '.jsonl')));
  const found = { message: null, given: [] };
  if (!folder) return found;
  const entries = new Map();
  const given = entry => entry.given || [];
  for (const line of records(path.join(home, 'projects', folder, session + '.jsonl'))) {
    if (!line.includes('"uuid"')) continue;
    const entry = JSON.parse(line);
    const time = Date.parse(entry.timestamp);
    if (found.message && time > found.message.time + 5000) break;
    const attached = entry.attachment || {};
    const rules = entry.type === 'attachment' && attached.type === 'hook_additional_context' && /^(UserPromptSubmit|SessionStart)/.test(attached.hookName || '');
    const kept = { parent: entry.parentUuid, given: rules ? [].concat(attached.content).map(String) : [] };
    entries.set(entry.uuid, kept);
    if (found.message) { found.given.push(...given(kept)); continue; }
    const content = entry.message && entry.message.content;
    const text = typeof content === 'string' ? content : (content || []).filter(item => item.type === 'text').map(item => item.text).join('\n');
    // 誰送來的，紀錄自己寫著（origin.kind）；沒寫的是 Claude Code 自己塞的字（例：hook 擋下時的提醒、壓縮後的摘要），不是送進來的訊息
    const sender = (entry.origin || {}).kind;
    if (entry.type === 'user' && sender && text && time >= since) {
      found.message = { time, cwd: entry.cwd, from: senders[sender] || `通知（${sender}）` };
      for (let earlier = entries.get(entry.parentUuid); earlier; earlier = entries.get(earlier.parent)) found.given.push(...given(earlier));
    }
  }
  return found;
}

// 規則到了沒：每個外掛的紀錄都寫著這一版，而且 wei 這一版的每一條規則，原文都在 Claude 讀得到的字裡
function rules(session, given) {
  const unmarked = plugins.flatMap(plugin => Array.from({ length: plugin.parts }, (_, part) => path.join(plugin.marks, session + (part ? '.' + part : '')))
    .filter(mark => read(mark) !== plugin.version).map(() => plugin.name));
  const plain = text => String(text).replace(/\r\n/g, '\n').trim();
  const reachable = given.map(plain).join('\n');
  const folder = path.join(plugins.find(plugin => plugin.name === 'wei').installPath, 'rules');
  const files = fs.readdirSync(folder).filter(name => name.endsWith('.md'));
  const absent = files.filter(name => !reachable.includes(plain(fs.readFileSync(path.join(folder, name), 'utf8'))));
  const problems = [...new Set(unmarked)].map(name => name + ' 沒有這一版的紀錄').concat(absent.length ? ['Claude 讀不到 ' + absent.join('、')] : []);
  if (problems.length) return { ok: false, text: '沒到（' + problems.join('；') + '）' };
  return { ok: true, text: `到了（${files.length} 條規則都在）` };
}

// private 留版了沒：對話開在分兩格的專案裡才看；那一則訊息之後有新的一版，或沒有還沒留的變動
function kept(message) {
  // 那一則訊息當時所在的資料夾，一路往上找（對話做事時會換到專案裡面的資料夾，例：private/research/<題目>）
  const above = folder => (path.dirname(folder) === folder ? [folder] : [folder, ...above(path.dirname(folder))]);
  const project = above(message.cwd || '/').find(folder => fs.existsSync(path.join(folder, 'public')) && fs.existsSync(path.join(folder, 'private')));
  if (!project) return { ok: true, text: '這個專案沒有分兩格' };
  const git = (...words) => { try { return execFileSync('git', ['-C', path.join(project, 'private'), ...words], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim(); } catch { return null; } };
  const last = Number(git('log', '-1', '--format=%ct')) * 1000;
  if (!last) return { ok: false, text: '沒留（private 沒有版本紀錄）' };
  if (last >= message.time - 2000) return { ok: true, kept: true, text: `留了（${clock(last)}）` };
  if (git('status', '--porcelain') === '') return { ok: true, text: `沒有變動，上一版 ${clock(last)}` };
  return { ok: false, text: `沒留（上一版 ${clock(last)}，之後有變動）` };
}

(() => {
  const rows = [];
  const seen = new Set();
  for (const { pid, session } of conversations()) {
    const times = plugins.map(plugin => loaded(plugin, pid));
    const since = Math.max(...times);
    if (times.includes(0)) { rows.push([session.slice(0, 8), '還沒換到這一版', '', '', '', true]); continue; }
    const { message, given } = after(session, since);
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
