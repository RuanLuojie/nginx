# 外部依賴的邊界：Python、作業系統、SQLite、外部程式沒有「不丟例外」「不分平台」的介面時，都只在這裡處理一次；失敗記一行紀錄，交回正規化過的值
import contextlib, datetime, itertools, json, os, pathlib, shutil, sqlite3, subprocess, sys, time

from . import text

E = text.config['edge']
LOG = text.DATA / E['log_file']
_OS = (OSError,)
_OS_VALUE = (OSError, ValueError)
_JSON = (ValueError, RecursionError, TypeError)

class _Caught(contextlib.suppress):
    # 跟 contextlib.suppress 一樣吞掉指定的例外，另外留下接到的那一個（記紀錄用）
    error = None

    def __exit__(self, kind, error, trace):
        self.error = error
        return super().__exit__(kind, error, trace)

def now():
    # 現在的時間（毫秒）
    return int(time.time() * 1000)

def sleep(milliseconds):
    # 等一下（背景工作等同一段對話正在跑的整理結束）
    time.sleep(milliseconds / 1000)

def log(event, **detail):
    # 記一行紀錄（JSON）到 DATA 的紀錄檔
    # <remarks>外部依賴缺陷：寫檔遇到磁碟滿、沒有權限只會丟 OSError；紀錄本身寫不進去時改寫到標準錯誤，不再往下記</remarks>
    line = json.dumps({'at': now(), 'event': event, **detail}, ensure_ascii=False, default=str) + '\n'
    with contextlib.suppress(OSError):
        LOG.parent.mkdir(parents=True, exist_ok=True)
        with open(LOG, 'a', encoding='utf-8') as stream:
            stream.write(line)
        return
    sys.stderr.write(line)

def _guarded(boundary, kinds, call, fallback, **detail):
    # 所有邊界共用的做法：跑 call，接到這個外部依賴會丟的那幾種例外就記一筆、交回 fallback；其他例外（程式本身的錯）照樣往外丟
    caught = _Caught(*kinds)
    with caught:
        return call()
    log(boundary, kind=type(caught.error).__name__, error=str(caught.error), **detail)
    return fallback

# ---- 平台 ----
# 判斷：<remarks>外部依賴缺陷：Windows 開子程式會閃一個命令列視窗（要 CREATE_NO_WINDOW），要跟 hook 脫鉤也要不同的旗標，其他系統用 start_new_session；Windows 的路徑不分大小寫；
# 「把檔案換上去、但已經有了就不蓋掉」：Windows 的 os.rename 遇到已經有的檔會失敗，其他系統的 os.rename 會直接蓋掉，要用 os.link。只在這裡依 os.name 選一次</remarks>
PLATFORMS = {
    'nt': {'hidden': {'creationflags': 0x08000000}, 'detached': {'creationflags': 0x08000000 | 0x00000008 | 0x00000200}, 'case': str.lower, 'place': os.rename},
    'posix': {'hidden': {}, 'detached': {'start_new_session': True}, 'case': str, 'place': os.link},
}
PLATFORM = PLATFORMS[os.name]

# ---- 外面交來的值 ----
def json_of(raw, fallback):
    # 外面來的 JSON：解得開、而且型別跟 fallback 一樣才用，不然就是 fallback
    # <remarks>外部依賴缺陷：json.loads 遇到不是 JSON 的內容、太深的巢狀、不是字串的值只會丟例外</remarks>
    # 判斷：是不是空的（對話檔的空行、沒有輸出）→ 直接是 fallback，不算錯、不記紀錄；或照常解
    parsed = {True: lambda: fallback, False: lambda: _guarded('json', _JSON, lambda: json.loads(raw), fallback, chars=len(str(raw)))}[not str(raw).strip()]()
    return shaped(parsed, fallback)

def shaped(value, fallback):
    # 外面交來的值型別跟 fallback 一樣才用，不然就是 fallback；程式裡唯一問「這個值是什麼型別」的地方
    return {type(fallback): value}.get(type(value), fallback)

