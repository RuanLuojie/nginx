# wei 的 hook：開對話時把 rules/ 底下每一條規則的原文交給父 AI（主對話的 Claude），並清掉舊版留下的東西。
# 交出去的每一樣東西（回覆、PLAN）都先由父 AI 自己撞過（wei 不開子 AI，太耗額度）：
# 父 AI 每次要回覆，先用 Write 把要回的字寫進草稿檔；寫好時（PostToolUse）程式拿草稿寫材料檔、刪掉草稿、記下這一句話撞過了，提醒父 AI 讀材料自己撞。
# 父 AI 要結束回覆（Stop）時，這一句話還沒存過草稿就擋下；照撞的結果改好的定稿不再撞第二次。
# 父 AI 存好 PLAN.md，程式就寫那一份的材料（附上這一句話改之前的 PLAN），提醒父 AI 自己撞；這段對話還沒讀過、寫過那個專案的 PLAN，就不讓 AI 改它的檔。
# 分成 public、private 兩格的專案（git repo 只建在 public）：PLAN 在 private 裡，排法跟 public 一樣；要把機密那邊的東西（PLAN、private 才有的格）寫進 public，擋下，告訴它放哪裡。
# private 不會推上去，所以由 wei 替它留版本紀錄：使用者每一句話開始前和關對話時留一版（private 自己一個沒有遠端的 git），裡面的刪和改才救得回來。
# 文本風格：只有使用者打 `/wei:style` 的那一句（和它的下一句，讓他可以直接在對話裡回答存進哪個風格）才能寫入、刪除風格資料夾；
# 其他時候 Claude 和子 AI 碰到風格資料夾的寫入、刪除，程式擋下；風格資料夾有變動就重新產生一覽頁 styles.html。
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。外部依賴（輸入的 JSON、檔案）只在「邊界」那一段處理。
import contextlib, functools, html, itertools, json, os, pathlib, re, shutil, sys, time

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
# 同一個市集的外掛各自在自己的資料資料夾記「這段對話有啟動」；同名外掛蓋掉其中一個時，它的 hook 不會跑、沒有這個紀錄，其他外掛就看得出來。
# 別的外掛有沒有這樣記、記在哪個資料夾，看它自己的 text/running.json；沒有這個檔的是還不會記的舊版，不判斷
RUN = json.loads((HERE.parent / 'text' / 'running.json').read_text(encoding='utf-8'))
RUNNING = DATA / RUN['dir']
CHECKED = DATA / RUN['checked']
# private 還沒留成版的紀錄：一個 private 一個檔，請背景留版時寫上，留成了拿掉
UNKEPT = DATA / TEXT['unkept_dir']
# 每一個 hook 開始時放一份、做完拿掉：留著的就是沒做完的（例：超過時間上限被停掉）
UNDONE = DATA / TEXT['undone_dir']
TELL = DATA / RUN['tell_dir']
# 每段對話的紀錄讀到哪裡、讀到的東西：下一次只讀新增的
HEARD = DATA / TEXT['heard_dir']
PLUGIN = HERE.parent
VERSION = json.loads((PLUGIN / '.claude-plugin' / 'plugin.json').read_text(encoding='utf-8'))['version']
MARKET = DATA.name.partition('-')[2]
CONFIG = DATA.parent.parent.parent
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
    # 這段對話每一份讀過、撞過的 PLAN：{PLAN 的路徑（小寫、正斜線）: [存的時候的路徑]}；0.6.0 記的後面多一格內容的 sha256，用不到，不讀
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
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話，父 AI 用 Read 讀會看到沒有這個檔，用它手上的草稿、PLAN 自己撞</remarks>
    with contextlib.suppress(OSError):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf-8')


def forget(session):
    # 對話結束：這段對話記下的那一句話、撞過的 PLAN、材料檔（連同每一份 PLAN 的、改之前的 PLAN）、沒撞到的草稿都不用了；刪不掉的留著也只是佔一點空間，下次同一段對話會蓋掉
    [remove(folder / (session + suffix)) for folder, suffix in ((TURNS, '.json'), (PLANS, '.json'), (MATERIALS, '.md'), (DRAFTS, '.md'), (HEARD, '.json'))]
    [remove(path) for folder in (MATERIALS, PLANS) for path in folder.glob(session + TEXT['plan_tag'] + '*.md')]


def mtime(path):
    # <remarks>外部依賴缺陷：檔案剛被刪、沒權限時丟 OSError；當成很久以前改的</remarks>
    with contextlib.suppress(OSError):
        return os.path.getmtime(path)
    return 0.0


def size_of(path):
    # <remarks>外部依賴缺陷：檔案不在、讀不到時丟 OSError；當成空的</remarks>
    with contextlib.suppress(OSError):
        return os.path.getsize(path)
    return 0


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


def read_object(path):
    # 一份 JSON 檔裡的物件
    # <remarks>外部依賴缺陷：沒有這個檔、讀不到時丟 OSError；不是 JSON、不是物件時丟 ValueError、TypeError；都當成空的</remarks>
    with contextlib.suppress(OSError, ValueError, TypeError):
        return dict(json.loads(path.read_text(encoding='utf-8')))
    return {}


def touch(path):
    # <remarks>外部依賴缺陷：沒有權限、磁碟滿時丟 OSError；記不進去的話，別的外掛會多提醒一次</remarks>
    with contextlib.suppress(OSError):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.touch()


def write_mark(path, text):
    # <remarks>外部依賴缺陷：沒有權限、磁碟滿時丟 OSError；記不進去的話，下一句話再交一次規則</remarks>
    with contextlib.suppress(OSError):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf-8')


def drop(path):
    # <remarks>外部依賴缺陷：刪不掉時丟 OSError；留著的紀錄過了 keep_days 天再清</remarks>
    with contextlib.suppress(OSError):
        path.unlink(missing_ok=True)


