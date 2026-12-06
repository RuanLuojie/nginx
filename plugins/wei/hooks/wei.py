# wei 的 hook：開對話時把 rules/ 底下每一條規則的原文交給父 AI（主對話的 Claude），並清掉舊版留下的東西。
# 交出去的每一樣東西（回覆、PLAN）都先由沒有記憶的子 AI 拿規則撞過：
# 父 AI 每次要回覆，先用 Write 把要回的字寫進草稿檔；寫好時（PostToolUse）程式拿草稿寫材料檔，
# 自己用正在跑的那支 Claude Code 開沒有記憶的子 AI（找角色、只找漏掉的、每個角色一個同時開），撞完刪掉草稿、記下撞過的那一份、把結果交給父 AI。
# 父 AI 要結束回覆（Stop）時，打在對話框的定稿要跟最後一次撞過的草稿一樣；還沒撞過、或對不上，就擋下，擋到對得上為止。
# 父 AI 存好 PLAN.md，程式就撞那一份，記下撞過的內容；這一句話還沒寫 PLAN、或改過的 PLAN 現在的內容沒撞過，就不讓 AI 改對話資料夾底下的檔。
# 文本風格：只有使用者打 `/wei:style` 的那一句（和它的下一句，讓他可以直接在對話裡回答存進哪個風格）才能寫入、刪除風格資料夾；
# 其他時候 Claude 和子 AI 碰到風格資料夾的寫入、刪除，程式擋下；風格資料夾有變動就重新產生一覽頁 styles.html。
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。外部依賴（輸入的 JSON、檔案、子程序）只在「邊界」那一段處理。
import contextlib, ctypes, functools, hashlib, html, itertools, json, os, pathlib, re, shutil, subprocess, sys, time
from concurrent.futures import ThreadPoolExecutor

HERE = pathlib.Path(__file__).resolve().parent
TEXT = json.loads((HERE.parent / 'text' / 'wei.json').read_text(encoding='utf-8'))
DATA = pathlib.Path(os.environ.get('CLAUDE_PLUGIN_DATA', str(pathlib.Path.home() / '.claude' / 'plugins' / 'data' / 'wei-nginx')))
ROLES = DATA / TEXT['roles_file']
STYLE = DATA / TEXT['style_dir']
STYLE_TURNS = DATA / TEXT['style_turns_file']
STYLE_PAGE = STYLE / TEXT['style_page_file']
TURNS = DATA / TEXT['turns_dir']
MATERIALS = DATA / TEXT['materials_dir']
DRAFTS = DATA / TEXT['drafts_dir']
RUNS = DATA / TEXT['runs_dir']
RESULTS = DATA / TEXT['results_dir']
PLANS = DATA / TEXT['plans_dir']
PROMPTS = HERE.parent / TEXT['prompts_dir']
WRITE_TOOLS = ('Write', 'Edit', 'MultiEdit', 'NotebookEdit')
PLAN_TOOLS = ('Write', 'Edit', 'MultiEdit')
CHANGE_TOOLS = WRITE_TOOLS + ('Bash', 'PowerShell')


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
    # 一份檔的原文
    # <remarks>外部依賴缺陷：讀不到時丟 OSError、編碼不是 UTF-8 時丟 UnicodeDecodeError（ValueError 的一種）；讀不到就當成空的</remarks>
    with contextlib.suppress(OSError, ValueError):
        return pathlib.Path(path).read_text(encoding='utf-8')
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


def load_turn(session):
    # 這段對話最近一句使用者的話：{prompt: 打的字, time: 送出的時間（秒）, iso: 同一刻的 UTC 時間字, collided: 這句話之後有沒有撞過草稿, draft: 最後一次撞過的草稿}
    # <remarks>外部依賴缺陷：檔案不在、讀不到時丟 OSError；內容壞掉時丟 ValueError、TypeError、KeyError；都當成還沒記過；
    # 0.4.0 記的沒有 collided、0.5.1 以前記的沒有 draft，當成還沒撞過</remarks>
    with contextlib.suppress(OSError, ValueError, TypeError, KeyError):
        turn = dict(json.loads((TURNS / (session + '.json')).read_text(encoding='utf-8')))
        return {'prompt': str(turn['prompt']), 'time': float(turn['time']), 'iso': str(turn['iso']),
                'collided': bool(turn.get('collided', False)), 'draft': str(turn.get('draft', ''))}
    return {}


def save_turn(session, turn):
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話，結束回覆時照「沒記到這一句話」不擋</remarks>
    with contextlib.suppress(OSError):
        TURNS.mkdir(parents=True, exist_ok=True)
        (TURNS / (session + '.json')).write_text(json.dumps(turn, ensure_ascii=False), encoding='utf-8')


