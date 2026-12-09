# 在這台機器上照 hooks.json 啟動 wei 的每一個 hook，確認外掛自帶的 Python 跑得起來、交得出東西。
# 用法：python tools/runtime/check.py <外掛資料夾> <平台名>（用機器上本來的 Python 3.8 以上跑這支；自帶的那份只有 wei 用到的模組）
# 指令、參數、逾時都從 hooks.json 讀，跟 Claude Code 一樣把 ${CLAUDE_PLUGIN_ROOT} 換成外掛資料夾；
# 只有一處不同：hooks.json 寫 runtime/python，Windows 的 Claude Code 會找到 runtime/python.exe（實測過），Python 的 subprocess 不會，所以 Windows 補上 .exe。
# 每一個 hook 都要在逾時內結束、結束碼 0、印出空的或合法 JSON；開對話的第一個 hook 印的字要以「wei：」開頭。不合的一個一行：平台｜事件｜問題。
import json, os, pathlib, shutil, subprocess, sys, tempfile

plugin = pathlib.Path(sys.argv[1]).resolve()
platform = sys.argv[2]
hooks = json.loads((plugin / 'hooks' / 'hooks.json').read_text(encoding='utf-8'))['hooks']

# 每一種事件交給 hook 的輸入（照 Claude Code 送的欄位）；hooks.json 有、這裡沒有的事件算檢查失敗
SAMPLES = {
    'SessionStart': [{'source': 'startup'}],
    'UserPromptSubmit': [{'prompt': '幫我看這份計畫'}, {'prompt': '/wei:style 測試'}],
    'PreToolUse': [{'tool_name': 'Write', 'tool_input': {'file_path': 'notes/a.md', 'content': 'x'}}],
    'PostToolUse': [{'tool_name': 'Write', 'tool_input': {'file_path': 'docs/PLAN.md', 'content': 'x'}},
                    {'tool_name': 'Write', 'tool_input': {'file_path': '{data}/drafts/check.md', 'content': '草稿'}}],
    'Stop': [{'last_assistant_message': '好了', 'transcript_path': '', 'stop_hook_active': False}, {'last_assistant_message': '好了', 'transcript_path': '', 'stop_hook_active': True}],
    'SessionEnd': [{'reason': 'other'}],
}


def expand(text):
    return text.replace('${CLAUDE_PLUGIN_ROOT}', str(plugin))


def command(hook):
    entry = expand(hook['command'])
    return [entry + {'nt': '.exe'}.get(os.name, '')] + [expand(arg) for arg in hook.get('args', [])]


def run(event, index, hook, sample, data, cwd, **extra):
    label = f'{platform}｜{event} 第 {index} 個 hook'
    sample = json.loads(json.dumps(sample).replace('{data}', pathlib.Path(data).as_posix()))
    payload = {'hook_event_name': event, 'session_id': 'check', 'cwd': cwd, **sample}
    environment = {**os.environ, 'CLAUDE_PLUGIN_DATA': data, 'CLAUDE_PLUGIN_ROOT': str(plugin), **extra}
    # 寫好草稿的 hook 會拿草稿寫材料：先把草稿檔放好
    draft = sample.get('tool_input', {}).get('file_path', '')
    if '/drafts/' in draft:
        pathlib.Path(draft).parent.mkdir(parents=True, exist_ok=True)
        pathlib.Path(draft).write_text(sample['tool_input']['content'], encoding='utf-8')
    try:
        done = subprocess.run(command(hook), input=json.dumps(payload).encode(), capture_output=True, env=environment, cwd=cwd, timeout=hook.get('timeout', 60))
    except (OSError, subprocess.TimeoutExpired) as error:
        return [f'{label}｜啟動不了或逾時：{error}'], ''
    text = done.stdout.decode('utf-8', 'replace').strip()
    problems = [f'結束碼 {done.returncode}：{done.stderr.decode("utf-8", "replace").strip()[:300]}'] if done.returncode else []
    parsed = {}
    try:
        parsed = json.loads(text or '{}')
    except ValueError:
        problems.append(f'印出的不是 JSON：{text[:200]}')
    context = parsed.get('hookSpecificOutput', {}).get('additionalContext', '') if isinstance(parsed, dict) else ''
    problems += ['沒有交出 wei 的規則'] if (event, index) == ('SessionStart', 0) and not context.startswith('wei：') else []
    # 寫好草稿：wei 不開子 AI，寫好材料檔，交給父 AI 的提醒寫著材料檔在哪
    material = pathlib.Path(data, 'materials', 'check.md')
    problems += ['寫好草稿沒有寫好材料、交回提醒'] if '/drafts/' in draft and not (str(material) in context and material.exists()) else []
    return [f'{label}｜{problem}' for problem in problems], context