def completed(given, defaults):
    # 外面交來的一個物件整理成完整的一份：defaults 的每個欄位都有，型別跟預設值一樣；defaults 以外的欄位不留
    record = shaped(given, {})
    return {key: shaped(record.get(key), default) for key, default in defaults.items()}

def peek(value, path, fallback):
    # 外面交來的巢狀值沿著 path 往裡拿，型別跟 fallback 一樣才用
    found = value
    for key in path:
        found = shaped(found, {}).get(key)
    return shaped(found, fallback)

def lookup(table, key, fallback):
    # 外面給的 key 查內部的表：沒有這個 key（或 key 不能當 key）是 fallback
    # <remarks>外部依賴缺陷：外面給的 key 可能是清單或物件（JSON），dict.get 遇到不能雜湊的值只會丟 TypeError</remarks>
    return _guarded('lookup', (TypeError,), lambda: table.get(key, fallback), fallback)

def environ(name):
    return os.environ.get(name, '')

def stdin_text():
    # hook 的標準輸入
    # <remarks>外部依賴缺陷：Windows 的標準輸入預設不是 UTF-8：一律照位元組讀、照 UTF-8 解</remarks>
    return sys.stdin.buffer.read().decode('utf-8', 'replace')

def stdout_write(line):
    # <remarks>外部依賴缺陷：Windows 的標準輸出預設不是 UTF-8：一律照 UTF-8 寫位元組</remarks>
    sys.stdout.buffer.write(line.encode('utf-8'))
    sys.stdout.buffer.flush()

# ---- 檔案 ----
def read_lines(path):
    # 一個文字檔的每一行；讀不到是空的
    # <remarks>外部依賴缺陷：檔案不存在、沒有權限只會丟 OSError</remarks>
    return _guarded('read', _OS_VALUE, lambda: pathlib.Path(path).read_text(encoding='utf-8', errors='replace').splitlines(), [], path=str(path))

BLOCK = 1 << 16

