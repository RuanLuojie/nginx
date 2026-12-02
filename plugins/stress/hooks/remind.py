# 提醒 Claude 在兩個時間點先問使用者要不要跑 stress（Q38）：
# 1. 計畫定下來（使用者核准 plan，ExitPlanMode 之後）：把提醒加進 Claude 看得到的內容。
# 2. 要推上去之前（Bash 裡的 git push）：同一個對話、同一個 commit 第一次推時擋下，理由寫給 Claude：先問使用者。
#    使用者回答後 Claude 再推一次，就不再擋（記在外掛的資料資料夾裡）。
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。外部依賴只在邊界接。
import contextlib, json, os, re, subprocess, sys
from pathlib import Path

COST = '用 sonnet 一輪大約 5 到 10 美元、幾十分鐘，通常要兩三輪；用 haiku 比較便宜'
PLAN = ('計畫定下來了。照使用者定的流程，開始改之前先問使用者：要不要用 stress（/stress:run）撞這份計畫，'
        '並說大概會花多少（%s）。使用者說好才跑；說不用，就照計畫做。' % COST)
PUSH = ('要推上去了。照使用者定的流程，推之前先問使用者：要不要用 stress（/stress:run）撞這次的改動，'
        '並說大概會花多少（%s）。使用者說不用，就再推一次，這次不會再擋；說好，就照 stress 的 run 技能跑完再推。' % COST)
PUSHING = re.compile(r'(^|[;&|(\n])\s*git\s+(-\S+\s+(\S+\s+)?)*push(\s|$)')


def read_json(text, fallback):
    # <remarks>外部依賴缺陷：輸入或檔案不是 JSON 時丟 ValueError</remarks>
    with contextlib.suppress(ValueError):
        return json.loads(text)
    return fallback


def head(folder):
    # <remarks>外部依賴缺陷：資料夾不存在、沒有 git 時丟 OSError</remarks>
    with contextlib.suppress(OSError):
        done = subprocess.run(['git', 'rev-parse', 'HEAD'], cwd=folder, capture_output=True, text=True, timeout=10)
        return done.stdout.strip()
    return ''


def asked_file():
    return Path(os.environ.get('CLAUDE_PLUGIN_DATA', str(Path.home() / '.stress-runs'))) / 'asked.json'


def plan_reminder(event):
    return {'hookSpecificOutput': {'hookEventName': 'PostToolUse', 'additionalContext': PLAN}}


def push_reminder(event):
    command = str(event.get('tool_input', {}).get('command', ''))
    key = '%s %s' % (event.get('session_id', ''), head(event.get('cwd', '.')))
    path = asked_file()
    asked = read_json({True: lambda: path.read_text(encoding='utf-8'), False: lambda: '[]'}[path.exists()](), [])
    first = all((bool(PUSHING.search(command)), key not in asked))
    def stop():
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps((asked + [key])[-200:]), encoding='utf-8')
        return {'hookSpecificOutput': {'hookEventName': 'PreToolUse', 'permissionDecision': 'deny', 'permissionDecisionReason': PUSH}}
    return {True: stop, False: dict}[first]()


# 判斷：哪一種事件 → 要給的提醒；其他事件什麼都不給
HANDLERS = {('PostToolUse', 'ExitPlanMode'): plan_reminder, ('PreToolUse', 'Bash'): push_reminder}

event = read_json(sys.stdin.read(), {})
handler = HANDLERS.get((event.get('hook_event_name'), event.get('tool_name')), lambda event: {})
print(json.dumps(handler(event), ensure_ascii=False))