def plan_record(session):
    # 這段對話每一份撞過的 PLAN：{PLAN 的路徑（小寫、正斜線）: [存的時候的路徑, 撞的時候內容的 sha256]}
    # <remarks>外部依賴缺陷：檔案不在、讀不到時丟 OSError；內容壞掉時丟 ValueError、TypeError、AttributeError、IndexError；都當成還沒撞過任何 PLAN，改檔照樣擋</remarks>
    with contextlib.suppress(OSError, ValueError, TypeError, AttributeError, IndexError):
        return {str(key): [str(value[0]), str(value[1])] for key, value in dict(json.loads((PLANS / (session + '.json')).read_text(encoding='utf-8'))).items()}
    return {}


def save_plan_record(session, record):
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話，改檔時照「PLAN 沒撞過」擋，不會多放行</remarks>
    with contextlib.suppress(OSError):
        PLANS.mkdir(parents=True, exist_ok=True)
        (PLANS / (session + '.json')).write_text(json.dumps(record, ensure_ascii=False), encoding='utf-8')


def digest(path):
    # 一份檔現在的內容的 sha256
    # <remarks>外部依賴缺陷：讀不到時丟 OSError；當成空字串，跟記下的對不上就照「沒撞過」擋</remarks>
    with contextlib.suppress(OSError):
        return hashlib.sha256(pathlib.Path(path).read_bytes()).hexdigest()
    return ''


def write_material(path, text):
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話，找角色的子 AI 會回讀不到材料，父 AI 照樣被擋著</remarks>
    with contextlib.suppress(OSError):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf-8')


def write_result(path, text):
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話，父 AI 用 Read 讀會看到沒有這個檔，照對撞規則告訴使用者這次沒撞成</remarks>
    with contextlib.suppress(OSError):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf-8')


def forget(session):
    # 對話結束：這段對話記下的那一句話、撞過的 PLAN、材料檔、結果檔（連同每一份 PLAN 的）、沒撞到的草稿都不用了；刪不掉的留著也只是佔一點空間，下次同一段對話會蓋掉
    [remove(folder / (session + suffix)) for folder, suffix in ((TURNS, '.json'), (PLANS, '.json'), (MATERIALS, '.md'), (RESULTS, '.md'), (DRAFTS, '.md'), (RUNS, '.md'))]
    [remove(path) for folder in (MATERIALS, RESULTS) for path in folder.glob(session + TEXT['plan_tag'] + '*.md')]


def mtime(path):
    # <remarks>外部依賴缺陷：檔案剛被刪、沒權限時丟 OSError；當成很久以前改的</remarks>
    with contextlib.suppress(OSError):
        return os.path.getmtime(path)
    return 0.0


def parse_line(line):
    # 對話紀錄的一行
    # <remarks>外部依賴缺陷：不是 JSON、不是物件時丟 ValueError、TypeError；那一行當成沒有</remarks>
    with contextlib.suppress(ValueError, TypeError):
        return dict(json.loads(line))
    return {}


def remove(path):
    # <remarks>外部依賴缺陷：刪不掉時丟 OSError；草稿留著的話，下一次父 AI 用 Write 新建會被要求先讀，照樣寫得進去</remarks>
    with contextlib.suppress(OSError):
        pathlib.Path(path).unlink(missing_ok=True)


def exe_windows(pid):
    # Windows：用 QueryFullProcessImageNameW 問這個程序的執行檔（只要查詢權限 0x1000）
    kernel = ctypes.WinDLL('kernel32')
    kernel.OpenProcess.restype = ctypes.c_void_p
    kernel.QueryFullProcessImageNameW.argtypes = [ctypes.c_void_p, ctypes.c_uint32, ctypes.c_wchar_p, ctypes.POINTER(ctypes.c_uint32)]
    kernel.CloseHandle.argtypes = [ctypes.c_void_p]
    handle = kernel.OpenProcess(0x1000, False, pid)
    size = ctypes.c_uint32(32768)
    name = ctypes.create_unicode_buffer(size.value)
    kernel.QueryFullProcessImageNameW(handle, 0, name, ctypes.byref(size))
    kernel.CloseHandle(handle)
    return name.value


def exe_linux(pid):
    return os.readlink('/proc/%d/exe' % pid)


def exe_mac(pid):
    # macOS：用系統的 libproc 問這個程序的執行檔完整路徑（ps 的 comm 不一定是完整路徑，CI 實測開不起來）
    libproc = ctypes.CDLL('/usr/lib/libproc.dylib')
    path = ctypes.create_string_buffer(4096)
    libproc.proc_pidpath(ctypes.c_int(pid), path, ctypes.c_uint32(4096))
    return path.value.decode('utf-8', 'replace')


