// 在這台機器上照 hooks.json、.mcp.json 啟動 wei，確認外掛裡這個平台的程式和微服務跑得起來：交得出規則、寫得好材料、
// 開對話就開得了微服務、PLAN 存得進去查得回來、跟一句話比出來的分數每個平台都一樣、舊版的資料接得過來、移除之後不留東西。
// 用法：node tools/wei/check.js <外掛資料夾> <平台名>（發布前每個平台各跑一次；外掛資料夾要已經放好程式和模型）
// 指令、參數、逾時都從 hooks.json、.mcp.json 讀，跟 Claude Code 一樣把 ${CLAUDE_PLUGIN_ROOT} 換成外掛資料夾；
// Windows 的 Claude Code 會找到 bin/wei.exe，node 的 spawnSync 不會，所以 Windows 補上 .exe。不合的一個一行：平台｜哪一項｜問題。
const fs = require('fs');
const os = require('os');
const path = require('path');
const { spawnSync } = require('child_process');

const plugin = path.resolve(process.argv[2]);
const platform = process.argv[3];
const failures = [];
const fail = (what, problem) => failures.push(`${platform}｜${what}｜${problem}`);
const expand = text => text.split('${CLAUDE_PLUGIN_ROOT}').join(plugin);
const program = command => expand(command) + (process.platform === 'win32' ? '.exe' : '');
const read = file => { try { return fs.readFileSync(file, 'utf8'); } catch { return ''; } };
const hooks = JSON.parse(read(path.join(plugin, 'hooks', 'hooks.json'))).hooks;
const words = JSON.parse(read(path.join(plugin, 'text', 'wei.json')));
const wei = program(hooks.SessionStart[0].hooks[0].command);

// 啟動的是不是這個平台的那一支：Windows 是 bin/wei.exe，其他是 bin/<平台名>/wei（經過 bin/wei 選）
const expected = path.join(plugin, 'bin', platform === 'windows-x64' ? 'wei.exe' : path.join(platform, 'wei'));
if (!fs.existsSync(expected)) fail('程式', `沒有 ${expected}`);

// 一台假的電腦：Claude Code 的設定資料夾、一個分兩格的專案、0.10.0 存的一個功能
const config = fs.mkdtempSync(path.join(os.tmpdir(), 'wei-'));
const data = path.join(config, 'plugins', 'data', 'wei-nginx');
const project = path.join(config, 'work', 'Shop');
const closed = path.join(project, words.private_dir);
fs.mkdirSync(path.join(project, words.public_dir, '.git'), { recursive: true });
fs.mkdirSync(path.join(closed, 'products'), { recursive: true });
fs.mkdirSync(path.join(config, 'wei'), { recursive: true });
fs.mkdirSync(path.join(data, 'drafts'), { recursive: true });
fs.writeFileSync(path.join(closed, 'products', 'a.md'), 'x');
fs.writeFileSync(path.join(data, 'drafts', 'check.md'), '草稿');
fs.writeFileSync(path.join(config, 'wei', 'data.json'), JSON.stringify({ next: 2, plans: [{ project, name: '每日備份', purpose: '資料壞了救得回來', lines: ['幾點做：凌晨三點'], seen: true, created: '2026-01-01T00:00:00.000+00:00', updated: '2026-01-01T00:00:00.000+00:00' }], items: [] }));
const list = path.join(config, 'plugins', 'installed_plugins.json');
const version = JSON.parse(read(path.join(plugin, '.claude-plugin', 'plugin.json'))).version;
fs.writeFileSync(list, JSON.stringify({ plugins: { 'wei@nginx': [{ version }] } }));
fs.writeFileSync(path.join(config, 'plugins', 'known_marketplaces.json'), JSON.stringify({ nginx: {} }));
const environment = { ...process.env, CLAUDE_PLUGIN_ROOT: plugin, CLAUDE_PLUGIN_DATA: data, HOME: config, USERPROFILE: config };

// 問微服務一件事，跟面板問的一樣
const ask = request => { const done = spawnSync(wei, ['ask'], { input: JSON.stringify(request), env: environment, cwd: project, timeout: 60000 }); try { return JSON.parse(done.stdout.toString('utf8')); } catch { return { failed: `${done.stdout}${done.stderr}${done.error || ''}` }; } };
// 資料庫建不起來：講開不起來；原因沒了之後，下面開對話就要開得起來
fs.writeFileSync(path.join(data, 'database.new'), 'x');
const unopened = ask({ ask: 'rows' });
if (unopened.failed !== words.unopened) fail('開不起來', `沒有照講：${JSON.stringify(unopened)}`);
fs.rmSync(path.join(data, 'database.new'));