def files_in(folder):
    # <remarks>外部依賴缺陷：資料夾不存在、讀不到時丟 OSError；當成沒有東西</remarks>
    with contextlib.suppress(OSError):
        return list(folder.iterdir())
    return []


def git(folder, *words):
    # 在 folder 跑一個 git 指令，交回結束碼；git 留完一版會自己整理版本庫，讓它在這個指令裡整理完，不另外開一支留在資料夾裡；words 裡不能有空白（Windows 的 spawnv 不替參數加引號）
    # <remarks>外部依賴缺陷：沒裝 git 時 which 是 None，spawnv 丟 TypeError；資料夾不在、開不起來時丟 OSError；都當成沒做成，這一次就沒留到版本</remarks>
    with contextlib.suppress(OSError, TypeError, ValueError):
        os.chdir(folder)
        return os.spawnv(os.P_WAIT, shutil.which('git'), ['git', '-c', 'maintenance.autoDetach=false', '-c', 'gc.autoDetach=false', *words])
    return -1


def carry(how, source, target):
    # 抄一個檔（shutil.copy2，連檔案時間一起抄）或換過去（os.replace）；做成了交回 True
    # <remarks>外部依賴缺陷：來源不在、目的地被別的程式開著時丟 OSError；沒抄到就從空的暫存區開始、沒換回去就下一次重新比過，版本照樣留得成</remarks>
    with contextlib.suppress(OSError):
        how(source, target)
        return True
    return False


def note(path, lines):
    # 在 wei 自己的資料資料夾記幾行字
    # <remarks>外部依賴缺陷：沒有權限、磁碟滿時丟 OSError；記不進去的話，沒留成版的那一次不會講出來，下一次留版照樣會做</remarks>
    with contextlib.suppress(OSError):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(''.join(line + '\n' for line in lines), encoding='utf-8')


def detach_windows(words):
    # Windows：開一支不繼承這個 hook 的輸出入的程式（繼承了 Claude Code 會等它跑完才算 hook 結束）；有自己看不見的主控台，它再叫的 git 不會跳出視窗。
    # 先試脫離 Claude Code 把 hook 關在裡面的工作群組（hook 被停掉時不跟著被停），不給脫離就不脫離
    # <remarks>外部依賴缺陷：開不起來、不給脫離時丟 OSError；都開不起來就交回 False</remarks>
    api = __import__('_winapi')
    line = ' '.join('"%s"' % word for word in words)
    def start(flags):
        with contextlib.suppress(OSError):
            [api.CloseHandle(handle) for handle in api.CreateProcess(None, line, None, None, False, flags, None, None, None)[:2]]
            return True
        return False
    return any(start(flags) for flags in (0x08000000 | 0x00000200 | 0x01000000, 0x08000000 | 0x00000200))


def detach_posix(words):
    # 其他系統：分出一支，自己一個工作階段、輸出入接到空的，再換成要跑的程式；分出來的那一支不會回到這裡
    # <remarks>外部依賴缺陷：分不出來時丟 OSError，交回 False；分出來之後換不成要跑的程式，那一支直接結束</remarks>
    def become():
        with contextlib.suppress(OSError):
            os.setsid()
            null = os.open(os.devnull, os.O_RDWR)
            [os.dup2(null, standard) for standard in (0, 1, 2)]
            os.execv(words[0], words)
        os._exit(1)
    with contextlib.suppress(OSError):
        {0: become}.get(os.fork(), dict)()
        return True
    return False


def detach(words):
    # 開一支不跟著這個 hook 結束的程式：hook 有時間上限，要做完的事（例：留版）交給它；開成了交回 True
    return {'nt': detach_windows}.get(os.name, detach_posix)(words)


def alive_windows(pid):
    # <remarks>外部依賴缺陷：沒有這支行程、不給查時 OpenProcess 丟 OSError，當成不在了；還在跑的行程結束碼是 259</remarks>
    api = __import__('_winapi')
    with contextlib.suppress(OSError):
        handle = api.OpenProcess(0x1000, False, pid)
        code = api.GetExitCodeProcess(handle)
        api.CloseHandle(handle)
        return code == 259
    return False


def alive_posix(pid):
    # 送 0 號訊號：不會動到那支行程，只問它在不在
    # <remarks>外部依賴缺陷：不在了丟 ProcessLookupError；在、但不是自己的行程丟 PermissionError，算在</remarks>
    with contextlib.suppress(ProcessLookupError):
        with contextlib.suppress(PermissionError):
            os.kill(pid, 0)
        return True
    return False


def alive(pid):
    # 這個編號的行程還在不在跑
    return {'nt': alive_windows}.get(os.name, alive_posix)(pid)


def write_lines(path, lines):
    # <remarks>外部依賴缺陷：寫不進去時丟 OSError；寫不進去的話，private 才有的格也會被留進版本，只是多佔空間</remarks>
    with contextlib.suppress(OSError):
        path.write_text(''.join(line + '\n' for line in lines), encoding='utf-8')


def rule_files():
    # 外掛裡 rules/ 底下的每一條規則，一條一個檔，照檔名排（規則之間不分先後，排序只是讓每次交出去的一樣）
    return sorted((HERE.parent / TEXT['rules_dir']).glob('*.md'))


def rule_texts():
    # 每一條規則的原文；不另外抄一份
    return [read_rule(path) for path in rule_files()]


