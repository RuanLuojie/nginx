// 這台電腦上實際開著的每一段對話，換到現在裝著的這一版外掛之後，進來的第一則訊息有沒有拿到規則；使用者打字的、別的對話傳來的，各看第一則。
// 用法：node tools/conversations.js [release]（只讀 Claude Code 自己的紀錄，不改任何東西、不送訊息）
// 寫了 release（發布前 tools/prepush.sh 會寫）：這台裝著、啟用的每個外掛，檔都要跟這次要推的一樣，不一樣就不算確認過。
// 一段對話什麼時候換到這一版：每段對話底下都有自己的 wei 程式（面板、工具用的），換版時 Claude Code 會關掉舊的、開新版的；有這一版的，就是換過來了。
// 換過來的時間取最早的那一支什麼時候開的，因為 PLAN 一改，面板那一支就重開，只看它時間會一直往後跳。
// 正在跑的那一輪照舊版跑完，對話閒下來才換。
// 停用的外掛不用換到這一版、不用交規則。
// 每段每種訊息一行：對話｜換到這一版的時間｜之後第一則訊息（時間、誰送的）｜規則。
// 算確認過（結束碼 0）：沒有一段是「沒到」，而且兩種都至少看到一段：使用者打字的、別的對話傳來的；缺哪一種會列出來。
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

// 每個外掛：裝在哪、哪一版；「這一版交過了」寫成檔的（disegno），每段對話要有幾筆；wei 記在自己的資料庫，直接看規則的原文有沒有到
const plugins = market.plugins.map(({ name }) => {
  const [{ installPath, version }] = installed[`${name}@${market.name}`];
  const hooks = JSON.parse(fs.readFileSync(path.join(installPath, 'hooks', 'hooks.json'), 'utf8')).hooks;
  const running = JSON.parse(fs.readFileSync(path.join(installPath, 'text', 'running.json'), 'utf8')).dir;
  // 交規則的 hook：最後一個參數是第幾份（數字）；別的 hook 不交規則
  const parts = hooks.UserPromptSubmit.flatMap(group => group.hooks).filter(hook => /^\d+$/.test(hook.args[hook.args.length - 1])).length;
  const data = path.join(home, 'plugins', 'data', `${name}-${market.name}`);
  return { name, installPath, version, data, parts: running ? parts : 0, marks: running ? path.join(data, running) : '' };
});

// 停用的外掛對話不會載入，只看有啟用的
const enabled = JSON.parse(fs.readFileSync(path.join(home, 'settings.json'), 'utf8')).enabledPlugins || {};
const used = plugins.filter(({ name }) => enabled[`${name}@${market.name}`] !== false);

