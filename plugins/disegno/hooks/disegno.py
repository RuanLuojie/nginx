# disegno 的 hook：
# 開對話時（含對話壓縮後重開）交給 Claude 一段短短的指路：做畫面、修畫面之前先讀哪幾份規則和範本，路徑寫絕對路徑。
# 不交規則原文，Claude 做畫面時自己去讀；所以規則加多少條都不會超過 Claude Code 一次 10,000 字的上限，不做畫面的對話也只多讀這一段。
# Claude 用 Read 讀規則、範本：直接放行、不跳權限詢問，讀成功才記下讀過；要改畫面檔時還沒讀完就擋下，列出還沒讀的那幾份。父 AI 和每個子 AI 各記各的。
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。外部依賴（輸入的 JSON、檔案系統）只在「邊界」那一段處理。
import contextlib, json, os, pathlib, re, shutil, sys, time

ROOT = pathlib.Path(__file__).resolve().parent.parent
TEXT = json.loads((ROOT / 'text' / 'disegno.json').read_text(encoding='utf-8'))
# 讀過的紀錄放在 Claude Code 給外掛放資料的資料夾：外掛更新、換版都不會動到
DATA = pathlib.Path(os.environ.get('CLAUDE_PLUGIN_DATA', str(pathlib.Path.home() / '.claude' / 'plugins' / 'data' / 'disegno-nginx')))
READ = DATA / TEXT['read_dir']
WRITE_TOOLS = ('Write', 'Edit', 'MultiEdit', 'NotebookEdit')
SHELL_TOOLS = ('Bash', 'PowerShell')
# 畫面檔的檔名：前面是檔名會有的字（或萬用字元），後面不再接字；所以 jQuery 的 .html(、.css( 不算
SCREEN = re.compile(r'[\w*\]\}]\.(' + '|'.join(TEXT['screen_extensions']) + r')(?![\w(])', re.I)
SCRIPT = re.compile(r'\.(' + '|'.join(TEXT['script_extensions']) + r')$', re.I)
SHELL_WRITES = re.compile('|'.join(TEXT['shell_write_patterns']), re.I)
# 指令裡指到暫存資料夾的路徑（例：把抓下來的網頁存成暫存的 .html 來驗）：不是專案的畫面檔
TEMP_PATHS = re.compile(r'[^\s"\']*(' + '|'.join(TEXT['temp_path_patterns']) + r')[^\s"\']*', re.I)


# ---- 邊界：外部依賴只在這裡接例外，接到就交回正規化過的值 ----

def read_event(raw):
    # <remarks>外部依賴缺陷：輸入不是 JSON 時丟 ValueError；是 JSON 但不是物件時 dict() 丟 TypeError 或 ValueError；都當成沒有事件</remarks>
    with contextlib.suppress(ValueError, TypeError):
        return dict(json.loads(raw))
    return {}


def mark(folder, name):
    # 記下讀過一份：一份一個空檔，同時讀好幾份也不會互相蓋掉
    # <remarks>外部依賴缺陷：資料夾建不起來、檔寫不進去時丟 OSError；記不到就當成沒讀過，再讀一次就好</remarks>
    with contextlib.suppress(OSError):
        folder.mkdir(parents=True, exist_ok=True)
        (folder / name).touch()


def marked(folder):
    # 記下讀過的每一份的檔名
    # <remarks>外部依賴缺陷：資料夾不存在、讀不到時丟 OSError；當成一份都沒讀過</remarks>
    with contextlib.suppress(OSError):
        return {path.name for path in folder.iterdir()}
    return set()


def folders_in(folder):
    # <remarks>外部依賴缺陷：資料夾不存在、讀不到時丟 OSError；當成裡面沒有東西</remarks>
    with contextlib.suppress(OSError):
        return list(folder.iterdir())
    return []


def mtime(path):
    # <remarks>外部依賴缺陷：檔案剛被刪、沒權限時丟 OSError；當成很久以前改的</remarks>
    with contextlib.suppress(OSError):
        return os.path.getmtime(path)
    return 0.0


def forget(folder):
    # 整個資料夾刪掉；rmtree 加 ignore_errors 不丟例外，沒有這個資料夾也不做事
    shutil.rmtree(folder, ignore_errors=True)


# ---- 要給的東西 ----

def rule_paths():
    # 外掛裡 rules/ 底下每一份規則的絕對路徑，照檔名排，每次交出去的都一樣；多放一個檔就會一起給，不用改程式
    return [str(path) for path in sorted((ROOT / TEXT['rules_dir']).glob('*.md'))]


def required():
    # 改畫面檔之前要讀完的每一份：每一份規則，加上範本
    return rule_paths() + [str(ROOT / TEXT['library'])]


def pointer():
    # 指路：要讀的規則一行一份，最後是範本的位置
    rules = '\n'.join('* ' + path for path in rule_paths())
    return TEXT['pointer'].replace('{{rules}}', rules).replace('{{library}}', str(ROOT / TEXT['library']))


def deny(reason):
    return {'hookSpecificOutput': {'hookEventName': 'PreToolUse', 'permissionDecision': 'deny', 'permissionDecisionReason': reason}}