def clean_old():
    # stress 留下的（家目錄的 .stress-runs/、Claude Code 給 stress 放資料的那幾個資料夾）都是舊流程的資料，wei 用不到，清掉；
    # wei 0.3.0 在自己資料夾留下的檔（reminded.json）0.4.0 起用不到，也刪掉；/wei:run 拿掉後，放它材料的資料夾（runs）也刪掉；
    # 0.8.0 自帶資料庫時留下的資料夾（sessions、postgres）也刪掉；
    # 只清這幾個名字，別的外掛的資料不碰；沒有就不做事，所以每次開對話都可以重做。rmtree 加 ignore_errors 不丟例外
    homes = [pathlib.Path.home() / name for name in TEXT['old_homes']]
    data = [DATA.parent / name for name in TEXT['old_data']]
    [shutil.rmtree(path, ignore_errors=True) for path in homes + data]
    [remove(DATA / name) for name in TEXT['old_files']]
    [shutil.rmtree(DATA / name, ignore_errors=True) for name in TEXT['old_dirs']]


# ---- 這段對話拿到這一版的規則沒、有沒有被移除 ----

def session_name(event):
    # 拿來當檔名的對話編號
    return re.sub(r'[^A-Za-z0-9_-]', '_', str(event.get('session_id', '')))


def installed():
    # Claude Code 記的、裝著的外掛：{名稱@市集: [每一處裝在哪]}
    return dict(read_object(CONFIG / 'plugins' / 'installed_plugins.json').get('plugins', {}))


def removed():
    # 這個外掛已經移除了：Claude Code 在程式資料夾放了 .orphaned_at，裝著的外掛裡也沒有它（換版時舊版也有 .orphaned_at，但外掛還裝著）。
    # 移除前就開著的對話還會叫 hook，這時什麼都不做，免得把刪掉的資料資料夾又建回來
    return all([(PLUGIN / '.orphaned_at').exists(), DATA.name.removesuffix('-' + MARKET) + '@' + MARKET not in installed()])


def given_mark(event):
    # 這一份規則交給這段對話的紀錄，裡面寫交的是哪一版；第 0 份的檔名就是對話編號，別的外掛看這個檔在不在，就知道 wei 在這段對話有沒有啟動
    return RUNNING / (session_name(event) + {0: ''}.get(PART, '.' + str(PART)))


def given(event):
    # 這段對話拿到這一版的這一份規則沒
    return read_text(given_mark(event)) == VERSION


def sweep_marks():
    # 沒正常關掉的對話留下的紀錄，過了 keep_days 天清掉
    limit = time.time() - RUN['keep_days'] * 86400
    [drop(path) for path in filter(lambda path: mtime(path) < limit, files_in(RUNNING) + files_in(CHECKED) + files_in(UNKEPT) + files_in(UNDONE) + files_in(TELL) + files_in(HEARD))]


def unmark_running(event):
    [drop(path) for path in [CHECKED / session_name(event), RUNNING / session_name(event)] + list(RUNNING.glob(session_name(event) + '.*')) + list(TELL.glob(session_name(event) + '.*'))]


def owe(event, key, sentence, handling):
    # 使用者只有從回覆才知道的一件事：給 Claude 整句要原樣放進回覆的話，和它自己要先做的；記下這段對話還欠這一句，回覆結束時由 settle 對
    # （掛鉤自己的訊息顯不顯示由 app 決定，回覆在哪個環境都看得到）
    message = RUN['tell_ask'].replace('{{sentence}}', sentence).replace('{{do}}', handling)
    mark = TELL / '{}.{}'.format(session_name(event), key)
    note(mark, [sentence, message])
    drop(said_mark(mark))
    return message


def said_mark(mark):
    # 這一輪的回覆已經有那一句的紀錄
    return mark.with_name(mark.name + '.said')


def owed(event):
    # 這段對話要告訴使用者的每一句
    return sorted(filter(lambda mark: mark.suffix != '.said', TELL.glob(session_name(event) + '.*')))


def bare(text):
    # 只留字：空白、強調和程式碼的符號、路徑的斜線拿掉，Claude 換了排版也對得上
    return re.sub(r'[\s`*\\/]', '', text)


def forget_said(event):
    # 新的一輪回覆要結束：之前那一輪已經講了的拿掉。同一輪被擋下、重打的回覆還要再對一次，因為重打時可能又拿掉那一句
    past = {True: list, False: lambda: list(filter(lambda mark: said_mark(mark).exists(), owed(event)))}[bool(event.get('stop_hook_active'))]()
    [drop(path) for mark in past for path in (mark, said_mark(mark))]


def settle(event):
    # 要結束回覆：該告訴使用者的每一句，回覆裡有就記下講了；沒有的擋下，叫 Claude 補上。Claude Code 沒交來回覆的字時看不出來，不擋
    reply = bare(str(event.get('last_assistant_message', '')))
    def said(mark):
        return any(['last_assistant_message' not in event, bare((read_text(mark).splitlines() + [''])[0]) in reply])
    left = list(itertools.filterfalse(said, owed(event)))
    [drop(said_mark(mark)) for mark in left]
    [touch(said_mark(mark)) for mark in filter(said, owed(event))]
    return {True: lambda: block(RUN['tell_left'] + '\n'.join('\n'.join(read_text(mark).splitlines()[1:]) for mark in left)), False: dict}[bool(left)]()


def silent(event):
    # 同一個市集裡，設定開著、這段對話卻沒啟動的外掛；有啟動的外掛好幾個時，只由名稱排最前面的那一個說，其他的交回空的
    project = pathlib.Path(str(event.get('cwd', ''))) / '.claude'
    enabled = {}
    [enabled.update(read_object(path).get('enabledPlugins', {})) for path in (CONFIG / 'settings.json', project / 'settings.json', project / 'settings.local.json')]
    places = installed()
    def marks_of(name):
        plugin = name + '@' + MARKET
        folders = [read_object(pathlib.Path(place.get('installPath', '')) / 'text' / 'running.json').get('dir', '') for place in places.get(plugin, [])]
        return [DATA.parent / (name + '-' + MARKET) / folder / session_name(event) for folder in filter(None, folders)]
    mine = DATA.name.removesuffix('-' + MARKET)
    names = [plugin.removesuffix('@' + MARKET) for plugin in filter(lambda plugin: all([enabled[plugin] is True, plugin.endswith('@' + MARKET)]), enabled)]
    started = {name: any(mark.exists() for mark in marks_of(name)) for name in filter(lambda name: all([name != mine, bool(marks_of(name))]), names)}
    speaks = all(name > mine for name in filter(started.get, started))
    return list(filter(lambda name: all([speaks, not started[name]]), started))


