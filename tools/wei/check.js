// 在這台機器上照 hooks.json、.mcp.json 啟動 wei，確認外掛裡這個平台的程式跑得起來：交得出規則、寫得好材料、查得到存進去的 PLAN 和知識、
// 算得出跟 Hugging Face 一樣的向量、移除前寫得回 PLAN.md。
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

// 向量：拿 tests/reference.json 的幾段字，用這支程式算，跟 Hugging Face 算的比
const reference = JSON.parse(read(path.join(__dirname, '..', '..', 'plugins', 'wei', 'tests', 'reference.json')));
for (const [set, length] of [['docs', 512], ['queries', 128]]) {
  for (const [n, row] of reference.vectorRows[set].slice(0, 3).entries()) {
    const done = spawnSync(wei, ['embed', path.join(plugin, 'model'), String(length)], { input: reference[set].texts[row], timeout: 60000 });
    let result = {};
    try { result = JSON.parse(done.stdout.toString('utf8')); } catch { fail('向量', `${set} 第 ${row} 段：印出的不是 JSON：${done.stdout}${done.stderr}`); continue; }
    const cosine = reference[set].vecs[n].reduce((sum, value, i) => sum + value * result.vector[i], 0);
    const ids = JSON.stringify(result.ids) === JSON.stringify(reference[set].ids[row]);
    if (!ids || cosine < 0.99999) fail('向量', `${set} 第 ${row} 段：切字${ids ? '一樣' : '不一樣'}，相似度 ${cosine}`);
  }
}

// 一台假的電腦：Claude Code 的設定資料夾、一個分兩格的專案、一條知識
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
fs.writeFileSync(path.join(config, 'wei', 'data.json'), JSON.stringify({ next: 2, plans: [], items: [{ id: 1, project: 'Shop', name: '每日備份：幾點做', answer: '凌晨三點', created: 'c', updated: 'u', vector: null }] }));
const environment = { ...process.env, CLAUDE_PLUGIN_ROOT: plugin, CLAUDE_PLUGIN_DATA: data, HOME: config, USERPROFILE: config };

// 每一種事件交給 hook 的輸入（照 Claude Code 送的欄位）；hooks.json 有、這裡沒有的事件算檢查失敗
const samples = {
  SessionStart: { source: 'startup' },
  UserPromptSubmit: { prompt: '每日備份要在每天凌晨三點做嗎' },
  PreToolUse: { tool_name: 'Read', tool_input: { file_path: path.join(project, words.public_dir, 'backup.sh') } },
  PostToolUse: { tool_name: 'Write', tool_input: { file_path: path.join(data, 'drafts', 'check.md'), content: '草稿' } },
  PostToolUseFailure: { tool_name: 'Bash', tool_input: { command: 'node missing.js' }, error: 'exit 1' },
  PreCompact: { trigger: 'auto' },
  Stop: { last_assistant_message: '好了', stop_hook_active: false },
  SessionEnd: { reason: 'other' },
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
    try { given[event].push((JSON.parse(text || '{}').hookSpecificOutput || {}).additionalContext || ''); } catch { fail(event, `印出的不是 JSON：${text.slice(0, 200)}`); }
  }
}
const all = event => (given[event] || []).join('\n').replace(/\r\n/g, '\n');
const rules = fs.readdirSync(path.join(plugin, 'rules')).filter(name => !all('SessionStart').includes(read(path.join(plugin, 'rules', name)).replace(/\r\n/g, '\n').trim()));
if (rules.length) fail('SessionStart', `沒有交出規則：${rules.join('、')}`);
if (!all('PreToolUse').includes('每日備份')) fail('PreToolUse', `沒有交出知識：${all('PreToolUse')}`);
const material = path.join(data, 'materials', 'check.md');
if (!all('PostToolUse').includes(material)) fail('PostToolUse', `寫好草稿沒有寫好材料、交回提醒：${all('PostToolUse')}`);

// 查 PLAN 和知識：照 .mcp.json 啟動，存一個功能、列出來、拿全文，用編號查知識
const server = JSON.parse(read(path.join(plugin, '.mcp.json'))).mcpServers.wei;
const call = (id, name, input) => ({ jsonrpc: '2.0', id, method: 'tools/call', params: { name, arguments: input } });
const messages = [
  { jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18' } },
  { jsonrpc: '2.0', method: 'notifications/initialized' },
  { jsonrpc: '2.0', id: 2, method: 'tools/list' },
  call(3, 'plan_save', { project, name: '登入', purpose: '讓會員進站台', lines: ['欄位：帳號、密碼'] }),
  call(4, 'plan_list', { project }),
  call(5, 'plan_get', { project, names: ['登入'] }),
  call(6, 'knowledge_get', { ids: [1, 5] }),
];
const mcp = spawnSync(program(server.command), (server.args || []).map(expand), { input: messages.map(m => JSON.stringify(m)).join('\n') + '\n', env: environment, cwd: project, timeout: 30000 });
const replies = (mcp.stdout || Buffer.alloc(0)).toString('utf8').trim().split('\n').filter(Boolean).map(line => { try { return JSON.parse(line); } catch { return {}; } });
const said = id => { const reply = replies.find(one => one.id === id); return reply && reply.result && reply.result.content ? reply.result.content[0].text : ''; };
if (replies.length !== 6 || !said(4).includes('登入') || !said(5).includes('- 欄位：帳號、密碼') || !said(6).includes('每日備份')) fail('工具', `回的不對：${mcp.stdout || ''}${mcp.stderr || ''}${mcp.error || ''}`);

// 移除前：PLAN 寫回專案的 PLAN.md，資料檔刪掉
const removed = spawnSync(wei, ['remove', data], { env: { ...process.env, CLAUDE_PLUGIN_ROOT: '' }, timeout: 30000 });
if (removed.status !== 0 || !read(path.join(closed, 'PLAN.md')).includes('登入：讓會員進站台') || fs.existsSync(path.join(config, 'wei'))) fail('移除', `${removed.stdout}${removed.stderr}`);

for (let left = 20; left > 0 && fs.existsSync(config); left--) {
  try { fs.rmSync(config, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 }); } catch { /* 背景還沒放手，再試 */ }
}
failures.forEach(line => console.log(line));
console.log(failures.length ? `${platform}：${failures.length} 項沒過` : `${platform}：wei 都過了`);
process.exit(failures.length ? 1 : 0);
