# wei 的 hook：開對話時把 rules/ 底下每一條規則的原文交給父 AI（主對話的 Claude），並清掉舊版留下的東西。
# 交出去的每一樣東西（回覆、PLAN）都先由父 AI 自己照對撞規則撞過（wei 不開子 AI，太耗額度）：
# 父 AI 每次要回覆，先用 Write 把要回的字寫進草稿檔；寫好時（PostToolUse）程式拿草稿寫材料檔、刪掉草稿、記下這一句話撞過了，提醒父 AI 讀材料自己撞。
# 父 AI 要結束回覆（Stop）時，這一句話還沒存過草稿就擋下；照撞的結果改好的定稿不再撞第二次。
# 父 AI 存好 PLAN.md，程式就寫那一份的材料（附上這一句話改之前的 PLAN），提醒父 AI 自己撞；這一句話還沒寫 PLAN，就不讓 AI 改對話資料夾底下的檔。
# 文本風格：只有使用者打 `/wei:style` 的那一句（和它的下一句，讓他可以直接在對話裡回答存進哪個風格）才能寫入、刪除風格資料夾；
# 其他時候 Claude 和子 AI 碰到風格資料夾的寫入、刪除，程式擋下；風格資料夾有變動就重新產生一覽頁 styles.html。
# 資料庫：wei 自帶的 PostgreSQL 加 pgvector（runtime/postgres/<平台名>/），資料放在 Claude Code 給 wei 的資料夾；用到時才建、才開（database()），
# 只開本機的 socket、不開網路埠；每段對話開始時記一筆，最後一段對話關掉時關掉資料庫。
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。外部依賴（輸入的 JSON、檔案、PG 的程式）只在「邊界」那一段處理。
import contextlib, functools, html, itertools, json, os, pathlib, re, shutil, subprocess, sys, time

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
PLANS = DATA / TEXT['plans_dir']
SESSIONS = DATA / TEXT['sessions_dir']
DATABASE = DATA / TEXT['database_dir']
CPUS = {'x86_64': 'x64', 'amd64': 'x64', 'aarch64': 'arm64', 'arm64': 'arm64'}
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
    # 這段對話最近一句使用者的話：{prompt: 打的字, time: 送出的時間（秒）, iso: 同一刻的 UTC 時間字, collided: 這句話之後有沒有撞過草稿}
    # <remarks>外部依賴缺陷：檔案不在、讀不到時丟 OSError；內容壞掉時丟 ValueError、TypeError、KeyError；都當成還沒記過；
    # 0.4.0 記的沒有 collided，當成還沒撞過</remarks>
    with contextlib.suppress(OSError, ValueError, TypeError, KeyError):
        turn = dict(json.loads((TURNS / (session + '.json')).read_text(encoding='utf-8')))
        return {'prompt': str(turn['prompt']), 'time': float(turn['time']), 'iso': str(turn['iso']),
                'collided': bool(turn.get('collided', False))}
    return {}


def save_turn(session, turn):
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話，結束回覆時照「沒記到這一句話」不擋</remarks>
    with contextlib.suppress(OSError):
        TURNS.mkdir(parents=True, exist_ok=True)
        (TURNS / (session + '.json')).write_text(json.dumps(turn, ensure_ascii=False), encoding='utf-8')


def plan_record(session):
    # 這段對話每一份撞過的 PLAN：{PLAN 的路徑（小寫、正斜線）: [存的時候的路徑]}；0.6.0 記的後面多一格內容的 sha256，用不到，不讀
    # <remarks>外部依賴缺陷：檔案不在、讀不到時丟 OSError；內容壞掉時丟 ValueError、TypeError、AttributeError、IndexError；都當成還沒撞過任何 PLAN，改檔照樣擋</remarks>
    with contextlib.suppress(OSError, ValueError, TypeError, AttributeError, IndexError):
        return {str(key): [str(value[0])] for key, value in dict(json.loads((PLANS / (session + '.json')).read_text(encoding='utf-8'))).items()}
    return {}