failures = [f'{platform}｜{event}｜檢查沒有這種事件的輸入' for event in hooks if event not in SAMPLES]
# 啟動的是不是這個平台的那一份：Windows 是 runtime/python.exe，其他是 runtime/<平台名>/bin/python3.12
first = next(hook for group in hooks['SessionStart'] for hook in group['hooks'])
expected = plugin / 'runtime' / {'windows-x64': 'python.exe'}.get(platform, f'{platform}/bin/python3.12')
try:
    which = subprocess.run(command(first)[:1] + ['-I', '-c', 'import sys; print(sys.executable)'], capture_output=True, timeout=60).stdout.decode('utf-8', 'replace').strip()
except (OSError, subprocess.TimeoutExpired) as error:
    which = f'啟動不了：{error}'
failures += [] if pathlib.Path(which or '.').resolve() == expected.resolve() else [f'{platform}｜選 Python｜啟動的是 {which or "（沒有）"}，應該是 {expected}']

# wei 自帶的資料庫：用自帶的 Python 像之後要用資料庫的功能一樣叫 wei.py 的 database()、query()，
# 建好、開起來、裝向量功能、算一次距離；再跑一次關對話的 hook，資料庫要被關掉。PG 不讓系統管理員帳號（root）開，這支要用一般使用者跑
def call_wei(expression, data):
    # 用自帶的 Python 載入 wei.py（輸入空的事件，它什麼都不做），再算 expression（wei 是 wei.py 裡的名稱）：交回算出來的值，跑不了交回錯誤的字
    code = ('import io, json, runpy, sys\nsys.stdin = io.TextIOWrapper(io.BytesIO(b"{}"))\nsys.argv = sys.argv[1:]\n'
            'wei = runpy.run_path(sys.argv[0])\nsys.stdout = sys.__stdout__\nprint(json.dumps(' + expression + '))')
    environment = {**os.environ, 'CLAUDE_PLUGIN_DATA': data, 'CLAUDE_PLUGIN_ROOT': str(plugin)}
    try:
        done = subprocess.run(command(first)[:1] + ['-I', '-B', '-c', code, str(plugin / 'hooks' / 'wei.py')], capture_output=True, env=environment, timeout=180)
        return json.loads(done.stdout.decode('utf-8', 'replace').strip().splitlines()[-1])
    except (OSError, subprocess.TimeoutExpired, ValueError, IndexError) as error:
        return f'{error}：{done.stderr.decode("utf-8", "replace")[-300:] if "done" in locals() else ""}'


with tempfile.TemporaryDirectory() as data, tempfile.TemporaryDirectory() as cwd:
    used = call_wei('[wei["database"](), wei["query"]("CREATE EXTENSION IF NOT EXISTS vector", "SELECT \'[1,2,3]\'::vector <-> \'[1,2,4]\'")]', data)
    failures += [] if isinstance(used, list) and used[0] is True and used[1][:2] == [0, '1'] else [f'{platform}｜資料庫｜開不起來或向量功能不對：{used}']
    end = next(hook for group in hooks['SessionEnd'] for hook in group['hooks'])
    failures += run('SessionEnd', 0, end, {'reason': 'other'}, data, cwd)[0]
    still = call_wei('wei["running"]()', data)
    failures += [] if still is False else [f'{platform}｜資料庫｜最後一段對話關掉後沒有關掉：{still}']
    # 檢查失敗時，別讓伺服器留著佔住暫存資料夾
    call_wei('wei["stop_database"]()', data)

for event, groups in hooks.items():
    for index, hook in enumerate(hook for group in groups for hook in group['hooks']):
        for sample in SAMPLES.get(event, []):
            # 每一個 hook 用自己的資料夾和工作目錄，跟另一段新對話一樣，互不影響
            with tempfile.TemporaryDirectory() as data, tempfile.TemporaryDirectory() as cwd:
                failures += run(event, index, hook, sample, data, cwd)[0]
print('\n'.join(failures) or f'{platform}：hooks.json 的每一個 hook 都跑過了')
sys.exit(1 if failures else 0)
