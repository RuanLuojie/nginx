# 在這台機器上照 hooks.json 啟動 wei 的每一個 hook，確認外掛自帶的 Python 跑得起來、交得出東西。
# 用法：python tools/runtime/check.py <外掛資料夾> <平台名>（用機器上本來的 Python 3.8 以上跑這支；自帶的那份只有 wei 用到的模組）
# 指令、參數、逾時都從 hooks.json 讀，跟 Claude Code 一樣把 ${CLAUDE_PLUGIN_ROOT} 換成外掛資料夾；
# 只有一處不同：hooks.json 寫 runtime/python，Windows 的 Claude Code 會找到 runtime/python.exe（實測過），Python 的 subprocess 不會，所以 Windows 補上 .exe。
# 每一個 hook 都要在逾時內結束、結束碼 0、印出空的或合法 JSON；開對話的第一個 hook 印的字要以「wei：」開頭。不合的一個一行：平台｜事件｜問題。
# 另外在一個分兩格的專案送出一句話：管 private 的 hook 請背景留版，背景那一支要用自帶的 Python 開得起來、跑得完（這台有沒有 git 都一樣要跑完）。
import json, os, pathlib, shutil, subprocess, sys, tempfile, time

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

for event, groups in hooks.items():
    for index, hook in enumerate(hook for group in groups for hook in group['hooks']):
        for sample in SAMPLES.get(event, []):
            # 每一個 hook 用自己的資料夾和工作目錄，跟另一段新對話一樣，互不影響
            with tempfile.TemporaryDirectory() as data, tempfile.TemporaryDirectory() as cwd:
                failures += run(event, index, hook, sample, data, cwd)[0]

def wipe(folder):
    # git 的檔在 Windows 是唯讀的，先改成可寫再刪
    def force(function, path, _):
        os.chmod(path, 0o700)
        function(path)
    shutil.rmtree(folder, onerror=force)


# 背景留版：留成了，這一次的紀錄寫上留成了、再拿掉；沒留成（例：這台沒有 git）會寫上沒留成；一直停在「還沒留成」，就是背景那一支沒開起來或沒跑完
text = json.loads((plugin / 'text' / 'wei.json').read_text(encoding='utf-8'))
keepers = [(index, hook) for index, hook in enumerate(hook for group in hooks['UserPromptSubmit'] for hook in group['hooks']) if hook.get('args', [''])[-1] == 'private']
failures += [] if keepers else [f'{platform}｜UserPromptSubmit｜沒有管 private 版本紀錄的 hook']
for index, hook in keepers:
    data, project = tempfile.mkdtemp(), tempfile.mkdtemp()
    pathlib.Path(project, text['public_dir'], '.git').mkdir(parents=True)
    pathlib.Path(project, text['private_dir'], 'products').mkdir(parents=True)
    pathlib.Path(project, text['private_dir'], 'products', 'a.md').write_text('x', encoding='utf-8')
    failures += run('UserPromptSubmit', index, hook, {'prompt': '幫我看這份計畫'}, data, project)[0]
    marks = pathlib.Path(data, text['unkept_dir'])
    def first(mark):
        try:
            return mark.read_text(encoding='utf-8').splitlines()[:1]
        except OSError:
            return []
    def pending():
        # 還沒寫上留成了、沒留成，檔也還在（讀到空的是正在寫）
        return [mark for mark in marks.glob('*') if first(mark) not in ([text['unkept_kept']], [text['unkept_failed']]) and os.path.exists(mark)]
    limit = time.time() + 120
    while (pending() or not marks.exists()) and time.time() < limit:
        time.sleep(0.1)
    failures += [f'{platform}｜背景留版｜兩分鐘內沒有跑完'] if pending() or not marks.exists() else []
    kept = pathlib.Path(project, text['private_dir'], '.git').exists()
    failures += [f'{platform}｜背景留版｜這台有 git，卻沒有留成'] if shutil.which('git') and (not kept or any(first(mark) == [text['unkept_failed']] for mark in marks.glob('*'))) else []
    wipe(data)
    wipe(project)
print('\n'.join(failures) or f'{platform}：hooks.json 的每一個 hook 都跑過了，背景留版也跑完了')
sys.exit(1 if failures else 0)