def save_plan_record(session, record):
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話，改檔時照「PLAN 沒撞過」擋，不會多放行</remarks>
    with contextlib.suppress(OSError):
        PLANS.mkdir(parents=True, exist_ok=True)
        (PLANS / (session + '.json')).write_text(json.dumps(record, ensure_ascii=False), encoding='utf-8')


def write_material(path, text):
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話，父 AI 用 Read 讀會看到沒有這個檔，照對撞規則用它手上的草稿、PLAN 自己撞</remarks>
    with contextlib.suppress(OSError):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf-8')


def forget(session):
    # 對話結束：這段對話記下的那一句話、撞過的 PLAN、材料檔（連同每一份 PLAN 的、改之前的 PLAN）、沒撞到的草稿都不用了；刪不掉的留著也只是佔一點空間，下次同一段對話會蓋掉
    [remove(folder / (session + suffix)) for folder, suffix in ((TURNS, '.json'), (PLANS, '.json'), (MATERIALS, '.md'), (DRAFTS, '.md'))]
    [remove(path) for folder in (MATERIALS, PLANS) for path in folder.glob(session + TEXT['plan_tag'] + '*.md')]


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


def run_program(args, seconds):
    # 跑 PG 的一支程式、等它做完：(結束碼, 印出的結果, 印出的錯誤和提示)；Windows 上不跳出黑色視窗
    # <remarks>外部依賴缺陷：程式不在、不能執行時丟 OSError；超過時限丟 subprocess.TimeoutExpired；都當成失敗，結束碼 -1</remarks>
    with contextlib.suppress(OSError, subprocess.SubprocessError):
        done = subprocess.run(args, stdin=subprocess.DEVNULL, capture_output=True, timeout=seconds, creationflags=QUIET)
        return done.returncode, done.stdout.decode('utf-8', 'replace').strip(), done.stderr.decode('utf-8', 'replace').strip()
    return -1, '', ''


def spawn(args, flags):
    # 開 pg_ctl start（它開出一直跑的伺服器）：不接這裡的輸入輸出，接了的話伺服器會一直佔著，叫 hook 的 Claude Code 就一直等；
    # 自己一個工作階段（Windows 是脫離 Claude Code 的工作群組），hook 結束時不會被一起關掉
    # <remarks>外部依賴缺陷：程式不在時丟 OSError；Windows 上 Claude Code 不讓子程序脫離它的工作群組時也丟 OSError，換下一組旗標再開</remarks>
    with contextlib.suppress(OSError):
        return subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=flags, start_new_session=True)
    return None


def wait(process, seconds):
    # <remarks>外部依賴缺陷：超過時限丟 subprocess.TimeoutExpired；當成沒開好，結束碼 -1</remarks>
    with contextlib.suppress(subprocess.SubprocessError):
        return process.wait(seconds)
    return -1


def write_settings(folder):
    # 新建的資料庫加上 wei 的設定，交回寫好了沒
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；沒寫上的話伺服器照預設會開網路埠，所以當成沒建好</remarks>
    with contextlib.suppress(OSError):
        with open(folder / 'postgresql.conf', 'a', encoding='utf-8') as conf:
            conf.write('\n' + fill('\n'.join(TEXT['database_settings']), folder=DATABASE.as_posix().replace("'", "''")) + '\n')
        return True
    return False


def rename(source, target):
    # <remarks>外部依賴缺陷：目標已經在（別段對話同時建好了）、沒權限時丟 OSError；用已經在的那一份</remarks>
    with contextlib.suppress(OSError):
        source.rename(target)


def join_session(session):
    # 記下這段對話開著
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；沒記到的話，別段對話關掉時可能先把資料庫關了，這段對話下次要用時再開</remarks>
    with contextlib.suppress(OSError):
        SESSIONS.mkdir(parents=True, exist_ok=True)
        (SESSIONS / session).touch()