# 判斷：哪一種系統 → 怎麼問一個程序的執行檔
EXE_OF = {'win32': exe_windows, 'linux': exe_linux, 'darwin': exe_mac}


def running_claude():
    # 正在跑這段對話的那支 Claude Code（環境變數 CLAUDE_PID 那個程序）的執行檔；不看檔名（Linux 原生安裝的檔名是版本號）；問不到就用 PATH 上的 claude
    # <remarks>外部依賴缺陷：沒有 CLAUDE_PID、不是數字時 int() 丟 ValueError；程序不在、沒權限時丟 OSError；
    # Windows 的 kernel32 叫不到時丟 AttributeError 或 OSError；都改用 PATH 上的 claude</remarks>
    found = ''
    with contextlib.suppress(ValueError, OSError, AttributeError, TypeError):
        found = str(EXE_OF.get(sys.platform, lambda pid: '')(int(os.environ.get('CLAUDE_PID', ''))))
    on_path = shutil.which('claude')
    fallback = {True: str(on_path), False: 'claude'}[bool(on_path)]
    return {True: found, False: fallback}[bool(found)]


def ask(binary, prompt_name, prompt):
    # 開一個沒有記憶的子 AI（--safe-mode 不載 CLAUDE.md、記憶、技能、外掛、hook、MCP），只能讀檔、搜尋、讀網頁，交回它回的字
    # <remarks>外部依賴缺陷：執行檔不在時丟 OSError；超過時限丟 TimeoutExpired（SubprocessError 的一種，子程序會被收掉）；
    # 參數裡有不能交給系統的字元時丟 ValueError；都當成這個子 AI 沒有交回</remarks>
    tools = ','.join(TEXT['child_tools'])
    args = [binary, '-p', '--safe-mode', '--model', TEXT['model'], '--tools', tools, '--allowedTools', tools,
            '--no-session-persistence', '--system-prompt', read_text(PROMPTS / prompt_name), prompt]
    done = subprocess.CompletedProcess(args, 1, '', TEXT['child_failed'])
    with contextlib.suppress(OSError, subprocess.SubprocessError, ValueError):
        DATA.mkdir(parents=True, exist_ok=True)
        done = subprocess.run(args, capture_output=True, stdin=subprocess.DEVNULL, cwd=str(DATA), text=True, encoding='utf-8', errors='replace',
                              timeout=TEXT['child_timeout'], creationflags={'win32': 0x08000000}.get(sys.platform, 0))
    # capture_output 加 text，stdout、stderr 一定是字串
    said = done.stdout.strip()
    error = (done.stderr.strip() + ' ' + said)[:TEXT['error_limit']]
    return {True: said, False: TEXT['no_answer_head'] + fill(TEXT['no_answer'], binary=binary) + error}[all([done.returncode == 0, bool(said)])]


def rule_files():
    # 外掛裡 rules/ 底下的每一條規則，一條一個檔，照檔名排（規則之間不分先後，排序只是讓每次交出去的一樣）
    return sorted((HERE.parent / TEXT['rules_dir']).glob('*.md'))


def rule_texts():
    # 每一條規則的原文；不另外抄一份
    return [read_rule(path) for path in rule_files()]


def clean_old():
    # stress 留下的（家目錄的 .stress-runs/、Claude Code 給 stress 放資料的那幾個資料夾）都是舊流程的資料，wei 用不到，清掉；
    # wei 0.3.0 在自己資料夾留下的檔（reminded.json）0.4.0 起用不到，也刪掉；
    # 只清這幾個名字，別的外掛的資料不碰；沒有就不做事，所以每次開對話都可以重做。rmtree 加 ignore_errors 不丟例外
    homes = [pathlib.Path.home() / name for name in TEXT['old_homes']]
    data = [DATA.parent / name for name in TEXT['old_data']]
    [shutil.rmtree(path, ignore_errors=True) for path in homes + data]
    [remove(DATA / name) for name in TEXT['old_files']]


# ---- 每種事件要給的東西 ----

def fill(template, **values):
    # 把範本裡的 {{名稱}} 一次換成值；只掃一遍，值裡面剛好有 {{名稱}}（例：使用者打的字）也不會再被換
    return re.sub(r'\{\{(\w+)\}\}', lambda found: str(values.get(found.group(1), found.group(0))), template)


def told(event_name, text):
    return {'hookSpecificOutput': {'hookEventName': event_name, 'additionalContext': text}}


def deny(reason):
    return {'hookSpecificOutput': {'hookEventName': 'PreToolUse', 'permissionDecision': 'deny', 'permissionDecisionReason': reason}}


