// 在這台機器上照 hooks.json、.mcp.json 啟動 ssot，確認外掛裡這個平台的程式跑得起來、算得出跟 Hugging Face 一樣的向量、交得出知識。
// 用法：node tools/ssot/check.js <外掛資料夾> <平台名>（發布前每個平台各跑一次；外掛資料夾要已經放好程式和模型）
// 指令、參數、逾時都從 hooks.json、.mcp.json 讀，跟 Claude Code 一樣把 ${CLAUDE_PLUGIN_ROOT} 換成外掛資料夾；
// Windows 的 Claude Code 會找到 bin/ssot.exe，node 的 spawnSync 不會，所以 Windows 補上 .exe。不合的一個一行：平台｜哪一項｜問題。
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

// 啟動的是不是這個平台的那一支：Windows 是 bin/ssot.exe，其他是 bin/<平台名>/ssot（經過 bin/ssot 選）
const hooks = JSON.parse(fs.readFileSync(path.join(plugin, 'hooks', 'hooks.json'), 'utf8')).hooks;
const first = hooks.SessionStart[0].hooks[0];
const expected = path.join(plugin, 'bin', platform === 'windows-x64' ? 'ssot.exe' : path.join(platform, 'ssot'));
if (!fs.existsSync(expected)) fail('程式', `沒有 ${expected}`);

// 向量：拿 tests/reference.json 的幾段字，用這支程式算，跟 Hugging Face 算的比
const reference = JSON.parse(fs.readFileSync(path.join(__dirname, '..', '..', 'plugins', 'ssot', 'tests', 'reference.json'), 'utf8'));
for (const [set, length] of [['docs', 512], ['queries', 128]]) {
  for (const [n, row] of reference.vectorRows[set].slice(0, 3).entries()) {
    const done = spawnSync(program(first.command), ['embed', path.join(plugin, 'model'), String(length)], { input: reference[set].texts[row], timeout: 60000 });
    let result = {};
    try { result = JSON.parse(done.stdout.toString('utf8')); } catch { fail('向量', `${set} 第 ${row} 段：印出的不是 JSON：${done.stdout}${done.stderr}`); continue; }
    const want = reference[set].vecs[n];
    const cosine = want.reduce((sum, value, i) => sum + value * result.vector[i], 0);
    const ids = JSON.stringify(result.ids) === JSON.stringify(reference[set].ids[row]);
    if (!ids || cosine < 0.99999) fail('向量', `${set} 第 ${row} 段：切字${ids ? '一樣' : '不一樣'}，相似度 ${cosine}`);
  }
}

// hook：照 hooks.json 一個事件一個事件跑；資料夾、知識庫都是新的，放一條知識，讀檔前要交出來
const data = fs.mkdtempSync(path.join(os.tmpdir(), 'ssot-'));
const work = fs.mkdtempSync(path.join(os.tmpdir(), 'ssot-work-'));
fs.mkdirSync(path.join(data, 'kb'), { recursive: true });
fs.writeFileSync(path.join(data, 'old.db'), '舊版的資料');
fs.writeFileSync(path.join(data, 'kb', 'knowledge.json'), JSON.stringify({ next: 2, items: [{ id: 1, project: "shop", name: '每日備份', purpose: '資料庫壞掉時還原得回來', lines: ['時間：每天凌晨三點', '保留：最近 7 份'], created: 'c', updated: 'u', vector: null }] }));
// 這段對話有一件還沒告訴使用者的事：結束回覆時要擋下來
const tell = path.join(data, 'kb', JSON.parse(fs.readFileSync(path.join(plugin, 'text', 'running.json'), 'utf8')).tell_dir);
fs.mkdirSync(tell, { recursive: true });
fs.writeFileSync(path.join(tell, 'check.undone'), '有檢查沒跑完\n有檢查沒跑完');
const environment = { ...process.env, CLAUDE_PLUGIN_ROOT: plugin, CLAUDE_PLUGIN_DATA: data };
const samples = {
  SessionStart: { source: 'startup' },
  UserPromptSubmit: { prompt: '每日備份要在每天凌晨三點做嗎' },
  PreToolUse: { tool_name: 'Read', tool_input: { file_path: path.join(work, 'backup.sh') } },
  PreCompact: { trigger: 'auto', transcript_path: path.join(work, 'missing.jsonl') },
  Stop: { last_assistant_message: '改好了', stop_hook_active: false },
  SessionEnd: { reason: 'other', transcript_path: path.join(work, 'missing.jsonl') },
};
const outputs = {};
for (const event of Object.keys(hooks)) {
  if (!samples[event]) { fail(event, '檢查沒有這種事件的輸入'); continue; }
  for (const group of hooks[event]) for (const hook of group.hooks) {
    const payload = { hook_event_name: event, session_id: 'check', cwd: work, ...samples[event] };
    const done = spawnSync(program(hook.command), (hook.args || []).map(expand), { input: JSON.stringify(payload), env: environment, cwd: work, timeout: (hook.timeout || 60) * 1000 });
    const text = (done.stdout || Buffer.alloc(0)).toString('utf8').trim();
    if (done.error || done.status !== 0) { fail(event, `結束碼 ${done.status}：${done.error || done.stderr}`); continue; }
    try { outputs[event] = JSON.parse(text || '{}'); } catch { fail(event, `印出的不是 JSON：${text.slice(0, 200)}`); }
  }
}
const given = ((outputs.PreToolUse || {}).hookSpecificOutput || {}).additionalContext || '';
if (!given.includes('#1（shop）每日備份')) fail('PreToolUse', `沒有交出相關的知識：${given}`);
if ((outputs.Stop || {}).decision !== 'block' || !outputs.Stop.reason.includes('有檢查沒跑完')) fail('Stop', '有事沒告訴使用者，卻沒有擋下來');
if (fs.existsSync(path.join(data, 'old.db'))) fail('SessionStart', '沒有刪掉舊版的資料');

// 查某一條：照 .mcp.json 啟動，初始化、列工具、用編號查
const server = JSON.parse(fs.readFileSync(path.join(plugin, '.mcp.json'), 'utf8')).mcpServers['ssot-knowledge'];
const messages = [
  { jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18' } },
  { jsonrpc: '2.0', method: 'notifications/initialized' },
  { jsonrpc: '2.0', id: 2, method: 'tools/list' },
  { jsonrpc: '2.0', id: 3, method: 'tools/call', params: { name: 'knowledge_get', arguments: { ids: [1, 5] } } },
];
const mcp = spawnSync(program(server.command), (server.args || []).map(expand), { input: messages.map(m => JSON.stringify(m)).join('\n') + '\n', env: environment, cwd: work, timeout: 30000 });
const replies = (mcp.stdout || Buffer.alloc(0)).toString('utf8').trim().split('\n').filter(Boolean).map(line => { try { return JSON.parse(line); } catch { return {}; } });
const answer = replies.find(reply => reply.id === 3);
const text = answer && answer.result ? answer.result.content[0].text : '';
if (replies.length !== 3 || !text.includes('#1（shop）每日備份') || !text.includes('#5：沒有這一條')) fail('MCP', `回的不對：${(mcp.stdout || '').toString()}${mcp.error || ''}`);

fs.rmSync(data, { recursive: true, force: true });
fs.rmSync(work, { recursive: true, force: true });
failures.forEach(line => console.log(line));
console.log(failures.length ? `${platform}：${failures.length} 項沒過` : `${platform}：ssot 都過了`);
process.exit(failures.length ? 1 : 0);
