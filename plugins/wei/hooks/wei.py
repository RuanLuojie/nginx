# wei 的 hook：開對話時把要照 wei:run 做的時間點，和 rules/ 底下每一條規則的原文交給父 AI（主對話的 Claude），並清掉 stress 留下的東西；
# 計畫定下來（plan 模式核准、PLAN 檔或 wei 的規則被寫入）、工具執行失敗時，只提醒父 AI「現在要對撞」，不自己開子 AI。
# 「計畫定下來」在使用者送出一句話之後只提醒一次：同一句話之後再改 PLAN、規則不再提醒，使用者送出下一句話（或對話結束）才重新算。
# 子 AI 裡的工具事件（輸入帶 agent_id）、使用者自己中斷的失敗，不提醒。
# 文本風格：只有使用者打 `/wei:style` 的那一句（和它的下一句，讓他可以直接在對話裡回答存進哪個風格）才能寫入、刪除風格資料夾；
# 其他時候 Claude 和子 AI 碰到風格資料夾的寫入、刪除，程式擋下；風格資料夾有變動就重新產生一覽頁 styles.html。
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。外部依賴（輸入的 JSON、檔案）只在「邊界」那一段處理。
import contextlib, functools, html, json, os, pathlib, re, shutil, sys

HERE = pathlib.Path(__file__).resolve().parent
TEXT = json.loads((HERE.parent / 'text' / 'wei.json').read_text(encoding='utf-8'))
DATA = pathlib.Path(os.environ.get('CLAUDE_PLUGIN_DATA', str(pathlib.Path.home() / '.claude' / 'plugins' / 'data' / 'wei-nginx')))
ROLES = DATA / TEXT['roles_file']
REMINDED = DATA / TEXT['reminded_file']
STYLE = DATA / TEXT['style_dir']
STYLE_TURNS = DATA / TEXT['style_turns_file']
STYLE_PAGE = STYLE / TEXT['style_page_file']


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


def reminded():
    # 這一句話之後已經提醒過「計畫定下來」的對話
    # <remarks>外部依賴缺陷：檔案不在、讀不到時丟 OSError；內容壞掉時丟 ValueError 或 TypeError；都當成還沒提醒過</remarks>
    with contextlib.suppress(OSError, ValueError, TypeError):
        return [str(session) for session in json.loads(REMINDED.read_text(encoding='utf-8'))]
    return []


def save_reminded(sessions):
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話，同一句話之後會多提醒幾次，不會漏提醒</remarks>
    with contextlib.suppress(OSError):
        make_data()
        REMINDED.write_text(json.dumps(sorted(set(sessions))), encoding='utf-8')


def style_turns():
    # 每段對話最近兩句使用者打的話，各是不是 `/wei:style` 開頭：{對話: [上一句, 這一句]}
    # <remarks>外部依賴缺陷：檔案不在、讀不到時丟 OSError；內容壞掉時丟 ValueError、TypeError 或 AttributeError；都當成沒打過，門禁照樣擋</remarks>
    with contextlib.suppress(OSError, ValueError, TypeError, AttributeError):
        return {str(session): [bool(flag) for flag in flags][-2:] for session, flags in json.loads(STYLE_TURNS.read_text(encoding='utf-8')).items()}
    return {}


def save_style_turns(turns):
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話，門禁照「沒打過」擋，不會多放行</remarks>
    with contextlib.suppress(OSError):
        make_data()
        STYLE_TURNS.write_text(json.dumps(turns), encoding='utf-8')


def read_text(path):
    # 一份範例的原文
    # <remarks>外部依賴缺陷：讀不到時丟 OSError、編碼不是 UTF-8 時丟 UnicodeDecodeError（ValueError 的一種）；讀不到的那一份在一覽頁顯示空白</remarks>
    with contextlib.suppress(OSError, ValueError):
        return path.read_text(encoding='utf-8')
    return ''


def style_folders():
    # 風格資料夾底下的每個風格（一個風格一個資料夾），照名字排
    # <remarks>外部依賴缺陷：資料夾還沒建、讀不到時丟 OSError；當成還沒有任何風格</remarks>
    with contextlib.suppress(OSError):
        return sorted(filter(pathlib.Path.is_dir, STYLE.iterdir()))
    return []


def write_style_page(page):
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話一覽頁停在上一次的樣子，範例本身不受影響</remarks>
    with contextlib.suppress(OSError):
        STYLE.mkdir(parents=True, exist_ok=True)
        STYLE_PAGE.write_text(page, encoding='utf-8')


def read_rule(path):
    # 一條規則的原文
    # <remarks>外部依賴缺陷：檔案讀不到時丟 OSError；讀不到的那一條不給，其他照給（測試會擋規則沒跟著外掛的情況）</remarks>
    with contextlib.suppress(OSError):
        return path.read_text(encoding='utf-8').strip()
    return ''