def warn_silent(event):
    # 一段對話只看一次，在 wei 自己交完規則之後的第一句話看（同一批載入的外掛這時都記好了）：有沒啟動的，交給 Claude，由它在回覆裡告訴使用者
    checked = CHECKED / session_name(event)
    names = {True: list, False: lambda: silent(event)}[checked.exists()]()
    touch(checked)
    return {True: lambda: told('UserPromptSubmit', owe(event, 'silent', RUN['silent'].replace('{{names}}', '、'.join(names)), RUN['silent_do'])), False: dict}[bool(names)]()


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


def transcript_lines(path, start):
    # 對話紀錄從第 start 個 byte 起的每一行，一行一行讀，不整份放進記憶體：紀錄會長到幾百 MB。還沒寫完的最後一行不給
    # <remarks>外部依賴缺陷：檔案不在、讀不到時丟 OSError；讀到哪裡算到哪裡</remarks>
    with contextlib.suppress(OSError):
        with open(path, 'rb') as record:
            record.seek(start)
            yield from filter(lambda line: line.endswith(b'\n'), record)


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


def written_files(entry):
    # 一筆紀錄裡用 Write、Edit 這類工具寫的檔；wei 自己放資料的資料夾（例：草稿）不算
    wrote = filter(lambda block: all([block.get('type') == 'tool_use', block.get('name') in WRITE_TOOLS]), blocks_of(entry))
    return list(filter(lambda path: all([path, not under(path, DATA)]), map(lambda block: target_of({'tool_input': block.get('input')}), wrote)))


def heard(event, iso):
    # 使用者在這段對話打的每一句（從舊到新）、iso 之後用 Write、Edit 改過的檔（同一個只列一次）。
    # 對話紀錄只讀上一次之後新增的，讀過的記在 HEARD：對話再長，每一次要讀的都只有一點。紀錄變短了（換了一份）就從頭讀
    place, path = HEARD / (session_name(event) + '.json'), str(event.get('transcript_path', ''))
    fresh = {'path': path, 'size': 0, 'typed': [], 'written': []}
    before = dict(fresh, **read_object(place))
    before = {True: before, False: fresh}[all([before['path'] == path, before['size'] <= size_of(path)])]
    def gist(line):
        # 使用者的、叫工具的那幾行才解析
        entry = {True: parse_line, False: lambda line: {}}[any([b'"user"' in line, b'"tool_use"' in line])](line)
        return (len(line), {True: words_of, False: lambda entry: ''}[typed_by_user(entry)](entry),
                [[str(entry.get('timestamp', '')), file] for file in written_files(entry)])
    gists = list(map(gist, transcript_lines(path, before['size'])))
    typed = before['typed'] + list(filter(None, (words for size, words, files in gists)))
    written = list(filter(lambda pair: pair[0] >= iso, before['written'] + [pair for size, words, files in gists for pair in files]))
    after = {'path': path, 'size': before['size'] + sum(size for size, words, files in gists), 'typed': typed, 'written': written}
    beside = HEARD / '{}.{}'.format(session_name(event), os.getpid())
    note(beside, [json.dumps(after, ensure_ascii=False)])
    carry(os.replace, beside, place)
    return typed, list(dict.fromkeys(file for stamp, file in written))


def bullets(items, empty):
    # 一樣一行「- 」；沒有就寫 empty
    return {True: '\n'.join('- ' + str(item) for item in items), False: empty}[bool(items)]


def shared_text(event, turn):
    # 撞回覆、撞 PLAN 都放的：使用者打的每一句、這句話之後用 Write、Edit 改過的檔、每一條規則的路徑、對話用的風格、漏掉的角色紀錄。
    # 改過的檔從對話紀錄拿，不掃資料夾：硬碟忙的時候掃幾萬個檔要好幾分鐘，hook 會先被停掉
    typed, written = heard(event, turn['iso'])
    files = written[:TEXT['list_limit']]
    sentences = TEXT['sentence_sep'].join(typed)
    talking = list(filter(lambda folder: (folder / TEXT['style_conversation_mark']).exists(), style_folders()))
    return fill(TEXT['shared'], sentences={True: sentences, False: TEXT['no_sentences']}[bool(sentences)], files=bullets(files, TEXT['no_files']),
                rule_paths=bullets(rule_files(), TEXT['no_files']), styles=bullets(talking, TEXT['no_style']), roles=ROLES)


def material_text(event, turn, draft):
    # 撞回覆的材料：東西本身是父 AI 這次的草稿，目的是回應使用者這一句話；再附上這段對話讀過、寫過的每一份 PLAN 的路徑，父 AI 拿這一句話之後做的事去對 PLAN 寫的目的；用的人是使用者
    plans = [value[0] for value in plan_record(str(event.get('session_id', ''))).values()]
    return fill(TEXT['material'], reply=draft, prompt=turn['prompt'], plans=bullets(plans, TEXT['no_plans']), shared=shared_text(event, turn))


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
    # 沒記到使用者這一句話就不擋。這一句話的草稿存了、卻還在（處理好的會刪掉）：存好時那個 hook 沒做完（例：超過時間上限被停掉），
    # 現在補做，擋下時交材料，不叫它重存；沒做完這件事由管 private 的那個 hook 講。不用再撞的，看該告訴使用者的事講了沒
    forget_said(event)
    session = str(event.get('session_id', ''))
    turn = load_turn(session)
    draft = DRAFTS / (session + '.md')
    def late():
        done = collide_draft(event, draft)['hookSpecificOutput']['additionalContext']
        return block(TEXT['stop_late'] + done)
    rows = [(lambda: any([not turn, turn.get('collided')]), lambda: settle(event)),
            (lambda: mtime(draft) >= turn['time'], late),
            (lambda: True, lambda: block(fill(TEXT['stop_draft'], draft=draft)))]
    return next(filter(lambda row: row[0](), rows))[1]()