def nothing(event):
    return {}


def pack(parts, rule):
    # 一條一條往目前這一份裝，裝不下就開新的一份；一條不切開
    # 每一條前面放分隔線，父 AI 才分得出一條規則從哪裡開始
    fits = len(parts[-1]) + len(TEXT['rule_sep']) + len(rule) <= TEXT['part_limit']
    return {True: lambda: parts[:-1] + [parts[-1] + TEXT['rule_sep'] + rule],
            False: lambda: parts + [TEXT['part_head'] + TEXT['rule_sep'] + rule]}[fits]()


def style_list():
    # 現有的風格名，有「對話用」標記的標出來；父 AI 照這份就知道有哪些，不用自己列風格資料夾（那會被門禁擋）
    names = TEXT['style_list_sep'].join(folder.name + {True: TEXT['style_list_mark'], False: ''}[(folder / TEXT['style_conversation_mark']).exists()]
                                        for folder in style_folders())
    return {True: names, False: TEXT['style_list_empty']}[bool(names)]


def parts(rules, session):
    # 第一份是說明、草稿檔、紀錄位置、風格資料夾位置和現有的風格，接著是每一條規則；Claude Code 每個 hook 一次最多收 10,000 字，所以分成幾份，每個 hook 交一份
    core = (TEXT['core'].replace('{{draft}}', str(DRAFTS / (session + '.md'))).replace('{{runs}}', str(RUNS / (session + '.md')))
            .replace('{{roles}}', str(ROLES)).replace('{{style}}', str(STYLE)).replace('{{styles}}', style_list()).replace('{{style_page}}', str(STYLE_PAGE)))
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


def record_style_turn(event):
    # 記下這一句是不是 `/wei:style` 開頭，只留最近兩句
    session = str(event.get('session_id', ''))
    typed = str(event.get('prompt', '')).lstrip().startswith(TEXT['style_command'])
    turns = style_turns()
    turns[session] = (turns.get(session, []) + [typed])[-2:]
    save_style_turns(turns)


# ---- 這一句話：記下來、寫材料、檢查有沒有撞 ----

def now_iso():
    # 對話紀錄的時間是 UTC 的「年-月-日T時:分:秒…」，照同樣寫法比字串就分得出先後
    return time.strftime('%Y-%m-%dT%H:%M:%S', time.gmtime())


def walk_files(root):
    # root 底下的每一個檔，跳過 .git；os.walk 碰到讀不到的資料夾會略過，不丟例外
    for folder, subfolders, names in os.walk(root):
        subfolders[:] = list(filter(lambda name: name != '.git', subfolders))
        yield from (os.path.join(folder, name) for name in names)


def newer_files(root, since):
    # root 底下修改時間比 since 新的檔；最多看 walk_limit 個檔，大資料夾也不會讓回覆卡住
    return list(filter(lambda path: mtime(path) > since, itertools.islice(walk_files(root), TEXT['walk_limit'])))


def entries_since(event, iso):
    # 對話紀錄裡這一句話之後的每一筆
    lines = read_text(event.get('transcript_path', '')).splitlines()
    return list(filter(lambda entry: str(entry.get('timestamp', '')) >= iso, map(parse_line, lines)))


def dicts(items):
    return list(filter(lambda item: isinstance(item, dict), items))


def as_dict(value):
    return {True: value, False: {}}[isinstance(value, dict)]


def as_list(value):
    return {True: value, False: []}[isinstance(value, list)]


def blocks_of(entry):
    # 一筆紀錄裡的每一塊內容（文字、工具呼叫、工具結果）
    return dicts(as_list(as_dict(entry.get('message')).get('content')))


def role_rows(text):
    # 找角色的子 AI 交回的「### 角色」下面一個角色一行「角色｜要做成的事｜依據」，到空行為止；「零個」「無」「需求還不完整」那種行沒有「｜」，不算角色
    sections = re.split(r'(?m)^### 角色[ \t]*$', text)[1:]
    lines = [line for section in sections for line in section.strip().split('\n\n')[0].splitlines()]
    return [(cells + [''])[:2] for cells in ([cell.strip() for cell in line.split('｜')] for line in filter(lambda line: '｜' in line, map(str.strip, lines)))]


def collision_rules():
    # 對撞規則原文裡講找角色的子 AI、講角色的子 AI 的那兩條，照抄；規則改了就跟著改
    rule = read_rule(HERE.parent / TEXT['rules_dir'] / TEXT['collision_rule'])
    heads = tuple('* ' + head for head in TEXT['rule_heads'])
    return '\n'.join(filter(lambda line: line.startswith(heads), rule.splitlines()))