// 開著的對話：對話編號，和它從什麼時候起用這一版（還沒換是 0）
function conversations() {
  const lines = process.platform === 'win32'
    ? execFileSync('powershell', ['-NoProfile', '-Command', "Get-CimInstance Win32_Process -Filter \"Name='claude.exe' OR Name='wei.exe'\" | ForEach-Object { \"$($_.ProcessId) $($_.ParentProcessId) $(([DateTimeOffset]$_.CreationDate).ToUnixTimeMilliseconds()) $($_.CommandLine)\" }"], { encoding: 'utf8' })
    : execFileSync('sh', ['-c', 'now=$(date +%s); ps -eo pid=,ppid=,etimes=,args= | while read -r pid parent age words; do echo "$pid $parent $((now - age))000 $words"; done'], { encoding: 'utf8' });
  const running = lines.split('\n').map(line => line.trim().match(/^(\d+) (\d+) (\d+) (.*)$/)).filter(Boolean)
    .map(([, pid, parent, born, words]) => ({ pid, parent, born: Number(born), words }));
  const { version } = plugins.find(plugin => plugin.name === 'wei');
  return running.map(({ pid, words }) => {
    const session = ['session-id', 'resume'].map(from => words.match(new RegExp(`--${from}[= ]+"?([0-9a-f]{8}-[0-9a-f-]{27})`))).find(Boolean);
    const own = running.filter(one => one.parent === pid && one.words.replace(/\\/g, '/').includes(`/${version}/bin/wei`));
    if (!session) return null;
    return { session: session[1], since: own.length ? Math.min(...own.map(one => one.born)) : 0 };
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

// 這段對話換到這一版之後，每一種送訊息的人第一則進來的訊息，和 Claude 回那一則時讀得到的、hook 交的字：
// 從那一則往回走到上一次壓縮（更早的 Claude 已經讀不到），加上跟那一則一起交的
function after(session, since) {
  const folder = fs.readdirSync(path.join(home, 'projects')).find(name => fs.existsSync(path.join(home, 'projects', name, session + '.jsonl')));
  const found = new Map();
  if (!folder) return [];
  const entries = new Map();
  const given = entry => entry.given || [];
  for (const line of records(path.join(home, 'projects', folder, session + '.jsonl'))) {
    if (!line.includes('"uuid"')) continue;
    const entry = JSON.parse(line);
    const time = Date.parse(entry.timestamp);
    const attached = entry.attachment || {};
    const rules = entry.type === 'attachment' && attached.type === 'hook_additional_context' && /^(UserPromptSubmit|SessionStart)/.test(attached.hookName || '');
    const kept = { parent: entry.parentUuid, given: rules ? [].concat(attached.content).map(String) : [] };
    entries.set(entry.uuid, kept);
    // 跟那一則一起交的：那一則之後 5 秒內
    for (const first of found.values()) if (time <= first.time + 5000) first.given.push(...given(kept));
    if (Object.values(senders).every(from => found.has(from) && time > found.get(from).time + 5000)) break;
    const content = entry.message && entry.message.content;
    const text = typeof content === 'string' ? content : (content || []).filter(item => item.type === 'text').map(item => item.text).join('\n');
    // 誰送來的，紀錄自己寫著（origin.kind）；沒寫的是 Claude Code 自己塞的字（例：hook 擋下時的提醒、壓縮後的摘要），不是送進來的訊息
    const sender = (entry.origin || {}).kind;
    if (entry.type === 'user' && sender && text && time >= since) {
      const from = senders[sender] || `通知（${sender}）`;
      if (found.has(from)) continue;
      const first = { time, from, given: [] };
      for (let earlier = entries.get(entry.parentUuid); earlier; earlier = entries.get(earlier.parent)) first.given.push(...given(earlier));
      found.set(from, first);
    }
  }
  return [...found.values()];
}

// wei 這一版的每一條規則：問它的服務
const wei = plugins.find(plugin => plugin.name === 'wei');
const bodies = JSON.parse(execFileSync(path.join(wei.installPath, 'bin', process.platform === 'win32' ? 'wei.exe' : 'wei'), ['ask'],
  { input: JSON.stringify({ ask: 'rules' }), env: { ...process.env, CLAUDE_PLUGIN_ROOT: wei.installPath, CLAUDE_PLUGIN_DATA: wei.data }, encoding: 'utf8' })).done;

// 規則到了沒：寫成檔的紀錄都是這一版，而且 wei 這一版的每一條規則，原文都在 Claude 讀得到的字裡
function rules(session, given) {
  const unmarked = used.flatMap(plugin => Array.from({ length: plugin.parts }, (_, part) => path.join(plugin.marks, session + (part ? '.' + part : '')))
    .filter(mark => read(mark) !== plugin.version).map(() => plugin.name));
  const plain = text => String(text).replace(/\r\n/g, '\n').trim();
  const reachable = given.map(plain).join('\n');
  const absent = bodies.filter(rule => !reachable.includes(plain(rule.body))).map(rule => rule.name);
  const problems = [...new Set(unmarked)].map(name => name + ' 沒有這一版的紀錄').concat(absent.length ? ['Claude 讀不到 ' + absent.join('、')] : []);
  if (problems.length) return { ok: false, text: '沒到（' + problems.join('；') + '）' };
  return { ok: true, text: `到了（${bodies.length} 條規則都在）` };
}

(() => {
  const rows = [];
  const seen = new Set();
  for (const { session, since } of conversations()) {
    if (!since) { rows.push([session.slice(0, 8), '還沒換到這一版', '', '', true]); continue; }
    const messages = after(session, since);
    if (!messages.length) { rows.push([session.slice(0, 8), clock(since), '還沒有訊息進來', '', true]); continue; }
    messages.forEach(({ time, from, given }) => {
      const rule = rules(session, given);
      if (rule.ok) seen.add(from);
      rows.push([session.slice(0, 8), clock(since), `${clock(time)} ${from}`, rule.text, rule.ok]);
    });
  }
  console.log(`這一版：${plugins.map(plugin => `${plugin.name} ${plugin.version}${used.includes(plugin) ? '' : '（停用）'}`).join('、')}`);
  console.log('對話｜換到這一版｜之後第一則訊息｜規則');
  rows.forEach(row => console.log(row.slice(0, 4).join('｜')));
  const unseen = ['使用者打字', '別的對話傳來'].filter(kind => !seen.has(kind));
  if (unseen.length) console.log(`還沒看到：${unseen.join('、')}`);
  // 要發布的檔由 tools/release.sh 列；換行兩邊可能不同，不算不一樣
  const text = file => { const bytes = fs.existsSync(file) && fs.readFileSync(file); return bytes && (bytes.length > 1e6 ? bytes : Buffer.from(bytes.toString('latin1').replaceAll('\r\n', '\n'), 'latin1')); };
  const others = process.argv[2] !== 'release' ? [] : used.flatMap(plugin => {
    const source = market.plugins.find(one => one.name === plugin.name).source;
    return execFileSync('bash', ['tools/release.sh', '--list'], { cwd: repo, encoding: 'utf8' }).split('\n')
      .filter(file => file.startsWith(source.slice(2) + '/')).map(file => file.slice(source.length - 1))
      .filter(file => { const [mine, theirs] = [text(path.join(repo, source, file)), text(path.join(plugin.installPath, file))]; return !theirs || !mine.equals(theirs); })
      .map(file => `${plugin.name}/${file}`);
  });
  if (others.length) console.log(`這台裝的跟要發布的不一樣：${others.join('、')}`);
  process.exit(rows.every(row => row[4]) && !unseen.length && !others.length ? 0 : 1);
})();
