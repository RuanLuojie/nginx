# wei 的 hook：開對話時把劃線、偏離交給父 AI（主對話的 Claude），並清掉 stress 留下的東西；
# 計畫定下來（plan 模式核准、PLAN 檔被寫入）、工具執行失敗時，只提醒父 AI「現在要對撞」，不自己開子 AI。
# 子 AI 裡的工具事件（輸入帶 agent_id）、使用者自己中斷的失敗，不提醒。
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。外部依賴（輸入的 JSON、檔案）只在「邊界」那一段處理。
import contextlib, json, os, pathlib, shutil, sys

HERE = pathlib.Path(__file__).resolve().parent
TEXT = json.loads((HERE.parent / 'text' / 'wei.json').read_text(encoding='utf-8'))
DATA = pathlib.Path(os.environ.get('CLAUDE_PLUGIN_DATA', str(pathlib.Path.home() / '.claude' / 'plugins' / 'data' / 'wei-nginx')))
ROLES = DATA / TEXT['roles_file']


# ---- 邊界：外部依賴只在這裡接例外，接到就交回正規化過的值 ----

def read_event(raw):
    # <remarks>外部依賴缺陷：輸入不是 JSON 時丟 ValueError；是 JSON 但不是物件時 dict() 丟 TypeError 或 ValueError；都當成沒有事件</remarks>
    with contextlib.suppress(ValueError, TypeError):
        return dict(json.loads(raw))
    return {}


def make_data():
    # <remarks>外部依賴缺陷：沒有權限、磁碟滿時丟 OSError；建不起來的話，父 AI 要記漏掉的角色時自己會看到寫不進去</remarks>
    with contextlib.suppress(OSError):
        DATA.mkdir(parents=True, exist_ok=True)


def clean_old():
    # stress 留下的（家目錄的 .stress-runs/、Claude Code 給 stress 放資料的資料夾）都是舊流程的資料，wei 用不到，直接清掉；
    # 沒有就不做事，所以每次開對話都可以重做。rmtree 加 ignore_errors 不丟例外
    homes = [pathlib.Path.home() / name for name in TEXT['old_homes']]
    data = [path for pattern in TEXT['old_data'] for path in DATA.parent.glob(pattern)]
    [shutil.rmtree(path, ignore_errors=True) for path in homes + data]


# ---- 每種事件要給的東西 ----

def told(event_name, text):
    return {'hookSpecificOutput': {'hookEventName': event_name, 'additionalContext': text}}


def nothing(event):
    return {}


def session_start(event):
    clean_old()
    make_data()
    return told('SessionStart', TEXT['core'].replace('{{roles}}', str(ROLES)))


def plan_approved(event):
    return told('PostToolUse', TEXT['plan_reminder'])


def plan_written(event):
    # 只有寫入的檔名是 PLAN.md 才算計畫定下來；PureWindowsPath 同時認得 / 和 \，Windows、macOS、Linux 的路徑都切得對
    name = pathlib.PureWindowsPath(str(event.get('tool_input', {}).get('file_path', ''))).name
    return {True: plan_approved, False: nothing}[name == TEXT['plan_file']](event)


def failed(event):
    # 使用者自己中斷的不算過程中的問題
    return {False: lambda: told('PostToolUseFailure', TEXT['failure_reminder']), True: dict}[bool(event.get('is_interrupt', False))]()


# 判斷：哪一種事件 → 哪一個處理；PostToolUse 再看是哪個工具。表上沒有的一律什麼都不給
TOOLS = {'ExitPlanMode': plan_approved, 'Write': plan_written, 'Edit': plan_written}
EVENTS = {
    'SessionStart': lambda event: session_start,
    'PostToolUse': lambda event: TOOLS.get(event.get('tool_name', ''), nothing),
    'PostToolUseFailure': lambda event: failed,
}


def handle(event):
    # 子 AI 裡的工具事件（帶 agent_id）不提醒：提醒是給父 AI 的
    chosen = EVENTS.get(event.get('hook_event_name', ''), lambda event: nothing)(event)
    return {True: chosen, False: nothing}['agent_id' not in event](event)


# 輸入照 UTF-8 讀（Windows 的預設編碼不是 UTF-8）；輸出用 ASCII 跳脫，任何系統的編碼都寫得出去
print(json.dumps(handle(read_event(sys.stdin.buffer.read().decode('utf-8', 'replace')))))