def typed_by_user(entry):
    # 對話紀錄裡使用者打的那一筆：不是系統插進去的（isMeta，例：hook 擋下時的回饋），不是壓縮對話的摘要
    return all([entry.get('type') == 'user', not entry.get('isMeta'), not entry.get('isCompactSummary')])


def words_of(entry):
    # 一筆使用者紀錄裡他自己打的字：內容是字串就是那段字，是清單就取文字那幾塊（工具結果不算），再拿掉系統塞進來的標籤區塊
    content = as_dict(entry.get('message')).get('content')
    texts = {True: lambda: [str(content)],
             False: lambda: [str(block.get('text', '')) for block in filter(lambda block: block.get('type') == 'text', dicts(as_list(content)))]}[isinstance(content, str)]()
    return own_words('\n\n'.join(texts))


def all_sentences(event):
    # 使用者在這段對話打的每一句，從舊到新
    lines = read_text(event.get('transcript_path', '')).splitlines()
    return list(filter(None, map(words_of, filter(typed_by_user, map(parse_line, lines)))))


def bullets(items, empty):
    # 一樣一行「- 」；沒有就寫 empty
    return {True: '\n'.join('- ' + str(item) for item in items), False: empty}[bool(items)]


def shared_text(event, turn):
    # 撞回覆、撞 PLAN 都放的：使用者打的每一句、這句話之後改過的檔、每一條規則的路徑、對話用的風格、漏掉的角色紀錄、對撞規則裡給子 AI 的那兩條
    entries = entries_since(event, turn['iso'])
    used = any(block.get('name') in CHANGE_TOOLS for entry in entries for block in blocks_of(entry))
    files = {True: lambda: newer_files(str(event.get('cwd', '')), turn['time']), False: list}[used]()[:TEXT['list_limit']]
    sentences = TEXT['sentence_sep'].join(all_sentences(event))
    talking = list(filter(lambda folder: (folder / TEXT['style_conversation_mark']).exists(), style_folders()))
    return fill(TEXT['shared'], sentences={True: sentences, False: TEXT['no_sentences']}[bool(sentences)], files=bullets(files, TEXT['no_files']),
                rule_paths=bullets(rule_files(), TEXT['no_files']), styles=bullets(talking, TEXT['no_style']), roles=ROLES, rules=collision_rules())


def material_text(event, turn, draft):
    # 撞回覆的材料：東西本身是父 AI 這次的草稿，目的是回應使用者這一句話，用的人是使用者
    return fill(TEXT['material'], reply=draft, prompt=turn['prompt'], shared=shared_text(event, turn))


def plan_material_text(event, turn, plan):
    # 撞 PLAN 的材料：東西本身是 PLAN 的路徑（子 AI 自己讀全文），目的是 PLAN 裡每一段寫的目的，用的人由子 AI 讀 PLAN 自己找
    return fill(TEXT['plan_material'], plan=plan, prompt=turn['prompt'], shared=shared_text(event, turn))


def collide_rows(binary, material, rows):
    # 每個角色開一個角色的子 AI，全部同時開，照順序交回
    prompt = lambda row: TEXT['role_prompt'].replace('{{name}}', row[0]).replace('{{goal}}', row[1]).replace('{{material}}', str(material))
    with ThreadPoolExecutor(max(1, len(rows))) as pool:
        return list(pool.map(lambda row: ask(binary, TEXT['role_prompt_file'], prompt(row)), rows))


def collide(material):
    # 照對撞規則的順序撞：找角色、列出角色就再找一次漏掉的、兩次的角色去掉重複後每個角色一個子 AI 同時撞；交回找角色的字和每個角色交回的字
    binary = running_claude()
    first = ask(binary, TEXT['finder_prompt_file'], str(material))
    listed = role_rows(first)
    second_prompt = TEXT['second_prompt'].replace('{{material}}', str(material)).replace('{{listed}}', '\n'.join('｜'.join(row) for row in listed))
    second = {True: lambda: ask(binary, TEXT['finder_prompt_file'], second_prompt), False: lambda: ''}[bool(listed)]()
    named = {}
    [named.setdefault(row[0], row) for row in listed + role_rows(second)]
    rows = list(named.values())
    return list(filter(None, [first, second])), rows, collide_rows(binary, material, rows)