def split_project(path):
    # 分成兩格的專案：path 往上第一個符合的那一層，交回 [(public 那一格, private 那一格)]；不是這種專案交回 []。
    # public 是建了 git repo、或旁邊有 private 的那一格（專案裡別的叫 public 的資料夾不算）；private 是旁邊有 public 的那一格
    def match(folder):
        beside = {TEXT['public_dir']: TEXT['private_dir'], TEXT['private_dir']: TEXT['public_dir']}.get(folder.name, '')
        rows = [(not beside, False),
                (folder.name == TEXT['private_dir'], (folder.parent / beside).is_dir()),
                (True, any([(folder / '.git').exists(), (folder.parent / beside).is_dir()]))]
        return next(filter(lambda row: row[0], rows))[1]
    return [(folder.parent / TEXT['public_dir'], folder.parent / TEXT['private_dir']) for folder in itertools.islice(filter(match, pathlib.Path(path).parents), 1)]


def keep(private):
    # 把 private 現在的樣子留一版，有變才留；留成了（或沒有變）交回 True。背景留版的那一支跑的，不在 hook 裡跑：
    # 第一次留、磁碟忙的時候要幾秒到幾十秒，hook 有時間上限，訊息也不該等它。
    # 第一次先建 repo，並設成不留 private 才有的格（research、data、run：檔大、一直在變，或刪了本來就不該由 AI 做）。
    # 使用者沒設定 git 的名字時留不了，改用 wei 的名字再留一次。
    # 每一次用自己的一份暫存區（.git/wei-<行程編號>.index：從 .git/index 抄來，留完換回去），git 的鎖檔就只鎖在這一份上：
    # 留到一半被停掉（例：電腦關機）時鎖檔會留著；鎖在 .git/index 上的話，之後每一次都留不成。被停掉沒收走的那幾份，過了 keep_days 天清掉。
    # 抄的時候連檔案時間一起抄：git 拿暫存區的時間判斷哪些檔要重新比內容，時間變新了，同一秒內改成一樣大小的檔會被當成沒變；沒抄完整就不用它，從空的暫存區開始、每個檔重新比
    def start():
        git(private, 'init', '-q')
        write_lines(private / '.git' / 'info' / 'exclude', ['/' + cell + '/' for cell in TEXT['private_cells']])
    {True: start, False: dict}[not (private / '.git').exists()]()
    mine = private / '.git' / TEXT['private_index'].format(os.getpid())
    limit = time.time() - RUN['keep_days'] * 86400
    [drop(old) for old in filter(lambda old: mtime(old) < limit, (private / '.git').glob(TEXT['private_index'].format('*') + '*'))]
    {True: dict, False: lambda: drop(mine)}[carry(shutil.copy2, private / '.git' / 'index', mine)]()
    os.environ['GIT_INDEX_FILE'] = str(mine)
    added = git(private, 'add', '-A') == 0
    state = git(private, 'diff', '--cached', '--quiet')
    names = ((), ('-c', 'user.name=wei', '-c', 'user.email=wei@localhost'))
    saved = {True: lambda: any(git(private, *name, 'commit', '-q', '-m', 'wei') == 0 for name in names), False: lambda: True}[state == 1]()
    os.environ.pop('GIT_INDEX_FILE')
    carry(os.replace, mine, private / '.git' / 'index')
    drop(mine)
    return all([added, state in (0, 1), saved])


def keeper():
    # 背景留版的那一支：先在這一次的紀錄寫上自己的行程編號（看得出還在留），留完寫上留成了或沒留成；留成了的紀錄順手拿掉，
    # 拿不掉（Windows 上有人正在讀就刪不掉）也看得出是留成了，下一次看的時候再拿掉。
    # 沒留成再留一次：兩則訊息同時留同一個 private 時，後寫版本紀錄的那一支會被 git 擋下，再留一次就成
    # 輸出入先接到空的：Windows 上檔被別的程式佔著時 git 會問要不要再試一次，這裡沒有人能回答，接到空的它就不問、直接算沒做成
    null = os.open(os.devnull, os.O_RDWR)
    [os.dup2(null, standard) for standard in (0, 1, 2)]
    private, mark = pathlib.Path(sys.argv[2]), pathlib.Path(sys.argv[3])
    note(mark, [TEXT['unkept_pending'], str(private), str(os.getpid())])
    kept = any(keep(private) for attempt in range(2))
    # 先離開那個資料夾再寫留完了：寫上之後使用者就能搬走、刪掉它
    os.chdir(HERE)
    note(mark, [TEXT[{True: 'unkept_kept', False: 'unkept_failed'}[kept]], str(private)])
    [drop(done) for done in {True: lambda: [mark] + told_marks(private, '*'), False: list}[kept]()]


def privates(cwd):
    # 對話開在分兩格的專案裡（專案資料夾、public 或 private 裡都算）：它的 private；不是這種專案就沒有
    here = pathlib.Path(cwd)
    found = (split_project(here / TEXT['plan_file']) + split_project(here / TEXT['public_dir'] / TEXT['plan_file']))[:1]
    return [private for public, private in filter(lambda sides: sides[1].is_dir(), found)]


def unkept_marks(private):
    # 這個 private 每一次請背景留版的紀錄：一次一個檔，留成了那一支會拿掉
    return list(UNKEPT.glob(short_hash(key_of(private)) + '-*'))