def nothing(event):
    return {}


# ---- 讀過的紀錄 ----

def safe(value):
    # 拿來當資料夾名的字：只留英數、底線、連字號
    return 's-' + re.sub(r'[^A-Za-z0-9_-]', '_', str(value))


def session_folder(event):
    # 一段對話一個資料夾
    return READ / safe(event.get('session_id', ''))


def reader_folder(event):
    # 父 AI 和每個子 AI 各一格：子 AI 的事件帶 agent_id
    return session_folder(event) / safe(event.get('agent_id', 'main'))


def key_of(path):
    # 比路徑：斜線方向、大小寫都不管
    return str(path).replace('\\', '/').lower()


def as_dict(value):
    return {True: value, False: {}}[isinstance(value, dict)]


def target_of(event):
    # 這個工具讀、寫的檔
    tool_input = as_dict(event.get('tool_input'))
    return str(tool_input.get('file_path', tool_input.get('notebook_path', '')))


def read_names(event):
    # 這個工具是用 Read 讀規則或範本的話，讀的那一份的檔名；不是就沒有
    target = key_of(target_of(event))
    names = [pathlib.Path(path).name for path in filter(lambda path: key_of(path) == target, required())]
    return {True: names, False: []}[event.get('tool_name') == 'Read']


def missing(event):
    # 這個 AI 還沒讀的每一份
    seen = marked(reader_folder(event))
    return list(filter(lambda path: pathlib.Path(path).name not in seen, required()))


def sweep():
    # 對話沒正常關掉時留下的紀錄：超過 read_keep_days 天沒動的清掉
    limit = time.time() - TEXT['read_keep_days'] * 86400
    [forget(folder) for folder in filter(lambda folder: mtime(folder) < limit, folders_in(READ))]


# ---- 要改畫面檔嗎 ----

def touched(event):
    # 這個工具會改到的東西，拿來看裡面有沒有畫面檔的那段字：
    # 用 Write、Edit 寫一支腳本 → 腳本的檔名和內容（腳本提到畫面檔，跑起來多半就是去改它）；寫別的檔 → 檔名；
    # 用 Bash、PowerShell 跑會寫檔的指令 → 整段指令，拿掉指到暫存資料夾的路徑；其他（只讀、只搜尋）→ 沒有
    tool = event.get('tool_name')
    tool_input = as_dict(event.get('tool_input'))
    target = target_of(event)
    command = str(tool_input.get('command', ''))
    rows = [(all([tool in WRITE_TOOLS, bool(SCRIPT.search(target))]), lambda: json.dumps(tool_input, ensure_ascii=False)),
            (tool in WRITE_TOOLS, lambda: target),
            (all([tool in SHELL_TOOLS, bool(SHELL_WRITES.search(command))]), lambda: TEMP_PATHS.sub('', command)),
            (True, str)]
    return next(filter(lambda row: row[0], rows))[1]()


# ---- 每種事件 ----

def session_start(event):
    # 開對話：清掉放太久的紀錄；對話壓縮後重開的，之前讀過的內容已經不在 Claude 手上，紀錄清掉、改畫面檔前重讀
    sweep()
    {'compact': forget}.get(event.get('source'), nothing)(session_folder(event))
    return {'hookSpecificOutput': {'hookEventName': 'SessionStart', 'additionalContext': pointer()}}


def guard(event):
    # 工具要跑之前：讀規則、範本的直接放行，不跳權限詢問（規則放在專案外，不放行的話每一份都要使用者按同意）；
    # 要改畫面檔而這個 AI 還沒讀完的，擋下，列出還沒讀的
    allowed = {'hookSpecificOutput': {'hookEventName': 'PreToolUse', 'permissionDecision': 'allow'}}
    def checked():
        left = missing(event)
        reason = TEXT['denied'].replace('{{missing}}', '\n'.join('* ' + path for path in left))
        return {True: lambda: deny(reason), False: dict}[bool(left)]()
    rows = [(bool(read_names(event)), lambda: allowed),
            (bool(SCREEN.search(touched(event))), checked),
            (True, dict)]
    return next(filter(lambda row: row[0], rows))[1]()


def after_tool(event):
    # 工具做完：用 Read 讀完一份規則或範本，記下這個 AI 讀過這一份（被擋下、沒讀成的不會到這裡）
    [mark(reader_folder(event), name) for name in read_names(event)]
    return {}


def session_end(event):
    # 對話關掉：這段對話的紀錄清掉
    forget(session_folder(event))
    return {}


# 判斷：哪一種事件 → 哪一個處理；表上沒有的一律什麼都不給
EVENTS = {'SessionStart': session_start, 'PreToolUse': guard, 'PostToolUse': after_tool, 'SessionEnd': session_end}


def handle(event):
    return EVENTS.get(event.get('hook_event_name', ''), nothing)(event)


# 輸入照 UTF-8 讀（Windows 的預設編碼不是 UTF-8）；輸出用 ASCII 跳脫，任何系統的編碼都寫得出去
print(json.dumps(handle(read_event(sys.stdin.buffer.read().decode('utf-8', 'replace')))))