def open_sessions():
    # 還開著的每一段對話
    # <remarks>外部依賴缺陷：資料夾不在、讀不到時丟 OSError；當成沒有開著的對話</remarks>
    with contextlib.suppress(OSError):
        return list(SESSIONS.iterdir())
    return []


def rule_files():
    # 外掛裡 rules/ 底下的每一條規則，一條一個檔，照檔名排（規則之間不分先後，排序只是讓每次交出去的一樣）
    return sorted((HERE.parent / TEXT['rules_dir']).glob('*.md'))


def rule_texts():
    # 每一條規則的原文；不另外抄一份
    return [read_rule(path) for path in rule_files()]


def clean_old():
    # stress 留下的（家目錄的 .stress-runs/、Claude Code 給 stress 放資料的那幾個資料夾）都是舊流程的資料，wei 用不到，清掉；
    # wei 0.3.0 在自己資料夾留下的檔（reminded.json）0.4.0 起用不到，也刪掉；/wei:run 拿掉後，放它材料的資料夾（runs）也刪掉；
    # 只清這幾個名字，別的外掛的資料不碰；沒有就不做事，所以每次開對話都可以重做。rmtree 加 ignore_errors 不丟例外
    homes = [pathlib.Path.home() / name for name in TEXT['old_homes']]
    data = [DATA.parent / name for name in TEXT['old_data']]
    [shutil.rmtree(path, ignore_errors=True) for path in homes + data]
    [remove(DATA / name) for name in TEXT['old_files']]
    [shutil.rmtree(DATA / name, ignore_errors=True) for name in TEXT['old_dirs']]


# ---- 資料庫 ----

def unix_platform():
    # macOS、Linux 是哪個平台：跟 runtime/python 選 Python 的判斷一樣
    machine = os.uname().machine
    cpu = CPUS.get(machine.lower(), machine)
    libc = {True: 'musl', False: 'glibc'}[any(pathlib.Path('/lib').glob('ld-musl-*'))]
    return {'darwin': 'mac-' + cpu}.get(sys.platform, 'linux-' + libc + '-' + cpu)


# 這台的平台名（照 tools/runtime/runtime.json）和 wei 帶的那一份 PostgreSQL
PLATFORM = {'win32': lambda: 'windows-x64'}.get(sys.platform, unix_platform)()
POSTGRES = HERE.parent / 'runtime' / 'postgres' / PLATFORM
# Windows：跑一般的程式不跳出視窗（CREATE_NO_WINDOW）；開伺服器先試脫離工作群組（DETACHED_PROCESS、CREATE_NEW_PROCESS_GROUP、
# CREATE_BREAKAWAY_FROM_JOB），Claude Code 不准就不脫離再開一次；其他系統不帶旗標
QUIET = {'win32': 0x08000000}.get(sys.platform, 0)
START_FLAGS = {'win32': [0x01000208, 0x00000208]}.get(sys.platform, [0])


def program(name):
    return str(POSTGRES / 'bin' / (name + {'win32': '.exe'}.get(sys.platform, '')))


def create_database():
    # 第一次用：在旁邊的暫存資料夾建好、加上設定，再改名成資料庫資料夾；建到一半當掉的不會被當成建好，兩段對話同時建也只有一份改名成功
    temp = DATABASE.with_name(DATABASE.name + '-' + str(os.getpid()))
    shutil.rmtree(temp, ignore_errors=True)
    code = run_program([program('initdb'), '-D', str(temp), '-U', 'wei', '-A', 'trust', '-E', 'UTF8', '--no-locale', '--no-instructions'], 120)[0]
    written = {0: lambda: write_settings(temp)}.get(code, lambda: False)()
    {True: lambda: rename(temp, DATABASE), False: dict}[written]()
    shutil.rmtree(temp, ignore_errors=True)


def running():
    return run_program([program('pg_ctl'), 'status', '-D', str(DATABASE)], 10)[0] == 0