def told_marks(private, session):
    # 這個 private 沒留成、已經在哪一段對話講過的紀錄（session 是 * 就是每一段）；留成了那一支會拿掉，之後又留不成才再講
    return list(UNKEPT.glob(short_hash(key_of(private)) + TEXT['unkept_told'] + session))


def first_told(event, private):
    # 這段對話還沒講過這個 private 沒留成：記下講過了，交回 True；一直留不成的（例：沒裝 git）只講一次
    fresh = not told_marks(private, session_name(event))
    note(UNKEPT / (short_hash(key_of(private)) + TEXT['unkept_told'] + session_name(event)), [TEXT['unkept_failed'], str(private)])
    return fresh


def mark_lines(mark):
    # 一份紀錄的三行：走到哪（還沒留成、沒留成、留成了）、哪個 private、背景那一支的行程編號；沒寫到的是空的
    return (read_text(mark).splitlines() + ['', '', ''])[:3]


def still_keeping(mark):
    # 這一次還在留：背景那一支還在跑；它還沒寫上行程編號、或正在寫（讀到空的）時，剛請它留的 unkept_grace 秒內算還在開
    state, private, pid = mark_lines(mark)
    working = {True: lambda: alive(int(pid)), False: lambda: mtime(mark) > time.time() - TEXT['unkept_grace']}[pid.isdigit()]
    return all([state in (TEXT['unkept_pending'], ''), working()])


def lost(mark):
    # 不在留了、紀錄還在、又沒寫留成了：這一次沒留成（寫著沒留成、那一支中途不見了、紀錄寫不完整）。
    # 確定不在留之後再讀一次紀錄，因為背景那一支可能剛好在這中間留完；正在被刪的檔（Windows 上問它在不在會被拒絕）算不在了
    return all([os.path.exists(mark), mark_lines(mark)[0] != TEXT['unkept_kept']])


def start_keep(private):
    # 請背景的一支把 private 現在的樣子留一版，不等它留完；記不下這一次、背景那一支開不起來，這一次就是沒留成，交回 False
    mark = UNKEPT / '{}-{}-{}'.format(short_hash(key_of(private)), time.time_ns(), os.getpid())
    note(mark, [TEXT['unkept_pending'], str(private)])
    noted = os.path.exists(mark)
    started = detach([sys.executable, '-I', '-B', str(HERE / 'wei.py'), 'keep', str(private), str(mark)])
    {True: dict, False: lambda: note(mark, [TEXT['unkept_failed'], str(private)])}[started]()
    return all([noted, started])


def take_unkept(private):
    # 這個 private 有沒有沒留成的：不在留了的紀錄都拿掉；還在留的不動
    done = list(itertools.filterfalse(still_keeping, unkept_marks(private)))
    gone = list(filter(lost, done))
    [drop(mark) for mark in done]
    return bool(gone)


def unkept_text(failed):
    return fill(TEXT['unkept'], folders='、'.join(map(str, failed)))


def begin(event):
    # 一個 hook 開始做事：放一份紀錄，寫是哪一種檢查、自己的行程編號；做完寫上做完了、拿掉（拿不掉也看得出做完了）
    mark = UNDONE / '{}.{}-{}'.format(session_name(event), time.time_ns(), os.getpid())
    label = TEXT['undone_names'].get(event.get('hook_event_name', ''), '')
    {True: lambda: note(mark, [label, str(os.getpid())]), False: dict}[all([bool(label), not removed()])]()
    return mark


def finish(mark):
    {True: lambda: note(mark, [TEXT['undone_done']]), False: dict}[os.path.exists(mark)]()
    drop(mark)


def take_undone(event):
    # 這段對話沒做完的檢查，各是哪一種；看過的紀錄拿掉，一次只講一次。還在跑的、剛開始還沒寫好的不算
    def running(mark):
        label, pid = (read_text(mark).splitlines() + ['', ''])[:2]
        return {True: lambda: alive(int(pid)), False: lambda: mtime(mark) > time.time() - TEXT['unkept_grace']}[pid.isdigit()]()
    def state(mark):
        return (read_text(mark).splitlines() + [''])[0]
    stopped_marks = list(itertools.filterfalse(running, UNDONE.glob(session_name(event) + '.*')))
    names = list(filter(lambda name: name not in ('', TEXT['undone_done']), map(state, stopped_marks)))
    [drop(mark) for mark in stopped_marks]
    return list(dict.fromkeys(names))


def troubles(event, failed):
    # 沒做成的事，要 Claude 告訴使用者的字：哪個資料夾的版本紀錄沒留成、哪一種檢查沒做完；都沒有就是空的
    undone = take_undone(event)
    rows = [(bool(failed), lambda: owe(event, 'unkept', unkept_text(failed), TEXT['unkept_do'])), (bool(undone), lambda: owe(event, 'undone', fill(TEXT['undone'], names='、'.join(undone)), TEXT['undone_do']))]
    return '\n'.join(text() for happened, text in filter(lambda row: row[0], rows))


def private_arrived(event):
    # 一則訊息送進對話（使用者打的、別的對話傳來的都算）：先看之前有沒有沒留成的，再請背景留一版；沒做成的事交給 Claude，由它在這次回覆裡告訴使用者
    failed = list(filter(lambda private: any([take_unkept(private), not start_keep(private)]), privates(str(event.get('cwd', '')))))
    text = troubles(event, list(filter(lambda private: first_told(event, private), failed)))
    return {True: told('UserPromptSubmit', text), False: {}}[bool(text)]


def project_root(path, cwd):
    # 這個檔在哪個專案：往上找到的第一個 git repo；都不是 git repo 的就是對話資料夾。家目錄本身是 git repo 的（例：存設定檔用）不算
    found = filter(lambda folder: all([(folder / '.git').exists(), folder != pathlib.Path.home()]), pathlib.Path(path).parents)
    return next(found, pathlib.Path(cwd))


