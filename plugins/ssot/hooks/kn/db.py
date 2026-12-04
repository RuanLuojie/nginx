# 知識資料庫（DATA/knowledge.db）：建表、升級，和 hook、背景工作、MCP 工具共用的每一句 SQL；讀取只查 vw_knowledge，寫入只新增發生過的事
import itertools, json, re, unicodedata

from . import edge, text

PATH = text.DATA / 'knowledge.db'
DB = text.ROOT / 'db'
KINDS = text.config['kinds']
KIND_LIST = json.dumps(KINDS)

def _script(name):
    # 一支 .sql 照它裡面寫的 .read 順序串成一支
    return '\n'.join((DB / part).read_text(encoding='utf-8') for part in re.findall(r'^\.read (\S+)', (DB / name).read_text(encoding='utf-8'), re.M))

def _create(connection):
    # 新的資料庫：照 db/init.sql 的順序建
    connection.executescript(_script('init.sql'))

def _committed(connection, reason):
    connection.execute('COMMIT')
    connection.execute('PRAGMA foreign_keys=ON')

def _rolled_back(connection, reason):
    # 重建被擋下：交易退回，舊的資料庫不動。判斷：是不是別支已經先升好了 → 沒事；其他（例：筆數對不上）→ 丟出去，這次什麼都不做
    connection.execute('ROLLBACK')
    connection.execute('PRAGMA foreign_keys=ON')
    {True: lambda: None, False: lambda: edge.blocked(reason)}['already_upgraded' in reason]()

def _ran(connection, script):
    # 照一支升級的 sql 搶寫入鎖、改結構、搬資料、核對筆數、標成新版本（都還在同一個交易裡），再一起寫進去
    reason = edge.refused(lambda: connection.executescript(_script(script)))
    # 判斷：這一步有沒有被擋下 → 寫進去、或退回
    {True: _committed, False: _rolled_back}[reason == ''](connection, reason)

def _step(connection, target, script):
    # 升到第 target 版的一步：先備份，備份做成了才改。升級前的備份每一步只做一次：已經有了就不再做，
    # 因為那時資料庫還沒被升過這一步（升好了就不會再走到這裡），不能被之後的檔蓋掉
    backup = text.DATA / 'backup' / ('knowledge-before-v%d.db' % target)
    saved = {True: lambda: True, False: lambda: edge.backup(connection, backup)}[edge.exists(backup)]()
    # 判斷：備份有沒有做成 → 做這一步、或停下（不備份就不改結構）
    {True: lambda: _ran(connection, script), False: lambda: edge.blocked('backup_before_upgrade_failed')}[saved]()

# 存放方式有改的每一步：升到第幾版、照哪一支 sql。舊版從它現在的版本開始，照順序做到最新，跨好幾版也一樣
#   第 5 版：第 1～4 版重建表、搬資料（db/upgrade.sql）
#   第 6 版：切好的詞改成一個詞一列、加照詞找知識的索引（db/upgrade-6.sql）
#   第 7 版：改成只存發生過的事，知識分專案（db/upgrade-7.sql）
STEPS = [(5, 'upgrade.sql'), (6, 'upgrade-6.sql'), (7, 'upgrade-7.sql')]
VERSION = STEPS[-1][0]

def _stepped(connection, version):
    [_step(connection, target, script) for target, script in filter(lambda step: step[0] > version, STEPS)]

def _upgrade(connection, version):
    # 判斷：資料庫現在是第幾版 → 新的直接照 init.sql 建成最新版；舊的從它的版本照順序做每一步
    {0: lambda connection, version: _create(connection)}.get(version, _stepped)(connection, version)
    connection.execute('PRAGMA user_version=%d' % VERSION)
    return VERSION

# 判斷：資料庫是不是最新版 → 不動、或升上來
LEVELS = {True: lambda connection, version: version, False: _upgrade}

# 舊版留下的資料資料夾：Claude Code 照「外掛名-市集名」開資料資料夾，外掛或市集改名後，新的資料夾是空的、知識還在舊的。
# FORMER 是這個外掛以前用過的（新的在前），知識從找得到的第一個搬過來；REPLACED 是被這個外掛取代掉的外掛的，裡面的東西不是知識、不搬
FORMER = [text.DATA.parent / name for name in text.config['edge']['former_folders']]
REPLACED = [text.DATA.parent / name for name in text.config['edge']['replaced_folders']]