def rule_texts():
    # 外掛裡 rules/ 底下每一條規則的原文，一條一個檔，照檔名排（規則之間不分先後，排序只是讓每次交出去的一樣）；不另外抄一份
    return [read_rule(path) for path in sorted((HERE.parent / TEXT['rules_dir']).glob('*.md'))]


def clean_old():
    # stress 留下的（家目錄的 .stress-runs/、Claude Code 給 stress 放資料的那幾個資料夾）都是舊流程的資料，wei 用不到，清掉；
    # 只清這幾個名字，別的外掛的資料不碰；沒有就不做事，所以每次開對話都可以重做。rmtree 加 ignore_errors 不丟例外
    homes = [pathlib.Path.home() / name for name in TEXT['old_homes']]
    data = [DATA.parent / name for name in TEXT['old_data']]
    [shutil.rmtree(path, ignore_errors=True) for path in homes + data]


# ---- 每種事件要給的東西 ----

def told(event_name, text):
    return {'hookSpecificOutput': {'hookEventName': event_name, 'additionalContext': text}}


def nothing(event):
    return {}


def pack(parts, rule):
    # 一條一條往目前這一份裝，裝不下就開新的一份；一條不切開
    # 每一條前面放分隔線，父 AI 才分得出一條規則從哪裡開始
    fits = len(parts[-1]) + len(TEXT['rule_sep']) + len(rule) <= TEXT['part_limit']
    return {True: lambda: parts[:-1] + [parts[-1] + TEXT['rule_sep'] + rule],
            False: lambda: parts + [TEXT['part_head'] + TEXT['rule_sep'] + rule]}[fits]()


def parts(rules):
    # 第一份是時間點、紀錄位置、風格資料夾位置，接著是每一條規則；Claude Code 每個 hook 一次最多收 10,000 字，所以分成幾份，每個 hook 交一份
    core = TEXT['core'].replace('{{roles}}', str(ROLES)).replace('{{style}}', str(STYLE)).replace('{{style_page}}', str(STYLE_PAGE))
    return functools.reduce(pack, filter(None, rules), [core])


# ---- 文本風格 ----

def sample_date(path):
    # 範例的檔名是存的日期時間加流水號（例：20261203-153000-01.md），一覽頁顯示成 2026-12-03 15:30
    stem = path.stem
    return '%s-%s-%s %s:%s' % (stem[0:4], stem[4:6], stem[6:8], stem[9:11], stem[11:13])


def style_section(folder):
    # 一個風格一區：區名是風格名，有「對話用」標記就標出來，底下每一份範例照原文排（最新的在上面）
    samples = sorted(folder.glob('*.md'), reverse=True)
    mark = {True: TEXT['style_page_mark'], False: ''}[(folder / TEXT['style_conversation_mark']).exists()]
    body = ''.join(TEXT['style_page_sample'].replace('{{date}}', html.escape(sample_date(path))).replace('{{text}}', html.escape(read_text(path))) for path in samples)
    return TEXT['style_page_section'].replace('{{name}}', html.escape(folder.name)).replace('{{mark}}', mark).replace('{{count}}', str(len(samples))).replace('{{samples}}', body)


def refresh_style_page():
    # 重新產生一覽頁：每個風格一區；還沒有任何風格時寫怎麼存
    sections = ''.join(map(style_section, style_folders()))
    write_style_page(TEXT['style_page'].replace('{{sections}}', {True: sections, False: TEXT['style_page_empty']}[bool(sections)]))


def touches_style(event):
    # 這個工具有沒有碰到風格資料夾：Write、Edit 看檔案路徑，Bash 看指令；斜線方向、大小寫都不管，家目錄寫法不同時看「資料夾名/style」那一段
    tool_input = event.get('tool_input', {})
    touched = ' '.join(str(tool_input.get(key, '')) for key in ('file_path', 'notebook_path', 'command')).replace('\\', '/').lower()
    marks = [STYLE.as_posix().lower(), (DATA.name + '/' + TEXT['style_dir']).lower()]
    return any(mark in touched for mark in marks)


def style_allowed(event):
    # 使用者這一句或上一句是 `/wei:style` 開頭，而且不是在子 AI 裡，才能動風格資料夾
    session = str(event.get('session_id', ''))
    return all([any(style_turns().get(session, [])), 'agent_id' not in event])


def guard(event):
    # 碰到風格資料夾、又不是使用者打 `/wei:style` 的時候，擋下這個工具
    block = all([touches_style(event), not style_allowed(event)])
    denied = {'hookSpecificOutput': {'hookEventName': 'PreToolUse', 'permissionDecision': 'deny', 'permissionDecisionReason': TEXT['style_denied']}}
    return {True: denied, False: {}}[block]