def plans_in(folder, target):
    # 一個專案放 PLAN 的位置，有的才列：專案（分兩格的是 private）最上層、每一種格子底下的每一格、要改的檔往上的每一層。
    # 位置是專案結構規定好的，直接看那幾處，不掃整個資料夾：專案再大也一樣快
    root = pathlib.Path(folder)
    cells = [place for cell in TEXT['plan_cells'] for place in files_in(root / cell)]
    above = filter(lambda place: under(place, root), pathlib.Path(target).parents)
    return list(dict.fromkeys(str(plan) for plan in filter(os.path.isfile, (place / TEXT['plan_file'] for place in [root, *cells, *above]))))


def changed_plans(cwd, since, record, plans):
    # 這一句話之後 cwd 底下改過的每一份 PLAN：plans 是找得到的，加上撞過、之後又改過的（大資料夾也找得到）；同一份只算一次。
    # 修改時間跟 since 一樣的也算：作業系統記檔案時間是一格一格跳的（Linux 一格 4 毫秒），記下那句話之後馬上改的檔會落在同一格
    walked = filter(lambda path: mtime(path) >= since, plans)
    saved = filter(lambda path: all([under(path, pathlib.Path(cwd)), mtime(path) >= since]), (value[0] for value in record.values()))
    named = {}
    [named.setdefault(key_of(path), path) for path in itertools.chain(walked, saved)]
    return list(named.values())


def note_plan_read(event):
    # 父 AI 或子代理要用 Read 讀一份 PLAN.md：記進這段對話的 PLAN，跟寫過的一樣算手上有 PLAN；沒有這個檔的不記
    target = target_of(event)
    session = str(event.get('session_id', ''))
    read = all([event.get('tool_name') == 'Read', is_plan(target), pathlib.Path(target).is_file()])
    {True: lambda: save_plan_record(session, {**plan_record(session), key_of(target): [target]}), False: dict}[read]()


def plan_first(event):
    # 父 AI 或子代理要用 Write、Edit 改對話資料夾底下的檔：這段對話還沒讀過、寫過那個專案的任何一份 PLAN，擋下，叫它先讀 PLAN、沒有就先寫；
    # 手上有 PLAN 之後，使用者再打幾句話都不用為了改檔再改一次 PLAN（那樣父 AI 會把做法硬寫進 PLAN，或回頭問使用者要一句話當依據）。
    # 分成兩格的專案：PLAN 在 private；要在 public 新建 PLAN.md、或寫進 private 才有的格（例：research），擋下，告訴它放哪裡；
    # 要在 public 的 products/<產品>/ 新建規則沒列的東西（那一格只放宣告、說明、去處的資料夾），也擋下，告訴它 private 的同一格在哪。
    # 還沒分兩格的專案：PLAN 就在專案裡，照它實際在哪；分不分由使用者決定
    target = target_of(event)
    cwd = str(event.get('cwd', ''))
    session = str(event.get('session_id', ''))
    turn = load_turn(session)
    asked = all([event.get('tool_name') in WRITE_TOOLS, bool(cwd), not under(target, DATA), 'time' in turn])
    split = split_project(target)
    public, private = (split + [(project_root(target, cwd), project_root(target, cwd))])[0]
    inside = any([under(target, pathlib.Path(cwd)), under(target, public), under(target, private)])
    # target 在 public 裡的相對路徑；不在 public 裡的用不到，放一個佔位的
    relative = {True: lambda: pathlib.Path(target[len(str(public)) + 1:]), False: lambda: pathlib.Path(TEXT['plan_file'])}[under(target, public)]()
    secret = all([bool(split), under(target, public),
                  any([relative.parts[0] in TEXT['private_cells'], all([relative.name == TEXT['plan_file'], not pathlib.Path(target).exists()])])])
    def stray():
        # 要新建的東西在 public 的 products/<產品>/ 裡、又不是那一格放的：直接放在產品底下的只能是宣告和說明，資料夾只能是去處（deploy/ 底下有的，或這個產品的宣告裡列的）
        parts = relative.parts
        product = public / TEXT['products_dir'] / (parts[1:2] + ('',))[0]
        targets = [folder.name for folder in files_in(public / TEXT['deploy_dir'])] + list(as_dict(read_object(product / TEXT['product_file']).get('deploy')))
        allowed = {3: lambda: parts[2] in TEXT['product_files']}.get(len(parts), lambda: (parts[2:3] + ('',))[0] in targets)()
        return all([bool(split), under(target, public), len(parts) >= 3, parts[0] == TEXT['products_dir'], not pathlib.Path(target).exists(), not allowed])
    def searched():
        # 手上沒有這個專案的 PLAN：看它該在的位置
        plans = sorted(plans_in(private, target))
        changed = changed_plans(private, turn['time'], plan_record(session), plans)
        reason = fill(TEXT['plan_first_denied'], project={True: public.parent, False: public}[bool(split)].name, plans=bullets(plans, fill(TEXT['no_project_plans'], folder=private)))
        return {True: dict, False: lambda: deny(reason)}[bool(changed)]()
    def checked():
        # 讀過、寫過的就放行
        held = any(under(value[0], private) for value in plan_record(session).values())
        return {True: dict, False: searched}[held]()
    rows = [(not all([asked, inside]), dict),
            (secret, lambda: deny(fill(TEXT['plan_inside_denied'], place=private / relative))),
            (stray(), lambda: deny(fill(TEXT['product_cell_denied'], place=private / relative))),
            (is_plan(target), dict),
            (True, checked)]
    return next(filter(lambda row: row[0], rows))[1]()