def _adopt():
    # 新的資料夾還沒有資料庫、舊的有：整份複製過來一次，筆數對得上才算搬好（對不上就不留，下次再搬）。
    # 複製是先寫到暫存檔、做完才換成 knowledge.db，所以 knowledge.db 在就代表已經搬完整；回這次有沒有出錯
    found = list(filter(lambda folder: edge.exists(folder / 'knowledge.db'), FORMER))[:1]
    return all([edge.adopt(folder, PATH.parent) for folder in found[:int(not edge.exists(PATH))]])

def _tidy():
    # 新的資料庫開好、升好了：舊版留下的資料夾（FORMER、REPLACED）都刪掉，使用者電腦上不留更新的垃圾；
    # 現在用的這個資料夾不刪（例：還在用舊市集名裝的人，資料夾就是 FORMER 裡的那一個）。刪不掉（例：檔案被占用）下次再刪
    here = edge.normalized_path(PATH.parent)
    [edge.remove_tree(folder) for folder in filter(lambda folder: edge.normalized_path(folder) != here, filter(edge.exists, [*FORMER, *REPLACED]))]

# 每條連線現在是哪段對話、哪個專案：vw_knowledge 只給這個專案的知識（ssot_project()），寫知識時記是這段對話寫的。
# 連線開好時是空的（什麼知識都看不到），由 enter 設好
_HERE = {}

def _here(connection):
    return _HERE.setdefault(id(connection), {'session': '', 'project': ''})

def _who(connection):
    # 寫知識的這段對話（沒有對話時存成 NULL）
    return {'': None}.get(_here(connection)['session'], _here(connection)['session'])

def connect():
    # 開一條連線；版本比程式舊就升上來，再清掉舊版留下的資料夾。判斷：從舊資料夾搬資料有沒有出錯 → 照常開、或停下（不開新的空資料庫，下次再搬）
    {True: lambda: None, False: lambda: edge.blocked('adopt_failed')}[_adopt()]()
    connection = edge.sqlite_open(PATH)
    _HERE[id(connection)] = {'session': '', 'project': ''}
    connection.create_function('ssot_project', 0, lambda: _here(connection)['project'])
    version = connection.execute('PRAGMA user_version').fetchone()[0]
    LEVELS[version >= VERSION](connection, version)
    _tidy()
    return connection

def enter(connection, session, folder):
    # 這條連線之後做的事屬於哪段對話、哪個專案。這段對話第一次來時記下它的資料夾（之後再來不換）；
    # 專案是這段對話記下的資料夾，沒有對話（MCP 工具收不到）或還沒記下時用 folder
    found = edge.normalized_path(folder) * bool(folder)
    at = edge.now()
    [connection.execute("INSERT OR IGNORE INTO knowledge (type, session_key, path, created_at, updated_at) VALUES ('session', ?, ?, ?, ?)", (session, found, at, at))
     for _ in filter(all, [(session, found)])]
    recorded = [row[0] for row in connection.execute("SELECT path FROM vw_knowledge WHERE type = 'session' AND session_key = ?", (session,))]
    _HERE[id(connection)] = {'session': session, 'project': next(iter(recorded), found)}
    return _HERE[id(connection)]['project']

def rows(cursor):
    return [dict(row) for row in cursor]

def name(value):
    # 名稱的固定寫法：Unicode NFKC、去掉前後空白（全形英數字、多打的空白都視為同一個名稱）
    return unicodedata.normalize('NFKC', value).strip()

# ---- 讀 ----
def items(connection, ids):
    # 這些編號的知識（現在那一版；不是這個專案的知識、刪掉的、不是知識的編號不回），照給的順序
    found = {row['id']: row for row in rows(connection.execute('''SELECT * FROM vw_knowledge WHERE type IN (SELECT value FROM json_each(?))
        AND id IN (SELECT value FROM json_each(?))''', (KIND_LIST, json.dumps(list(ids)))))}
    return list(map(found.get, filter(found.__contains__, dict.fromkeys(ids))))

def named(connection, subjects):
    # 這些對象底下的每一條知識（名稱照 name() 正規化、英文不分大小寫）
    return rows(connection.execute('''SELECT * FROM vw_knowledge WHERE type IN (SELECT value FROM json_each(?))
        AND subject COLLATE NOCASE IN (SELECT value FROM json_each(?)) ORDER BY subject COLLATE NOCASE, aspect COLLATE NOCASE''',
        (KIND_LIST, json.dumps([name(subject) for subject in subjects]))))