def record_style_turn(event):
    # 記下這一句是不是 `/wei:style` 開頭，只留最近兩句
    session = str(event.get('session_id', ''))
    typed = str(event.get('prompt', '')).lstrip().startswith(TEXT['style_command'])
    turns = style_turns()
    turns[session] = (turns.get(session, []) + [typed])[-2:]
    save_style_turns(turns)


# 這一個 hook 交第幾份：hooks.json 開對話時開好幾個 hook，各帶一個數字；沒帶的是第 0 份
PART = int((sys.argv[1:] + ['0'])[0])


def session_start(event):
    clean_old()
    make_data()
    # 一覽頁只由第 0 份的 hook 重新產生一次，其他幾份不重複寫
    {0: refresh_style_page}.get(PART, dict)()
    mine = (parts(rule_texts()) + [''] * (PART + 1))[PART]
    return {True: lambda: told('SessionStart', mine), False: dict}[bool(mine)]()


def next_turn(event):
    # 使用者送出一句話、或對話結束：這段對話的「計畫定下來」重新算
    session = str(event.get('session_id', ''))
    save_reminded(filter(lambda other: other != session, reminded()))
    return {}


def typed_sentence(event):
    # 使用者自己打了一句話：記下是不是 `/wei:style`，「計畫定下來」重新算
    record_style_turn(event)
    return next_turn(event)


NOT_TYPED = [re.compile(pattern, re.S) for pattern in TEXT['not_typed_patterns']]


def own_words(prompt):
    # 使用者自己打的字：拿掉系統塞進來的標籤區塊（例：子 AI 做完的 <task-notification>）、註解、引用的行
    return functools.reduce(lambda text, pattern: pattern.sub('', text), NOT_TYPED, str(prompt)).strip()


def prompt_sent(event):
    # 只有使用者自己打了字，才算送出新的一句話；子 AI 做完時 Claude Code 送進來的通知也會觸發這個事件，那不算
    return {True: typed_sentence, False: nothing}[bool(own_words(event.get('prompt', '')))](event)


def plan_settled(event):
    # 這一句話之後還沒提醒過，才提醒，並記下來
    session = str(event.get('session_id', ''))
    def remind():
        save_reminded(reminded() + [session])
        return told('PostToolUse', TEXT['plan_reminder'])
    return {True: dict, False: remind}[session in reminded()]()


def plan_written(event):
    # 寫入的檔名是 PLAN.md，或是 wei 的規則（wei/rules/ 底下的 .md），才算計畫定下來；PureWindowsPath 同時認得 / 和 \，Windows、macOS、Linux 的路徑都切得對
    path = pathlib.PureWindowsPath(str(event.get('tool_input', {}).get('file_path', '')))
    rule = ([part.lower() for part in path.parts[-3:-1]], path.suffix) == (['wei', TEXT['rules_dir']], '.md')
    return {True: plan_settled, False: nothing}[any([path.name == TEXT['plan_file'], rule])](event)


def failed(event):
    # 使用者自己中斷的不算過程中的問題
    return {False: lambda: told('PostToolUseFailure', TEXT['failure_reminder']), True: dict}[bool(event.get('is_interrupt', False))]()


def after_tool(event):
    # 工具做完：碰到風格資料夾就重新產生一覽頁；再看是不是計畫定下來
    {True: refresh_style_page, False: dict}[touches_style(event)]()
    return TOOLS.get(event.get('tool_name', ''), nothing)(event)


# 判斷：哪一種事件 → 哪一個處理；PostToolUse 再看是哪個工具。表上沒有的一律什麼都不給
TOOLS = {'ExitPlanMode': plan_settled, 'Write': plan_written, 'Edit': plan_written, 'MultiEdit': plan_written}
EVENTS = {
    'SessionStart': lambda event: session_start,
    'UserPromptSubmit': lambda event: prompt_sent,
    'SessionEnd': lambda event: next_turn,
    'PreToolUse': lambda event: guard,
    'PostToolUse': lambda event: after_tool,
    'PostToolUseFailure': lambda event: failed,
}


def handle(event):
    # 子 AI 裡的工具事件（帶 agent_id）不提醒：提醒是給父 AI 的；但風格門禁對子 AI 也要擋，所以 PreToolUse 照樣處理
    chosen = EVENTS.get(event.get('hook_event_name', ''), lambda event: nothing)(event)
    return {True: chosen, False: nothing}[any(['agent_id' not in event, event.get('hook_event_name') == 'PreToolUse'])](event)


# 輸入照 UTF-8 讀（Windows 的預設編碼不是 UTF-8）；輸出用 ASCII 跳脫，任何系統的編碼都寫得出去
print(json.dumps(handle(read_event(sys.stdin.buffer.read().decode('utf-8', 'replace')))))