def report(path, head, finders, rows, said):
    # 撞的結果（開頭的說明、找角色的子 AI 交回的、每個角色交回的，標出是哪個角色）寫進結果檔，交給父 AI 的只說去讀它；
    # 子 AI 交回的字由 hook 直接塞給父 AI，Sonnet 5.5 的安全機制會當成套取推理擋下回覆，用 Read 讀進來的不會；
    # 有子 AI 沒交回，用給使用者看的訊息直接告訴使用者哪幾個沒撞成、原因，不經過父 AI
    answers = ''.join(fill(TEXT['role_answer'], name=row[0], answer=text) for row, text in zip(rows, said))
    write_result(path, head + fill(TEXT['finder_answer'], answer='\n\n'.join(finders)) + answers)
    labeled = [(TEXT['finder_label'], text) for text in finders] + [(row[0], text) for row, text in zip(rows, said)]
    failed = list(filter(lambda pair: pair[1].startswith(TEXT['no_answer_head']), labeled))
    reasons = '\n'.join(fill(TEXT['failed_line'], name=name, reason=text[len(TEXT['no_answer_head']):]) for name, text in failed)
    notice = {True: {'systemMessage': fill(TEXT['failed_notice'], count=len(failed), reasons=reasons)}, False: {}}[bool(failed)]
    return dict(told('PostToolUse', fill(TEXT['result_ready'], result=path)), **notice)


def fresh_turn():
    # 沒記到使用者這一句話時，從現在算起
    return {'prompt': '', 'time': time.time(), 'iso': now_iso(), 'collided': False, 'draft': ''}


def collide_draft(event, path):
    # 父 AI 寫好草稿：拿草稿寫材料、撞、刪掉草稿，記下撞過的這一份，把撞的結果交給父 AI；不貼回草稿，父 AI 自己寫的、看得到
    session = str(event.get('session_id', ''))
    turn = dict(fresh_turn(), **load_turn(session))
    draft = read_text(path)
    material = MATERIALS / (session + '.md')
    write_material(material, material_text(event, turn, draft))
    finders, rows, said = collide(material)
    remove(path)
    save_turn(session, dict(turn, collided=True, draft=draft.strip()))
    return report(RESULTS / (session + '.md'), TEXT['draft_done'], finders, rows, said)


def key_of(path):
    # 比對路徑用的寫法：正斜線、小寫
    return str(path).replace('\\', '/').lower()


def is_plan(path):
    # 叫 PLAN.md 的檔（檔名不分大小寫，不管在哪個資料夾）；wei 自己放資料的資料夾不算
    return all([key_of(path).rsplit('/', 1)[-1] == TEXT['plan_file'].lower(), not under(path, DATA)])


def collide_plan(event, path):
    # 父 AI 存好一份 PLAN：拿 PLAN 的路徑寫材料、撞，記下撞的時候 PLAN 的內容，把撞的結果交給父 AI；
    # 每一份 PLAN 的材料、結果各用自己的檔，不跟草稿的、別份 PLAN 的互相蓋掉；不算這一句話的回覆撞過
    session = str(event.get('session_id', ''))
    turn = dict(fresh_turn(), **load_turn(session))
    name = session + TEXT['plan_tag'] + hashlib.sha1(key_of(path).encode('utf-8')).hexdigest()[:12] + '.md'
    seen = digest(path)
    material = MATERIALS / name
    write_material(material, plan_material_text(event, turn, path))
    finders, rows, said = collide(material)
    save_plan_record(session, {**plan_record(session), key_of(path): [path, seen]})
    return report(RESULTS / name, fill(TEXT['plan_done'], plan=path), finders, rows, said)


def collide_one(binary, material, row):
    # 補撞一個漏掉的角色：不開找角色的子 AI，只開這一個角色
    return [TEXT['single_role']], [row], collide_rows(binary, material, [row])


def collide_run(event, path):
    # 使用者打 /wei:run：父 AI 整理的材料加上對撞規則那兩條，撞完刪掉，把結果交給父 AI；
    # 第一行是「角色：<角色>｜<要做成的事>」時只補撞這一個角色；不算這一句話的回覆撞過
    session = str(event.get('session_id', ''))
    lines = read_text(path).splitlines()
    head = (lines + [''])[0]
    single = head.startswith(TEXT['single_role_head'])
    row = ([cell.strip() for cell in head[len(TEXT['single_role_head']):].split('｜')] + [''])[:2]
    body = '\n'.join(lines[int(single):])
    material = MATERIALS / (session + '.md')
    write_material(material, fill(TEXT['run_material'], material=body, roles=ROLES, rules=collision_rules()))
    finders, rows, said = {True: lambda: collide_one(running_claude(), material, row), False: lambda: collide(material)}[single]()
    remove(path)
    return report(RESULTS / (session + '.md'), TEXT['run_done'], finders, rows, said)


def under(path, folder):
    # path 在 folder 底下嗎：斜線方向、大小寫都不管
    return str(path).replace('\\', '/').lower().startswith(folder.as_posix().lower().rstrip('/') + '/')