def same_name(connection, subject, aspect):
    # 名稱一樣的那一條（新建時撞到同名，重試要給它看）
    return rows(connection.execute('''SELECT * FROM vw_knowledge WHERE type IN (SELECT value FROM json_each(?))
        AND subject = ? COLLATE NOCASE AND aspect = ? COLLATE NOCASE''', (KIND_LIST, name(subject), name(aspect))))

def bound(connection, paths):
    # 綁在這些檔案上的知識的編號
    return [row['item_id'] for row in connection.execute('''SELECT DISTINCT item_id FROM vw_knowledge WHERE type = 'file'
        AND path IN (SELECT value FROM json_each(?)) ORDER BY item_id''', (json.dumps(list(paths)),))]

def reach(row):
    # 這條往下追 uses 追得到的每一個編號，一路追到底（近的在前）
    return [hop['id'] for hop in json.loads(row['reach'])]

def with_reach(connection, base):
    # 這些知識，加上它們一路往下追用到的；每條只出現一次，原本的在前
    extra = [key for row in base for key in reach(row)]
    return items(connection, [*(row['id'] for row in base), *extra])

# ---- 自動給過的紀錄 ----
def add_context(connection, key, path):
    # 這段對話的上下文重新開始：之前記的 given 都不算了；順便記下對話檔在哪（整理和補整理要讀它；沒有就是 NULL）
    at = edge.now()
    connection.execute("INSERT INTO knowledge (type, session_key, path, created_at, updated_at) VALUES ('context', ?, nullif(?, ''), ?, ?)", (key, path, at, at))

def add_given(connection, key, given):
    at = edge.now()
    connection.executemany("INSERT INTO knowledge (type, item_id, session_key, version, created_at, updated_at) VALUES ('given', ?, ?, ?, ?, ?)",
                           [(row['id'], key, row['version'], at, at) for row in given])

def prune(connection, days):
    # 超過 days 天的給過紀錄、整理的開始、延長、結束、沒寫成的那幾塊刪掉（Claude Code 的對話檔預設也只留這麼久）；
    # 寫成的那幾塊（蓋到哪幾列）、每段對話的資料夾、每段對話最後一列 context（記對話檔在哪）留著：舊對話再打開時，只整理還沒寫成的地方。
    # 程式算的切好的詞，不是現在那一版的（知識改寫過、刪掉了）也刪掉
    connection.execute('''DELETE FROM knowledge WHERE created_at < ? AND (type IN ('given', 'start', 'renew', 'end')
        OR (type = 'piece' AND outcome IN ('refused', 'failed'))
        OR (type = 'context' AND id NOT IN (SELECT max(id) FROM knowledge WHERE type = 'context' GROUP BY session_key)))''', (edge.now() - days * 86400000,))
    connection.execute('''DELETE FROM knowledge WHERE type = 'terms' AND item_id IN (SELECT k.id FROM knowledge k WHERE k.type IN ('fact', 'decision', 'preference')
        AND k.version < (SELECT max(x.version) FROM knowledge x WHERE x.type IN ('fact', 'decision', 'preference', 'removed') AND coalesce(x.item_id, x.id) = coalesce(k.item_id, k.id)))''')

# ---- 整理紀錄：一段對話一次一次整理，每一次有開始、延長、整理完的每一塊、結束 ----
def _attempt(connection, session):
    # 這段對話的下一次是第幾次（用最大的加 1，不用數幾筆：清過舊紀錄後，數出來的會跟還在的撞號）
    return connection.execute("SELECT coalesce(max(attempt), 0) + 1 FROM vw_knowledge WHERE type IN ('start', 'piece') AND session_key = ?", (session,)).fetchone()[0]

def add_job(connection, session, path, start, end):
    # 開始整理這段對話從 start 到 end（不含）這一段；這段對話還有沒結束、沒過時限的整理，搶不到，回 0；搶到回這是第幾次
    at = edge.now()
    attempt = _attempt(connection, session)
    reason = edge.refused(lambda: connection.execute('''INSERT INTO knowledge (type, session_key, path, start_line, end_line, attempt, deadline, created_at, updated_at)
        VALUES ('start', ?, ?, ?, ?, ?, ?, ?, ?)''', (session, path, start, end, attempt, at + text.LIMITS['job_timeout_ms'], at, at)))
    return attempt * (reason == '')