// 開對話：照 .mcp.json 啟動，微服務跟著開；存一個功能、看功能目錄、拿全部內容、看接過來的舊資料
const server = JSON.parse(read(path.join(plugin, '.mcp.json'))).mcpServers.wei;
const call = (id, name, input) => ({ jsonrpc: '2.0', id, method: 'tools/call', params: { name, arguments: input } });
const messages = [
  { jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18' } },
  { jsonrpc: '2.0', method: 'notifications/initialized' },
  { jsonrpc: '2.0', id: 2, method: 'tools/list' },
  call(3, 'plan_save', { project, name: '登入', rows: [{ item: '目的', content: '讓會員進站台' }, { item: '密碼連續輸錯三次', content: '鎖這個帳號十分鐘' }] }),
  call(4, 'search', { project }),
  call(5, 'search', { project, features: ['登入', '每日備份'] }),
];
const mcp = spawnSync(program(server.command), (server.args || []).map(expand), { input: messages.map(m => JSON.stringify(m)).join('\n') + '\n', env: environment, cwd: project, timeout: 300000 });
const replies = (mcp.stdout || Buffer.alloc(0)).toString('utf8').trim().split('\n').filter(Boolean).map(line => { try { return JSON.parse(line); } catch { return {}; } });
const said = id => { const reply = replies.find(one => one.id === id); return reply && reply.result && reply.result.content ? reply.result.content[0].text : ''; };
const logs = () => [path.join(data, 'wei.log'), path.join(data, 'service.log'), path.join(data, 'postgres.log')].map(file => read(file).slice(-2000)).join('\n');
if (replies.length !== 5 || !said(4).includes('- 登入：讓會員進站台') || !said(4).includes('- 每日備份：資料壞了救得回來') || !said(5).includes('｜密碼連續輸錯三次｜鎖這個帳號十分鐘') || !said(5).includes('｜幾點做｜凌晨三點')) fail('工具', `回的不對：${mcp.stdout || ''}${mcp.stderr || ''}${mcp.error || ''}${logs()}`);

// 意思和字合起來的分數：每個平台都要跟這幾個數字一樣；向量在背景算，算好之前先等
const expected_scores = [['幾點做', 0.87383], ['目的', 0.45669], ['密碼連續輸錯三次', 0.19181]];
let scores = [];
for (let left = 100; left > 0; left--) {
  const { done, failed } = ask({ ask: 'find', project: 'Shop', sentence: '每日備份要在每天凌晨三點做嗎', limit: 3 });
  scores = (done || []).map(one => [one.row.item, one.score]);
  if (failed) { fail('查詢', `${failed}${logs()}`); break; }
  if (scores.length === expected_scores.length && scores.every(([item, score], at) => item === expected_scores[at][0] && Math.abs(score - expected_scores[at][1]) < 0.0005)) { scores = null; break; }
}
if (scores) fail('查詢', `分數不一樣：${JSON.stringify(scores)}`);

// 每一種事件交給 hook 的輸入（照 Claude Code 送的欄位）；hooks.json 有、這裡沒有的事件算檢查失敗
const samples = {
  SessionStart: { source: 'startup' },
  UserPromptSubmit: { prompt: '每日備份要在每天凌晨三點做嗎' },
  PreToolUse: { tool_name: 'Write', tool_input: { file_path: path.join(project, words.public_dir, 'backup.sh'), content: 'x' } },
  PostToolUse: { tool_name: 'Write', tool_input: { file_path: path.join(data, 'drafts', 'check.md'), content: '草稿' } },
  PostToolUseFailure: { tool_name: 'Bash', tool_input: { command: 'node missing.js' }, error: 'exit 1' },
  Stop: { last_assistant_message: '好了', stop_hook_active: false },
  SessionEnd: { reason: 'other' },
  ConfigChange: { source: 'user_settings', file_path: path.join(config, 'settings.json') },
};
const given = {};
for (const event of Object.keys(hooks)) {
  if (!samples[event]) { fail(event, '檢查沒有這種事件的輸入'); continue; }
  given[event] = [];
  for (const group of hooks[event]) for (const hook of group.hooks) {
    const payload = { hook_event_name: event, session_id: 'check', cwd: project, transcript_path: path.join(config, 'missing.jsonl'), ...samples[event] };
    const done = spawnSync(program(hook.command), (hook.args || []).map(expand), { input: JSON.stringify(payload), env: environment, cwd: project, timeout: (hook.timeout || 60) * 1000 });
    const text = (done.stdout || Buffer.alloc(0)).toString('utf8').trim();
    if (done.error || done.status !== 0) { fail(event, `結束碼 ${done.status}：${done.error || done.stderr}`); continue; }
    try { const told = JSON.parse(text || '{}').hookSpecificOutput || {}; given[event].push(told.permissionDecisionReason || told.additionalContext || ''); } catch { fail(event, `印出的不是 JSON：${text.slice(0, 200)}`); }
  }
}
// 微服務正在關，好幾段對話同時要用：每一段都拿得到回覆，不互相等住
const crowd = spawnSync(process.execPath, ['-e', `const { spawn } = require('child_process');
  Promise.all(JSON.parse(process.argv[2]).map(request => new Promise(done => { const one = spawn(process.argv[1], ['ask']); one.stdout.resume(); one.stderr.resume(); one.on('close', done); one.stdin.end(JSON.stringify(request)); })));`,
  wei, JSON.stringify(['rows', 'close', 'rows', 'rows', 'close', 'rows', 'rows', 'rows'].map(what => ({ ask: what })))], { env: environment, cwd: project, timeout: 180000 });
if (crowd.error || crowd.status !== 0) fail('同時開關', `沒有全部拿到回覆：${crowd.error || crowd.stderr}${logs()}`);
// 開過對話、講過話之後，微服務關掉再開（從硬碟讀），存的 PLAN 還在
ask({ ask: 'close' });
const rest = (ask({ ask: 'rows' }).done || []).map(row => row.feature);
if (!rest.includes('登入') || !rest.includes('每日備份')) fail('資料', `跑過掛鉤之後不見了：${JSON.stringify(rest)}${logs()}`);
const all = event => (given[event] || []).join('\n').replace(/\r\n/g, '\n');
const bodies = ask({ ask: 'rules' }).done || [];
const rules = bodies.filter(rule => !all('SessionStart').includes(rule.body.trim())).map(rule => rule.name);
if (!bodies.length || rules.length) fail('SessionStart', `沒有交出規則：${rules.join('、')}`);
if (!all('UserPromptSubmit').includes('凌晨三點')) fail('UserPromptSubmit', `沒有交出最像的 PLAN：${all('UserPromptSubmit').slice(-500)}`);
if (!all('PreToolUse').includes('手上還沒有')) fail('PreToolUse', `沒查過 PLAN 就改檔，沒有擋下：${all('PreToolUse')}`);
const material = path.join(data, 'materials', 'check.md');
if (!all('PostToolUse').includes(material)) fail('PostToolUse', `寫好草稿沒有寫好材料、交回提醒：${all('PostToolUse')}`);

// 移除：跟 claude plugin uninstall 一樣從清單拿掉、照檔名順序刪資料，碰到正在用的檔就停；微服務看到就關掉，把留下的也刪掉
fs.writeFileSync(list, JSON.stringify({ plugins: {} }));
try {
  fs.readdirSync(data).sort().forEach(name => fs.rmSync(path.join(data, name), { recursive: true, force: true }));
  fs.rmdirSync(data);
} catch (stopped) {
  if (!['EPERM', 'EBUSY', 'EACCES', 'ENOTEMPTY', 'ENOENT'].includes(stopped.code)) throw stopped;
}
const left = () => [data, path.join(config, 'wei')].filter(folder => fs.existsSync(folder));
for (let tries = 300; tries > 0 && left().length; tries--) Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 100);
if (left().length) fail('移除', `留下了：${left().map(folder => `${folder}（${fs.readdirSync(folder).join('、')}）`).join('、')}${logs()}`);
fs.rmSync(config, { recursive: true, force: true, maxRetries: 20, retryDelay: 200 });
failures.forEach(line => console.log(line));
console.log(failures.length ? `${platform}：${failures.length} 項沒過` : `${platform}：wei 都過了`);
process.exit(failures.length ? 1 : 0);