def _backwards(stream, size):
    # 從檔尾往前一行一行交出（位元組）：一次讀一塊，不用讀整個檔
    rest = b''
    for start in range((size - 1) // BLOCK * BLOCK, -1, -BLOCK):
        stream.seek(start)
        parts = (stream.read(min(BLOCK, size - start)) + rest).split(b'\n')
        rest = parts[0]
        yield from reversed(parts[1:])
    yield rest

def line_starts(path):
    # 每一行開頭在檔案裡的位元組位置，最後再加上檔案大小：[第 0 行開頭, 第 1 行開頭, …, 檔案大小]；讀的時候一行一行過，不把整個檔放進記憶體。讀不到是 [0]（沒有任何一行）
    # <remarks>外部依賴缺陷：檔案不存在、沒有權限只會丟 OSError</remarks>
    def scan():
        with open(path, 'rb') as stream:
            return [0, *itertools.accumulate(map(len, stream))]
    return _guarded('read', _OS_VALUE, scan, [0], path=str(path))

def lines_from(path, begin, count):
    # 從位元組位置 begin 開始的 count 行（照順序，一行一行交出，不把整段放進記憶體）
    # <remarks>外部依賴缺陷：讀到一半檔案不見、沒有權限只會丟 OSError；這裡不接，由最外層的 sqlite() 記一筆、停下這次的背景工作</remarks>
    with open(path, 'rb') as stream:
        stream.seek(begin)
        yield from (line.decode('utf-8', 'replace').rstrip('\r\n') for line in itertools.islice(stream, count))

def tail_until(path, stop):
    # 一個文字檔最後面、在 stop(那一行) 第一次成立的那一行之後的每一行（照原本的順序）；從檔尾往前讀，讀到那一行就停。讀不到是空的
    # <remarks>外部依賴缺陷：檔案不存在、沒有權限只會丟 OSError</remarks>
    def read():
        with open(path, 'rb') as stream:
            lines = (line.decode('utf-8', 'replace') for line in _backwards(stream, stream.seek(0, os.SEEK_END)))
            return list(itertools.takewhile(lambda line: not stop(line), lines))[::-1]
    return _guarded('read', _OS_VALUE, read, [], path=str(path))

def write_json(path, value):
    # 寫一個 JSON 檔（先寫暫存檔再換名，不會留下寫一半的檔）；回有沒有寫成
    # <remarks>外部依賴缺陷：磁碟滿、沒有權限只會丟 OSError</remarks>
    def written():
        target = pathlib.Path(path)
        target.parent.mkdir(parents=True, exist_ok=True)
        temporary = target.with_suffix('.tmp')
        temporary.write_text(json.dumps(value, ensure_ascii=False), encoding='utf-8')
        os.replace(temporary, target)
        return True
    return _guarded('write', _OS_VALUE, written, False, path=str(path))

def read_json(path, fallback):
    return json_of('\n'.join(read_lines(path)), fallback)

def remove(path):
    # 刪一個檔；本來就不在也算刪好了
    # <remarks>外部依賴缺陷：沒有權限、檔案被占用（Windows）只會丟 OSError</remarks>
    return _guarded('remove', _OS, lambda: (pathlib.Path(path).unlink(missing_ok=True), True)[1], False, path=str(path))

def ensure_dir(path):
    # 建好資料夾（已經有也算）；回資料夾路徑的字串
    # <remarks>外部依賴缺陷：沒有權限、路徑被檔案占住只會丟 OSError</remarks>
    _guarded('mkdir', _OS, lambda: pathlib.Path(path).mkdir(parents=True, exist_ok=True), None, path=str(path))
    return str(path)

def exists(path):
    return _guarded('stat', _OS_VALUE, lambda: pathlib.Path(path).exists(), False, path=str(path))

def listdir(path):
    # 資料夾裡的檔名（排好）；資料夾不在是空的
    # <remarks>外部依賴缺陷：資料夾不存在、沒有權限只會丟 OSError</remarks>
    return _guarded('listdir', _OS, lambda: sorted(os.listdir(path)), [], path=str(path))

def normalized_path(raw):
    # 檔案路徑的固定寫法：解開捷徑後的絕對路徑、用 / 分隔；Windows 再轉小寫
    # <remarks>外部依賴缺陷：os.path.realpath 遇到有 NUL 字元的路徑只會丟例外，這時照原樣</remarks>
    real = _guarded('path', _OS_VALUE, lambda: os.path.realpath(raw), str(raw), path=repr(raw))
    return PLATFORM['case'](real.replace(os.sep, '/'))

# ---- 外部程式 ----
SPAWN = {'stdin': subprocess.DEVNULL, 'stdout': subprocess.DEVNULL, 'stderr': subprocess.DEVNULL, **PLATFORM['detached']}

def _runnable(path):
    return _guarded('stat', _OS_VALUE, lambda: os.path.isfile(path) & os.access(path, os.X_OK), False, path=repr(path))

# 判斷：claude 在哪裡，照順序第一個真的是可執行檔的算：環境的 CLAUDE_CODE_EXECPATH（Claude Code 放在 hook 環境裡的、正在跑的那一個）、PATH、已知的安裝位置；都不是就照名字找
def claude_executable():
    spots = [environ(E['claude_env']), shaped(shutil.which(E['claude_name']), ''), *map(os.path.expanduser, E['claude_known'])]
    return next(filter(_runnable, filter(None, spots)), E['claude_name'])

def _executable(command):
    # <remarks>外部依賴缺陷：Windows 上用 npm 裝的 claude 是 claude.cmd，不給完整路徑啟動不了；shutil.which 照 PATHEXT 找得到它</remarks>
    return shutil.which(command[0])

def run(command, cwd, input_text, timeout, env):
    # 跑一個外部程式等它結束：{'code', 'stdout', 'timeout'}；跑不起來是 code -1、stdout 空的；超過時間另外標 timeout（分得出「太久」和「根本跑不起來」）
    # <remarks>外部依賴缺陷：程式沒裝、資料夾不存在時 subprocess 只會丟 OSError，超過時間丟 TimeoutExpired</remarks>
    def finished():
        done = subprocess.run(list(command), executable=_executable(command), cwd=cwd, input=input_text, timeout=timeout, env=env, capture_output=True,
                              text=True, encoding='utf-8', errors='replace', **PLATFORM['hidden'])
        return {'code': done.returncode, 'stdout': done.stdout, 'timeout': False}
    timed = lambda: _guarded('timeout', (subprocess.TimeoutExpired,), finished, {'code': -1, 'stdout': '', 'timeout': True}, command=command[0])
    return _guarded('run', (OSError, subprocess.SubprocessError, ValueError), timed, {'code': -1, 'stdout': '', 'timeout': False}, command=command[0])

def spawn_detached(command, cwd):
    # 開一個跟這次 hook、Claude Code 都脫鉤的程式，不等它；回有沒有開成
    # <remarks>外部依賴缺陷：程式不能執行時 subprocess.Popen 只會丟例外</remarks>
    return _guarded('spawn', _OS_VALUE, lambda: bool(subprocess.Popen(list(command), cwd=cwd, **SPAWN)), False, command=command[0])

# ---- 資料庫 ----
def sqlite_open(path):
    # 開知識資料庫的一條連線：自己控制交易、WAL、外鍵、busy_timeout；查出來的列可以用欄位名字拿
    # <remarks>外部依賴缺陷：資料夾不存在時 sqlite3 只會丟例外，所以先建資料夾</remarks>
    pathlib.Path(path).parent.mkdir(parents=True, exist_ok=True)
    connection = sqlite3.connect(os.fspath(path), timeout=E['sqlite_busy_ms'] / 1000, isolation_level=None)
    connection.row_factory = sqlite3.Row
    [connection.execute(pragma) for pragma in ('PRAGMA busy_timeout=%d' % E['sqlite_busy_ms'], 'PRAGMA foreign_keys=ON', 'PRAGMA journal_mode=WAL', 'PRAGMA synchronous=NORMAL')]
    return connection

def sqlite(call, fallback):
    # 一件要用資料庫的事（一個 hook、一次 MCP 工具、一輪背景工作）的最外層：資料庫出錯就記一筆、交回 fallback
    # <remarks>外部依賴缺陷：資料庫被鎖超過 busy_timeout、檔案壞掉、磁碟滿時 sqlite3 只會丟 sqlite3.Error；資料夾建不了丟 OSError</remarks>
    return _guarded('sqlite', (sqlite3.Error, OSError), call, fallback)

def refused(call):
    # 寫一筆可能被資料庫限制擋下的資料：寫成回 ''，被擋回資料庫給的原因（例：CHECK constraint failed: subject_length）
    # <remarks>外部依賴缺陷：sqlite3 遇到限制不合（CHECK、UNIQUE、外鍵、觸發器的 RAISE）只會丟 IntegrityError，沒有回傳結果的版本</remarks>
    caught = _Caught(sqlite3.IntegrityError)
    with caught:
        call()
        return ''
    return str(caught.error)

def blocked(reason):
    # 停下這件事（一個 hook、一次背景工作）：丟出資料庫的錯，由最外層的 sqlite() 記一筆、交回什麼都不做的結果
    raise sqlite3.IntegrityError(reason)

def _copy_db(source, target):
    # 用 SQLite 的 backup API 把資料庫 source（連線）整份複製到 target：先寫到暫存檔，做完才換成 target，所以 target 在就代表是完整的一份
    # （WAL 裡還沒寫回的也帶得到）
    path = pathlib.Path(target)
    path.parent.mkdir(parents=True, exist_ok=True)
    # 暫存檔每支程式一個名字（兩支同時做也不會互相刪掉）；換上去時已經有了就不蓋掉：先做好的那一份留著（例：兩支同時升級，
    # 後面那支做備份時資料庫可能已經被前面那支升好了，不能讓它蓋掉升級前的備份）
    temporary = path.with_name('%s.%d.tmp' % (path.name, os.getpid()))
    temporary.unlink(missing_ok=True)
    copy = sqlite3.connect(os.fspath(temporary))
    source.backup(copy)
    copy.close()
    with contextlib.suppress(FileExistsError):
        PLATFORM['place'](temporary, path)
    temporary.unlink(missing_ok=True)
    return True

def backup(connection, target):
    # 把整個資料庫複製到 target；回有沒有成功
    # <remarks>外部依賴缺陷：磁碟滿、沒有權限只會丟 sqlite3.Error 或 OSError</remarks>
    return _guarded('backup', (sqlite3.Error, OSError), lambda: _copy_db(connection, target), False, target=str(target))

def _count(connection):
    return connection.execute('SELECT count(*) FROM knowledge').fetchone()[0]

def adopt(source, target):
    # 舊版的資料資料夾 source（例：ssot-hardskill）整份複製到 target（例：ssot-nginx）：資料庫最後才換上去（見 _copy_db），其他檔照原樣；
    # 換上去後兩邊的筆數要一樣，不一樣就把剛換上去的刪掉（這次不算搬好，source 還在，下次再搬）；source 不動，搬好後由 db 刪
    # <remarks>外部依賴缺陷：磁碟滿、沒有權限、檔案被鎖只會丟 sqlite3.Error 或 OSError</remarks>
    def copied():
        database = pathlib.Path(target) / 'knowledge.db'
        pathlib.Path(target).mkdir(parents=True, exist_ok=True)
        shutil.copytree(source, target, dirs_exist_ok=True, ignore=shutil.ignore_patterns('knowledge.db', 'knowledge.db-wal', 'knowledge.db-shm', '*.tmp'))
        old = sqlite3.connect(os.fspath(pathlib.Path(source) / 'knowledge.db'))
        _copy_db(old, database)
        new = sqlite3.connect(os.fspath(database))
        same = _count(old) == _count(new)
        old.close()
        new.close()
        # 判斷：筆數對不對得上 → 留著、或刪掉剛換上去的
        {True: lambda: None, False: lambda: database.unlink(missing_ok=True)}[same]()
        return same
    done = _guarded('adopt', (sqlite3.Error, OSError), copied, False, source=str(source))
    log('adopt', source=str(source), done=done)
    return done

def remove_tree(path):
    # 刪掉一整個資料夾（舊版留下的）；回有沒有刪掉
    # <remarks>外部依賴缺陷：沒有權限、檔案被占用（Windows）只會丟 OSError</remarks>
    done = _guarded('remove_tree', _OS, lambda: (shutil.rmtree(path), True)[1], False, path=str(path))
    log('tidy', path=str(path), done=done)
    return done

def mtime(path):
    # 檔案最後修改的時間（秒）；拿不到是 0
    # <remarks>外部依賴缺陷：檔案不在、沒有權限只會丟 OSError</remarks>
    return _guarded('stat', _OS_VALUE, lambda: os.path.getmtime(path), 0.0, path=str(path))

def glob(folder, pattern):
    # 資料夾底下符合 pattern 的檔（排好）；資料夾不在是空的
    # <remarks>外部依賴缺陷：沒有權限只會丟 OSError</remarks>
    return _guarded('glob', _OS, lambda: sorted(pathlib.Path(folder).glob(pattern)), [], folder=str(folder))

def today():
    # 今天的日期（本機時間，YYYY-MM-DD）
    return datetime.date.today().isoformat()