def target_of(event):
    # 這個工具寫的檔
    tool_input = as_dict(event.get('tool_input'))
    return str(tool_input.get('file_path', tool_input.get('notebook_path', '')))


def block(reason):
    return {'decision': 'block', 'reason': reason}


def text_after_last_tool(entries):
    # 對話紀錄裡父 AI 最後一次用工具之後打的字（沒用工具就是整段）
    blocks = [block for entry in filter(lambda entry: entry.get('type') == 'assistant', entries) for block in blocks_of(entry)]
    start = functools.reduce(lambda found, pair: {True: pair[0] + 1, False: found}[pair[1].get('type') == 'tool_use'], enumerate(blocks), 0)
    return '\n\n'.join(str(block.get('text', '')) for block in filter(lambda block: block.get('type') == 'text', blocks[start:]))


def final_text(event, turn):
    # 打在對話框的定稿：Claude Code 交給結束事件的最後一段字；沒給就從對話紀錄取；去掉前後的空白
    given = event.get('last_assistant_message')
    return str({True: lambda: given, False: lambda: text_after_last_tool(entries_since(event, turn['iso']))}[isinstance(given, str)]()).strip()


def stopped(event):
    # 父 AI 要結束回覆：打在對話框的定稿要是最後一次撞過的草稿；這一句話還沒撞過草稿、或對不上，就擋下，擋到對得上為止；
    # 沒記到使用者這一句話就不擋，因為沒有東西可以比
    session = str(event.get('session_id', ''))
    turn = load_turn(session)
    draft = str(DRAFTS / (session + '.md'))
    rows = [(lambda: not turn, dict),
            (lambda: not turn['collided'], lambda: block(fill(TEXT['stop_draft'], draft=draft))),
            (lambda: final_text(event, turn) != turn['draft'], lambda: block(fill(TEXT['stop_mismatch'], draft=draft))),
            (lambda: True, dict)]
    return next(filter(lambda row: row[0](), rows))[1]()


def changed_plans(cwd, since, record):
    # 這一句話之後 cwd 底下改過的每一份 PLAN：找得到的檔（最多看 walk_limit 個），加上撞過、之後又改過的（大資料夾也找得到）；同一份只算一次
    walked = filter(is_plan, newer_files(cwd, since))
    saved = filter(lambda path: all([under(path, pathlib.Path(cwd)), mtime(path) > since]), (value[0] for value in record.values()))
    named = {}
    [named.setdefault(key_of(path), path) for path in itertools.chain(walked, saved)]
    return list(named.values())


def plan_first(event):
    # 父 AI 或子代理要用 Write、Edit 改對話資料夾底下 PLAN.md 以外的檔：這一句話之後沒有一份 PLAN.md 改過，擋下，叫它先寫 PLAN；
    # 改過的 PLAN 現在的內容沒撞過（例：用終端機改的），擋下，叫它用 Write 存一次
    target = target_of(event)
    cwd = str(event.get('cwd', ''))
    session = str(event.get('session_id', ''))
    turn = load_turn(session)
    asked = all([event.get('tool_name') in WRITE_TOOLS, bool(cwd), under(target, pathlib.Path(cwd)), not under(target, DATA), not is_plan(target), 'time' in turn])
    def checked():
        record = plan_record(session)
        changed = changed_plans(cwd, turn['time'], record)
        unsaved = list(filter(lambda path: digest(path) != record.get(key_of(path), ['', None])[1], changed))
        rows = [(not changed, lambda: deny(TEXT['plan_first_denied'])),
                (bool(unsaved), lambda: deny(fill(TEXT['plan_unsaved'], plans=bullets(unsaved, '')))),
                (True, dict)]
        return next(filter(lambda row: row[0], rows))[1]()
    return {True: checked, False: dict}[asked]()


def own_file(event):
    # 父 AI 用 Write、Edit 寫 wei 要它寫的檔（草稿、/wei:run 的材料、漏掉的角色紀錄），或用 Read 讀 wei 要它讀的檔（撞的結果、風格）
    target = target_of(event)
    tool = event.get('tool_name')
    writes = all([tool in WRITE_TOOLS, any([under(target, DRAFTS), under(target, RUNS), target.replace('\\', '/').lower() == ROLES.as_posix().lower()])])
    reads = all([tool == 'Read', any([under(target, RESULTS), under(target, STYLE)])])
    return all(['agent_id' not in event, any([writes, reads])])