def own_file(event):
    # 父 AI 用 Write、Edit 寫 wei 要它寫的檔（草稿、漏掉的角色紀錄），或用 Read 讀 wei 要它讀的檔（撞的材料、風格）
    target = target_of(event)
    tool = event.get('tool_name')
    writes = all([tool in WRITE_TOOLS, any([under(target, DRAFTS), is_roles(target)])])
    reads = all([tool == 'Read', any([under(target, MATERIALS), under(target, STYLE)])])
    return all(['agent_id' not in event, any([writes, reads])])


def guard(event):
    # 要改一份 PLAN 時先留下改之前的內容；要讀一份 PLAN 時記下讀過；碰到風格資料夾、又不是使用者打 `/wei:style` 的時候，擋下這個工具；
    # 寫 wei 要它寫的檔，直接放行、不跳權限詢問；不然看有沒有先寫 PLAN
    keep_before(event)
    note_plan_read(event)
    block_style = all([event.get('tool_name') in CHANGE_TOOLS, touches_style(event), not style_allowed(event)])
    allowed = {'hookSpecificOutput': {'hookEventName': 'PreToolUse', 'permissionDecision': 'allow'}}
    rows = [(block_style, lambda: deny(TEXT['style_denied'])),
            (own_file(event), lambda: allowed),
            (True, lambda: plan_first(event))]
    return next(filter(lambda row: row[0], rows))[1]()


# 這一個 hook 交第幾份：hooks.json 開對話時開好幾個 hook，各帶一個數字；沒帶的是第 0 份
# 第一個參數：交第幾份規則（0 起算）；或另外兩種跑法：private（一則訊息送進來、一輪回覆結束時管 private 的版本紀錄）、keep（背景留版的那一支）
MODE = (sys.argv[1:] + ['0'])[0]
PART = int({True: MODE, False: '0'}[MODE.isdigit()])


def meet(event):
    # 這段對話碰到這一版的 wei 時先做的事：清舊版留下的資料、清過期的紀錄、重新產生風格一覽頁；只由第 0 份的 hook 做一次
    clean_old()
    make_data()
    sweep_marks()
    refresh_style_page()


def give(event):
    # Claude 手上沒有這一版的規則時（開對話、對話被壓縮之後、開著的對話換上這一版）：每個 hook 交自己那一份，記下這一版交過了
    {0: meet}.get(PART, nothing)(event)
    mine = (parts(rule_texts(), str(event.get('session_id', ''))) + [''] * (PART + 1))[PART]
    write_mark(given_mark(event), VERSION)
    return {True: lambda: told(event['hook_event_name'], mine), False: dict}[bool(mine)]()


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
    # 對話關掉：請背景把 private 留一版；清掉這段對話的暫存
    [start_keep(private) for private in privates(str(event.get('cwd', '')))]
    forget(str(event.get('session_id', '')))
    unmark_running(event)
    return {}


NOT_TYPED = [re.compile(pattern, re.S) for pattern in TEXT['not_typed_patterns']]


def own_words(prompt):
    # 使用者自己打的字：拿掉系統塞進來的標籤區塊（例：子 AI 做完的 <task-notification>）、註解、引用的行
    return functools.reduce(lambda text, pattern: pattern.sub('', text), NOT_TYPED, str(prompt)).strip()


def prompt_sent(event):
    # 只有使用者自己打了字，才算送出新的一句話；子 AI 做完時 Claude Code 送進來的通知也會觸發這個事件，那不算
    return {True: typed_sentence, False: nothing}[bool(own_words(event.get('prompt', '')))](event)



def sentence(event):
    # 送進來一則訊息：這段對話還沒拿到這一版的規則就先交；拿到了的，由第 0 份的 hook 看別的外掛有沒有啟動
    held = given(event)
    {0: prompt_sent}.get(PART, nothing)(event)
    return {True: {0: warn_silent}.get(PART, nothing), False: give}[held](event)


def after_tool(event):
    # 工具做完：碰到風格資料夾就重新產生一覽頁；用 Write 寫好草稿、用 Write、Edit 存好 PLAN.md，就寫好那一份的材料，提醒父 AI 自己撞
    {True: refresh_style_page, False: dict}[touches_style(event)]()
    target = target_of(event)
    rows = [(all([event.get('tool_name') == 'Write', under(target, DRAFTS)]), collide_draft),
            (all([event.get('tool_name') in PLAN_TOOLS, is_plan(target)]), collide_plan),
            (True, lambda event, target: {})]
    return next(filter(lambda row: row[0], rows))[1](event, target)


# 判斷：哪一種事件 → 哪一個處理。表上沒有的一律什麼都不給；用 private 跑的那個 hook 只管 private 的版本紀錄
PRIVATE_EVENTS = {'UserPromptSubmit': private_arrived}
EVENTS = {
    'SessionStart': give,
    'UserPromptSubmit': sentence,
    'SessionEnd': session_end,
    'PreToolUse': guard,
    'PostToolUse': after_tool,
    'Stop': stopped,
}


def handle(event):
    # 子 AI 裡的事件（帶 agent_id）只處理 PreToolUse：風格門禁、先寫 PLAN 對子 AI 也要擋，其他是給父 AI 的
    chosen = {'private': PRIVATE_EVENTS}.get(MODE, EVENTS).get(event.get('hook_event_name', ''), nothing)
    mine = any(['agent_id' not in event, event.get('hook_event_name') == 'PreToolUse'])
    return {True: chosen, False: nothing}[all([mine, not removed()])](event)


def answer():
    # 輸入照 UTF-8 讀（Windows 的預設編碼不是 UTF-8）；輸出用 ASCII 跳脫，任何系統的編碼都寫得出去
    event = read_event(sys.stdin.buffer.read().decode('utf-8', 'replace'))
    mark = begin(event)
    print(json.dumps(handle(event)), flush=True)
    finish(mark)


{'keep': keeper}.get(MODE, answer)()