def renew(connection, session, attempt):
    # 要問背景 AI 之前延長這次整理的時限（一段切成好幾塊時，每一塊都要問）；被別支接手了回被擋的原因，沒事回 ''
    at = edge.now()
    return edge.refused(lambda: connection.execute("INSERT INTO knowledge (type, session_key, attempt, deadline, created_at, updated_at) VALUES ('renew', ?, ?, ?, ?, ?)",
                                                   (session, attempt, at + text.LIMITS['job_timeout_ms'], at, at)))

def add_piece(connection, session, path, start, end, attempt, outcome, reason):
    # 這次整理完的一塊和它的結果；被別支接手了回被擋的原因，沒事回 ''
    at = edge.now()
    return edge.refused(lambda: connection.execute('''INSERT INTO knowledge (type, session_key, path, start_line, end_line, attempt, outcome, reason, created_at, updated_at)
        VALUES ('piece', ?, ?, ?, ?, ?, ?, nullif(?, ''), ?, ?)''', (session, path, start, end, attempt, outcome, reason, at, at)))

def end_job(connection, session, attempt):
    # 這次整理結束；被別支接手了回被擋的原因，沒事回 ''
    at = edge.now()
    return edge.refused(lambda: connection.execute("INSERT INTO knowledge (type, session_key, attempt, created_at, updated_at) VALUES ('end', ?, ?, ?, ?)",
                                                   (session, attempt, at, at)))

def unplaced(connection, session):
    # 從舊版搬來、還沒對上對話檔列數的整理：{那一輪的編號: 紀錄的編號}
    return dict(connection.execute("SELECT prompt_id, id FROM vw_knowledge WHERE type = 'piece' AND unplaced AND session_key = ?", (session,)).fetchall())

def place(connection, session, path, prompt, start, end):
    # 舊版整理完的那一輪對上對話檔的列數：記一塊寫成的，之後它就跟新版寫成的一塊一樣，蓋到那幾列
    at = edge.now()
    connection.execute('''INSERT INTO knowledge (type, session_key, path, start_line, end_line, prompt_id, outcome, created_at, updated_at)
        VALUES ('piece', ?, ?, ?, ?, ?, 'done', ?, ?)''', (session, path, start, end, prompt, at, at))

def running(connection, session):
    # 這段對話還沒結束的整理（沒有就是空的）；每一列的 stuck 是過了時限沒有
    return rows(connection.execute("SELECT * FROM vw_knowledge WHERE type = 'start' AND NOT ended AND session_key = ?", (session,)))

def covered(connection, session):
    # 這段對話寫成的每一塊蓋到的列：[(開始, 結束)]，照開始排
    return [tuple(row) for row in connection.execute("SELECT start_line, end_line FROM vw_knowledge WHERE covered AND session_key = ? ORDER BY start_line, end_line", (session,))]

def gaps(spans, total):
    # 0 到 total（不含）裡還沒被蓋到的地方：[(開始, 結束)]
    edges = sorted(spans)
    reach = list(itertools.accumulate((end for start, end in edges), max, initial=0))
    holes = [(reach[at], start) for at, (start, end) in enumerate(edges)] + [(reach[-1], total)]
    return [(start, min(end, total)) for start, end in filter(lambda hole: hole[0] < min(hole[1], total), holes)]

def organized_until(connection, session):
    # 這段對話從頭開始連續寫成到第幾列（不含）；還沒整理過是 0
    return next(iter(gaps(covered(connection, session), 1 << 62)), (0,))[0]

def known_sessions(connection):
    # 裝好之後開過、記得對話檔在哪的每一段對話：[(session_id, 對話檔)]，新的在前
    return [tuple(row) for row in connection.execute('''SELECT session_key, path FROM vw_knowledge WHERE type = 'context' AND path IS NOT NULL
        GROUP BY session_key ORDER BY max(id) DESC''')]

# ---- 寫知識：每次寫一版（新增是第 1 版，改寫是看過的那一版加 1），連同這一版用到的、綁的檔、關鍵詞、說法；刪除寫一列 removed。
# op 已經在入口整理過：名稱正規化、沒給的欄是 None；每一句都可能被資料庫限制擋下，由呼叫的一方包在 edge.refused 裡 ----
FIELDS = ('type', 'subject', 'aspect', 'content', 'reason')