def start_database():
    # pg_ctl 等伺服器開好才結束（-w），最多等 60 秒
    args = [program('pg_ctl'), 'start', '-D', str(DATABASE), '-l', str(DATABASE / TEXT['database_log']), '-w', '-t', '60']
    process = next(filter(None, (spawn(args, flags) for flags in START_FLAGS)), None)
    {True: lambda: wait(process, 70), False: dict}[process is not None]()


def database():
    # 要用資料庫時叫這支：還沒建就建、沒開就開；交回開好了沒
    {False: create_database}.get((DATABASE / 'PG_VERSION').exists(), dict)()
    {False: start_database}.get(running(), dict)()
    return running()


def query(*statements):
    # 在 wei 的資料庫跑 SQL，一句一個 -c，有一句錯就停：(結束碼, 查出的結果, 錯誤和提示)；從資料夾裡的 socket 連，不經過網路
    args = [program('psql'), '-X', '-A', '-t', '-q', '-v', 'ON_ERROR_STOP=1', '-h', DATABASE.as_posix(), '-U', 'wei', '-d', 'postgres']
    return run_program(args + [part for statement in statements for part in ('-c', statement)], 60)


def stop_database():
    {True: lambda: run_program([program('pg_ctl'), 'stop', '-D', str(DATABASE), '-m', 'fast', '-w', '-t', '20'], 25), False: dict}[running()]()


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
    core = (TEXT['core'].replace('{{draft}}', str(DRAFTS / (session + '.md')))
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
    # 撞回覆、撞 PLAN 都放的：使用者打的每一句、這句話之後改過的檔、每一條規則的路徑、對話用的風格、漏掉的角色紀錄
    entries = entries_since(event, turn['iso'])
    used = any(block.get('name') in CHANGE_TOOLS for entry in entries for block in blocks_of(entry))
    files = {True: lambda: newer_files(str(event.get('cwd', '')), turn['time']), False: list}[used]()[:TEXT['list_limit']]
    sentences = TEXT['sentence_sep'].join(all_sentences(event))
    talking = list(filter(lambda folder: (folder / TEXT['style_conversation_mark']).exists(), style_folders()))
    return fill(TEXT['shared'], sentences={True: sentences, False: TEXT['no_sentences']}[bool(sentences)], files=bullets(files, TEXT['no_files']),
                rule_paths=bullets(rule_files(), TEXT['no_files']), styles=bullets(talking, TEXT['no_style']), roles=ROLES)


def material_text(event, turn, draft):
    # 撞回覆的材料：東西本身是父 AI 這次的草稿，目的是回應使用者這一句話，用的人是使用者
    return fill(TEXT['material'], reply=draft, prompt=turn['prompt'], shared=shared_text(event, turn))


def plan_material_text(event, turn, plan, before):
    # 撞 PLAN 的材料：東西本身是 PLAN 的路徑（父 AI 自己讀全文），目的是 PLAN 裡每一段寫的目的，用的人由父 AI 讀 PLAN 自己找；
    # 附上這一句話改之前的 PLAN（這一句話才新建的就沒有）
    earlier = {True: lambda: fill(TEXT['plan_before'], before=before), False: lambda: TEXT['no_before']}[bool(read_text(before).strip())]()
    return fill(TEXT['plan_material'], plan=plan, before=earlier, prompt=turn['prompt'], shared=shared_text(event, turn))


def fresh_turn():
    # 沒記到使用者這一句話時，從現在算起
    return {'prompt': '', 'time': time.time(), 'iso': now_iso(), 'collided': False}


def collide_draft(event, path):
    # 父 AI 寫好草稿：拿草稿寫材料、刪掉草稿，記下這一句話撞過了，提醒父 AI 讀材料自己撞；不開子 AI（太耗額度），不貼回草稿，父 AI 自己寫的、看得到
    session = str(event.get('session_id', ''))
    turn = dict(fresh_turn(), **load_turn(session))
    draft = read_text(path)
    material = MATERIALS / (session + '.md')
    write_material(material, material_text(event, turn, draft))
    remove(path)
    save_turn(session, dict(turn, collided=True))
    return told('PostToolUse', fill(TEXT['draft_done'], material=material))


def key_of(path):
    # 比對路徑用的寫法：正斜線、小寫
    return str(path).replace('\\', '/').lower()


def is_plan(path):
    # 叫 PLAN.md 的檔（檔名不分大小寫，不管在哪個資料夾）；wei 自己放資料的資料夾不算
    return all([key_of(path).rsplit('/', 1)[-1] == TEXT['plan_file'].lower(), not under(path, DATA)])


def short_hash(text):
    # 一段字的 64 位元 FNV-1a 雜湊，寫成 16 個十六進位字；自己算，不用 hashlib（自帶的 Python 只放 wei 用到的模組，換版前裝的那份沒有它）
    return '%016x' % functools.reduce(lambda value, byte: ((value ^ byte) * 0x100000001b3) & 0xFFFFFFFFFFFFFFFF, text.encode('utf-8'), 0xcbf29ce484222325)


def plan_name(session, path):
    # 一份 PLAN 在這段對話用的檔名：材料、結果、改之前的 PLAN 各用自己的檔，不跟草稿的、別份 PLAN 的互相蓋掉
    return session + TEXT['plan_tag'] + short_hash(key_of(path)) + '.md'


def keep_before(event):
    # 父 AI 要用 Write、Edit 改一份 PLAN：這一句話之後第一次改它時，先把現在的內容留下來，撞的時候當改之前的 PLAN；
    # 同一句話之後再改，留的還是第一次改之前的；還沒有這份 PLAN（要新建）就留空的
    target = target_of(event)
    session = str(event.get('session_id', ''))
    before = PLANS / plan_name(session, target)
    stale = any([not before.exists(), mtime(before) < load_turn(session).get('time', 0.0)])
    asked = all([event.get('tool_name') in PLAN_TOOLS, is_plan(target), stale])
    {True: lambda: write_material(before, read_text(target)), False: dict}[asked]()


def collide_plan(event, path):
    # 父 AI 存好一份 PLAN：拿 PLAN 的路徑和改之前的 PLAN 寫材料，記下撞過這份 PLAN，提醒父 AI 讀材料自己撞；不算這一句話的回覆撞過
    session = str(event.get('session_id', ''))
    turn = dict(fresh_turn(), **load_turn(session))
    name = plan_name(session, path)
    material = MATERIALS / name
    write_material(material, plan_material_text(event, turn, path, PLANS / name))
    save_plan_record(session, {**plan_record(session), key_of(path): [path]})
    return told('PostToolUse', fill(TEXT['plan_done'], plan=path, material=material))


def is_roles(path):
    # 漏掉的角色紀錄檔：斜線方向、大小寫都不管
    return key_of(path) == key_of(ROLES)


def under(path, folder):
    # path 在 folder 底下嗎：斜線方向、大小寫都不管
    return str(path).replace('\\', '/').lower().startswith(folder.as_posix().lower().rstrip('/') + '/')


def target_of(event):
    # 這個工具寫的檔
    tool_input = as_dict(event.get('tool_input'))
    return str(tool_input.get('file_path', tool_input.get('notebook_path', '')))


def block(reason):
    return {'decision': 'block', 'reason': reason}


def stopped(event):
    # 父 AI 要結束回覆：這一句話還沒撞過草稿就擋下，叫它先存草稿；撞過了就放行，照撞的結果改好的定稿不再撞第二次；
    # 沒記到使用者這一句話就不擋
    session = str(event.get('session_id', ''))
    turn = load_turn(session)
    draft = str(DRAFTS / (session + '.md'))
    rows = [(lambda: not turn, dict),
            (lambda: not turn['collided'], lambda: block(fill(TEXT['stop_draft'], draft=draft))),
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
    # 父 AI 或子代理要用 Write、Edit 改對話資料夾底下 PLAN.md 以外的檔：這一句話之後沒有一份 PLAN.md 改過，擋下，叫它先寫 PLAN
    target = target_of(event)
    cwd = str(event.get('cwd', ''))
    session = str(event.get('session_id', ''))
    turn = load_turn(session)
    asked = all([event.get('tool_name') in WRITE_TOOLS, bool(cwd), under(target, pathlib.Path(cwd)), not under(target, DATA), not is_plan(target), 'time' in turn])
    def checked():
        changed = changed_plans(cwd, turn['time'], plan_record(session))
        return {True: lambda: deny(TEXT['plan_first_denied']), False: dict}[not changed]()
    return {True: checked, False: dict}[asked]()


def own_file(event):
    # 父 AI 用 Write、Edit 寫 wei 要它寫的檔（草稿、漏掉的角色紀錄），或用 Read 讀 wei 要它讀的檔（撞的材料、風格）
    target = target_of(event)
    tool = event.get('tool_name')
    writes = all([tool in WRITE_TOOLS, any([under(target, DRAFTS), is_roles(target)])])
    reads = all([tool == 'Read', any([under(target, MATERIALS), under(target, STYLE)])])
    return all(['agent_id' not in event, any([writes, reads])])


def guard(event):
    # 要改一份 PLAN 時先留下改之前的內容；碰到風格資料夾、又不是使用者打 `/wei:style` 的時候，擋下這個工具；
    # 寫 wei 要它寫的檔，直接放行、不跳權限詢問；不然看有沒有先寫 PLAN
    keep_before(event)
    block_style = all([event.get('tool_name') in CHANGE_TOOLS, touches_style(event), not style_allowed(event)])
    allowed = {'hookSpecificOutput': {'hookEventName': 'PreToolUse', 'permissionDecision': 'allow'}}
    rows = [(block_style, lambda: deny(TEXT['style_denied'])),
            (own_file(event), lambda: allowed),
            (True, lambda: plan_first(event))]
    return next(filter(lambda row: row[0], rows))[1]()


# 這一個 hook 交第幾份：hooks.json 開對話時開好幾個 hook，各帶一個數字；沒帶的是第 0 份
PART = int((sys.argv[1:] + ['0'])[0])


def session_start(event):
    clean_old()
    make_data()
    # 一覽頁只由第 0 份的 hook 重新產生一次、記下這段對話開著，其他幾份不重複做
    {0: refresh_style_page}.get(PART, dict)()
    {0: lambda: join_session(str(event.get('session_id', '')))}.get(PART, dict)()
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
    # 對話關掉：清掉這段對話的暫存；這是最後一段開著的對話，就關掉資料庫
    session = str(event.get('session_id', ''))
    forget(session)
    remove(SESSIONS / session)
    {0: stop_database}.get(len(open_sessions()), dict)()
    return {}


NOT_TYPED = [re.compile(pattern, re.S) for pattern in TEXT['not_typed_patterns']]


def own_words(prompt):
    # 使用者自己打的字：拿掉系統塞進來的標籤區塊（例：子 AI 做完的 <task-notification>）、註解、引用的行
    return functools.reduce(lambda text, pattern: pattern.sub('', text), NOT_TYPED, str(prompt)).strip()


def prompt_sent(event):
    # 只有使用者自己打了字，才算送出新的一句話；子 AI 做完時 Claude Code 送進來的通知也會觸發這個事件，那不算
    return {True: typed_sentence, False: nothing}[bool(own_words(event.get('prompt', '')))](event)


def after_tool(event):
    # 工具做完：碰到風格資料夾就重新產生一覽頁；用 Write 寫好草稿、用 Write、Edit 存好 PLAN.md，就寫好那一份的材料，提醒父 AI 自己撞
    {True: refresh_style_page, False: dict}[touches_style(event)]()
    target = target_of(event)
    rows = [(all([event.get('tool_name') == 'Write', under(target, DRAFTS)]), collide_draft),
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