def guard(event):
    # 碰到風格資料夾、又不是使用者打 `/wei:style` 的時候，擋下這個工具；子代理存 PLAN.md 擋下（PLAN 只由父 AI 寫）；
    # 寫 wei 要它寫的檔，直接放行、不跳權限詢問；不然看有沒有先寫 PLAN
    block_style = all([event.get('tool_name') in CHANGE_TOOLS, touches_style(event), not style_allowed(event)])
    agent_plan = all(['agent_id' in event, event.get('tool_name') in WRITE_TOOLS, is_plan(target_of(event))])
    allowed = {'hookSpecificOutput': {'hookEventName': 'PreToolUse', 'permissionDecision': 'allow'}}
    rows = [(block_style, lambda: deny(TEXT['style_denied'])),
            (agent_plan, lambda: deny(TEXT['plan_by_agent'])),
            (own_file(event), lambda: allowed),
            (True, lambda: plan_first(event))]
    return next(filter(lambda row: row[0], rows))[1]()


# 這一個 hook 交第幾份：hooks.json 開對話時開好幾個 hook，各帶一個數字；沒帶的是第 0 份
PART = int((sys.argv[1:] + ['0'])[0])


def session_start(event):
    clean_old()
    make_data()
    # 一覽頁只由第 0 份的 hook 重新產生一次，其他幾份不重複寫
    {0: refresh_style_page}.get(PART, dict)()
    mine = (parts(rule_texts(), str(event.get('session_id', ''))) + [''] * (PART + 1))[PART]
    return {True: lambda: told('SessionStart', mine), False: dict}[bool(mine)]()


def typed_sentence(event):
    # 使用者自己打了一句話：記下是不是 `/wei:style`；記下這句話和時間，這一句話還沒撞過草稿
    record_style_turn(event)
    session = str(event.get('session_id', ''))
    turn = dict(fresh_turn(), prompt=own_words(event.get('prompt', '')))
    save_turn(session, turn)
    # 記下的時間改用這個檔剛寫好的修改時間：之後拿來比的是別的檔的修改時間，作業系統記檔案時間的時鐘比 time.time() 粗，
    # 用 time.time() 比，剛改的檔可能被當成比這句話舊。寫不進去（修改時間是 0）就照原本的時間
    written = mtime(TURNS / (session + '.json'))
    save_turn(session, dict(turn, time={0.0: turn['time']}.get(written, written)))
    return {}


def session_end(event):
    forget(str(event.get('session_id', '')))
    return {}


NOT_TYPED = [re.compile(pattern, re.S) for pattern in TEXT['not_typed_patterns']]


def own_words(prompt):
    # 使用者自己打的字：拿掉系統塞進來的標籤區塊（例：子 AI 做完的 <task-notification>）、註解、引用的行
    return functools.reduce(lambda text, pattern: pattern.sub('', text), NOT_TYPED, str(prompt)).strip()


def prompt_sent(event):
    # 只有使用者自己打了字，才算送出新的一句話；子 AI 做完時 Claude Code 送進來的通知也會觸發這個事件，那不算
    return {True: typed_sentence, False: nothing}[bool(own_words(event.get('prompt', '')))](event)


def after_tool(event):
    # 工具做完：碰到風格資料夾就重新產生一覽頁；用 Write 寫好草稿就撞草稿，寫好 /wei:run 的材料就撞材料，用 Write、Edit 存好 PLAN.md 就撞那一份 PLAN
    {True: refresh_style_page, False: dict}[touches_style(event)]()
    target = target_of(event)
    rows = [(all([event.get('tool_name') == 'Write', under(target, DRAFTS)]), collide_draft),
            (all([event.get('tool_name') == 'Write', under(target, RUNS)]), collide_run),
            (all([event.get('tool_name') in PLAN_TOOLS, is_plan(target)]), collide_plan),
            (True, lambda event, target: {})]
    return next(filter(lambda row: row[0], rows))[1](event, target)


# 判斷：哪一種事件 → 哪一個處理。表上沒有的一律什麼都不給
EVENTS = {
    'SessionStart': session_start,
    'UserPromptSubmit': prompt_sent,
    'SessionEnd': session_end,
    'PreToolUse': guard,
    'PostToolUse': after_tool,
    'Stop': stopped,
}


def handle(event):
    # 子 AI 裡的事件（帶 agent_id）只處理 PreToolUse：風格門禁、先寫 PLAN 對子 AI 也要擋，其他是給父 AI 的
    chosen = EVENTS.get(event.get('hook_event_name', ''), nothing)
    return {True: chosen, False: nothing}[any(['agent_id' not in event, event.get('hook_event_name') == 'PreToolUse'])](event)


# 輸入照 UTF-8 讀（Windows 的預設編碼不是 UTF-8）；輸出用 ASCII 跳脫，任何系統的編碼都寫得出去
print(json.dumps(handle(read_event(sys.stdin.buffer.read().decode('utf-8', 'replace')))))