def cues(connection, ids):
    # 這些知識的關鍵詞和說法：{編號: [字, …]}
    found = {}
    for item_id, content in connection.execute("SELECT item_id, content FROM vw_knowledge WHERE type IN ('keyword', 'say') AND item_id IN (SELECT value FROM json_each(?)) ORDER BY id", (json.dumps(list(ids)),)):
        found.setdefault(item_id, []).append(content)
    return found

def _kept(connection, base, kind):
    # 改寫時沒給的那一份，照現在那一版帶過來
    found = {'uses': lambda: json.loads(base['uses_ids']), 'file': lambda: json.loads(base['paths']),
             'keyword': lambda: [content for (content,) in connection.execute("SELECT content FROM vw_knowledge WHERE type = 'keyword' AND item_id = ? ORDER BY id", (base['id'],))],
             'say': lambda: [content for (content,) in connection.execute("SELECT content FROM vw_knowledge WHERE type = 'say' AND item_id = ? ORDER BY id", (base['id'],))]}
    return found[kind]()

# 判斷：一份掛在這一版上的有沒有給 → 照給的、或照現在那一版（新增時沒有現在那一版，就是空的）
def _part(connection, base, kind, given):
    return {(True, True): lambda: given, (True, False): lambda: given, (False, True): lambda: _kept(connection, base, kind), (False, False): lambda: []}[(given is not None, bool(base))]()

def write(connection, op, base, uses=None, files=None, keywords=None, says=None):
    # 寫一版：base 是現在那一版（vw_knowledge 的一列；新增是 None）。回那一條的編號
    at = edge.now()
    who = _who(connection)
    now = next(filter(None, [base]), {})
    values = {key: next(filter(lambda value: value is not None, [op.get(key), now.get(key)]), None) for key in FIELDS}
    # 掛的東西先照現在那一版算好（寫進新的一版之後，現在那一版就變成新的了）
    parts = {'uses': uses, 'file': files, 'keyword': keywords, 'say': says}
    found = {kind: list(dict.fromkeys(_part(connection, base, kind, given))) for kind, given in parts.items()}
    row = connection.execute('''INSERT INTO knowledge (type, subject, aspect, content, reason, version, item_id, session_key, created_at, updated_at)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)''', (*(values[key] for key in FIELDS), op['version'] * bool(base) + 1, now.get('id'), who, at, at)).lastrowid
    connection.executemany("INSERT INTO knowledge (type, item_id, target_id, created_at, updated_at) VALUES ('uses', ?, ?, ?, ?)", [(row, target, at, at) for target in found['uses']])
    connection.executemany("INSERT INTO knowledge (type, item_id, path, created_at, updated_at) VALUES ('file', ?, ?, ?, ?)", [(row, path, at, at) for path in found['file']])
    connection.executemany('INSERT INTO knowledge (type, item_id, content, created_at, updated_at) VALUES (?, ?, ?, ?, ?)',
                           [(kind, row, cue, at, at) for kind in ('keyword', 'say') for cue in filter(None, map(str.strip, found[kind]))])
    return next(filter(None, [now.get('id'), row]))

def insert_item(connection, op):
    return write(connection, op, None)

def update_item(connection, op, **parts):
    # 改寫：沒給的欄（None）、沒給的那一份掛的東西維持原樣；看過的版本不是現在的（別的對話先改了）被擋下
    found = items(connection, [op['id']])
    # 判斷：這條現在還看得到嗎（不是這個專案的、刪掉的、不是知識的都看不到）→ 寫新的一版、或當成版本對不上擋下
    return {True: lambda: write(connection, op, found[0], **parts), False: lambda: edge.blocked('version')}[bool(found)]()

def delete_item(connection, item_id, version):
    # 刪一條：寫一列 removed（第幾版是看過的那一版加 1）；版本不對、還被別條用到時被擋下
    at = edge.now()
    connection.execute("INSERT INTO knowledge (type, item_id, version, session_key, created_at, updated_at) VALUES ('removed', ?, ?, ?, ?, ?)",
                       (item_id, version + 1, _who(connection), at, at))

def _again(connection, item_id, **parts):
    # 同一條再寫一版，只換掉給的那一份
    base = items(connection, [item_id])[0]
    return write(connection, {'version': base['version']}, base, **parts)

def set_uses(connection, item_id, targets):
    return _again(connection, item_id, uses=targets)

def set_files(connection, item_id, paths):
    return _again(connection, item_id, files=paths)

def set_cues(connection, item_id, kind, found):
    return _again(connection, item_id, **{{'keyword': 'keywords', 'say': 'says'}[kind]: found})

# ---- 找知識用的：東西的叫法、關鍵詞、切好的詞 ----
def add_names(connection, subject, aliases):
    # 這個東西多了這些叫法（這段對話已經寫過的不重複）
    at = edge.now()
    connection.executemany("INSERT OR IGNORE INTO knowledge (type, subject, content, session_key, created_at, updated_at) VALUES ('name', ?, ?, ?, ?, ?)",
                           [(subject, alias, _who(connection), at, at) for alias in dict.fromkeys(filter(None, map(name, aliases)))])

def aliases(connection):
    # 每個東西的叫法：[(叫法, 東西)]，東西本身的名稱也算一個叫法
    named = connection.execute("SELECT DISTINCT content, subject FROM vw_knowledge WHERE type = 'name'").fetchall()
    subjects = connection.execute('SELECT DISTINCT subject, subject FROM vw_knowledge WHERE type IN (SELECT value FROM json_each(?))', (KIND_LIST,)).fetchall()
    return [tuple(row) for row in [*named, *subjects]]

def keywords(connection):
    return [row[0] for row in connection.execute("SELECT DISTINCT content FROM vw_knowledge WHERE type = 'keyword'")]

def to_cut(connection, stamp):
    # 要切詞的知識：還沒切過的、內容改了的（版本不一樣）、詞表變了的（指紋不一樣）
    return rows(connection.execute('''SELECT k.id, k.row_id, k.aspect, k.content, k.version FROM vw_knowledge k WHERE k.type IN (SELECT value FROM json_each(?))
        AND NOT EXISTS (SELECT 1 FROM knowledge t WHERE t.type = 'terms' AND t.item_id = k.row_id AND t.reason = ?) ORDER BY k.id''', (KIND_LIST, stamp)))

def never_cut(connection):
    # 一次都還沒切過的知識（剛寫進來的一版）
    return rows(connection.execute('''SELECT k.id, k.row_id, k.aspect, k.content, k.version FROM vw_knowledge k WHERE k.type IN (SELECT value FROM json_each(?))
        AND NOT EXISTS (SELECT 1 FROM knowledge t WHERE t.type = 'terms' AND t.item_id = k.row_id) ORDER BY k.id''', (KIND_LIST,)))

def set_terms(connection, row_id, version, stamp, terms):
    # 一版切好的詞整份換掉（切好的詞是程式算的，不是發生過的事，可以換）：一個詞一列；一個詞都沒有就存一列空的，表示切過了。
    # 刪舊的和寫新的在同一個交易裡：背景工作和你送出的一句話同時切同一版時，後到的要等先到的寫完才開始，兩邊的詞不會疊在一起
    at = edge.now()
    words = [*sorted(set(terms)), *[''][:int(not terms)]]
    connection.execute('BEGIN IMMEDIATE')
    connection.execute("DELETE FROM knowledge WHERE type = 'terms' AND item_id = ?", (row_id,))
    connection.executemany("INSERT INTO knowledge (type, item_id, version, reason, content, created_at, updated_at) VALUES ('terms', ?, ?, ?, ?, ?, ?)",
                           [(row_id, version, stamp, word, at, at) for word in words])
    connection.execute('COMMIT')

def holders(connection, words):
    # 含有這些詞的知識：{編號: {它有的那幾個詞}}；照索引找，只碰含有這些詞的知識
    found = {}
    for item_id, word in connection.execute("SELECT item_id, content FROM vw_knowledge WHERE type = 'terms' AND content IN (SELECT value FROM json_each(?))",
                                            (json.dumps(sorted(words)),)):
        found.setdefault(item_id, set()).add(word)
    return found

def members(connection, subjects):
    # 這些東西底下的每一條知識：{編號: 東西}
    return dict(connection.execute('SELECT id, subject FROM vw_knowledge WHERE type IN (SELECT value FROM json_each(?)) AND subject IN (SELECT value FROM json_each(?))',
                                   (KIND_LIST, json.dumps(sorted(subjects)))).fetchall())

def item_count(connection):
    return connection.execute('SELECT count(*) FROM vw_knowledge WHERE type IN (SELECT value FROM json_each(?))', (KIND_LIST,)).fetchone()[0]
