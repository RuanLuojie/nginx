# 知識資料庫（DATA/knowledge.db）：建表、升級，和 hook、背景工作、MCP 工具共用的每一句 SQL；讀取只查 vw_knowledge，寫入走表
import json, math, re, unicodedata

from . import edge, text

PATH = text.DATA / 'knowledge.db'
DB = text.ROOT / 'db'
KINDS = text.config['kinds']
KIND_LIST = json.dumps(KINDS)
VERSION = 4

def _create(connection):
    # 照 db/init.sql 寫的順序跑每一支結構檔
    [connection.executescript((DB / name).read_text(encoding='utf-8')) for name in re.findall(r'^\.read (\S+)', (DB / 'init.sql').read_text(encoding='utf-8'), re.M)]

def _script(name):
    # 一支 .sql 照它裡面寫的 .read 順序串成一支（升級要在同一個交易裡跑完）
    return '\n'.join((DB / part).read_text(encoding='utf-8') for part in re.findall(r'^\.read (\S+)', (DB / name).read_text(encoding='utf-8'), re.M))

def _rebuild(after):
    # 表上的 CHECK 要改時，照 db/upgrade-<after>.sql 重建表；先備份。第 3 版多了找知識用的 name、keyword、say、terms，第 4 版多了 told
    def step(connection):
        edge.backup(connection, text.DATA / 'backup' / ('knowledge-before-v%d.db' % after))
        connection.executescript(_script('upgrade-%d.sql' % after))
    return step

def _add_index(connection):
    # 第 1 版 → 第 2 版：加上找知識用的全文索引，並補上已經有的知識；先備份
    edge.backup(connection, text.DATA / 'backup' / 'knowledge-before-v2.db')
    connection.executescript((DB / 'knowledge_fts.sql').read_text(encoding='utf-8'))

# 判斷 D1：資料庫現在是第幾版 → 做什麼、做完是第幾版。新的資料庫直接建成最新版；之後每加一版，在這裡加一列，做之前先備份（SQL_Design：收不回來的改動先備份）
UPGRADES = {0: (_create, VERSION), 1: (_add_index, 2), 2: (_rebuild(3), 3), 3: (_rebuild(4), 4)}

def _upgrade(connection, version):
    step, after = UPGRADES[version]  # 判斷用 D1
    step(connection)
    connection.execute('PRAGMA user_version=%d' % after)
    return after

# 判斷 D3：資料庫是不是最新版 → 不動、或升一版
LEVELS = {True: lambda connection, version: version, False: _upgrade}

# ---- 切段：中文每兩個字一段（前後重疊）、英文數字一個字一段（轉小寫）；一個字的中文、一個字母的英文不算 ----
# 中日韓文字（含日文假名、韓文）連在一起的一串，或連在一起的英文數字
PIECES = re.compile(r'[\u3040-\u30ff\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff\uac00-\ud7af]+|[a-z0-9]+')
WIDE = re.compile(r'[\u3040-\u30ff\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff\uac00-\ud7af]')

# 判斷 D2：一串是中日韓文字還是英文數字 → 每兩個字一段、或整串一段
SPLITS = {True: lambda piece: [piece[at:at + 2] for at in range(len(piece) - 1)], False: lambda piece: [piece][:len(piece) // 2]}

def grams(value):
    # 一段字切成的段（不重複、照出現順序）；Unicode NFKC、轉小寫後再切
    pieces = PIECES.findall(unicodedata.normalize('NFKC', str(value)).lower())
    return list(dict.fromkeys(gram for piece in pieces for gram in SPLITS[bool(WIDE.match(piece))](piece)))  # 判斷用 D2

# 改名前的資料資料夾：Claude Code 照外掛的 name 開資料資料夾（name-市集），knowledge 改名成 ssot 後，新的資料夾是空的、舊的知識還在舊資料夾
FORMER = [text.DATA.parent / (name + text.DATA.name[len(text.config['edge']['plugin_name']):]) for name in text.config['edge']['former_names']]

def _adopt():
    # 新的資料夾還沒有資料庫、舊的有：整份複製過來一次（舊的不動，使用者確認沒問題再自己刪）；之後新的有了就不再做
    found = list(filter(lambda folder: edge.exists(folder / 'knowledge.db'), FORMER))[:1]
    [edge.adopt(folder, PATH.parent) for folder in found[:int(not edge.exists(PATH))]]

def connect():
    # 開一條連線（註冊切段函式給全文索引的觸發器用），版本比程式舊就照 UPGRADES 一版一版升上來
    _adopt()
    connection = edge.sqlite_open(PATH)
    connection.create_function('kn_grams', 1, lambda value: ' '.join(grams(value)), deterministic=True)
    version = connection.execute('PRAGMA user_version').fetchone()[0]
    for _ in range(VERSION):
        version = LEVELS[version >= VERSION](connection, version)  # 判斷用 D3
    return connection

def rows(cursor):
    return [dict(row) for row in cursor]

def name(value):
    # 名稱的固定寫法：Unicode NFKC、去掉前後空白（全形英數字、多打的空白都視為同一個名稱）
    return unicodedata.normalize('NFKC', value).strip()

# ---- 讀 ----
def items(connection, ids):
    # 這些編號的知識（不是知識的編號不回），照給的順序
    found = {row['id']: row for row in rows(connection.execute('''SELECT * FROM vw_knowledge WHERE type IN (SELECT value FROM json_each(?))
        AND id IN (SELECT value FROM json_each(?))''', (KIND_LIST, json.dumps(list(ids)))))}
    return list(map(found.get, filter(found.__contains__, dict.fromkeys(ids))))

def named(connection, subjects):
    # 這些對象底下的每一條知識（名稱照 name() 正規化、英文不分大小寫）
    return rows(connection.execute('''SELECT * FROM vw_knowledge WHERE type IN (SELECT value FROM json_each(?))
        AND subject COLLATE NOCASE IN (SELECT value FROM json_each(?)) ORDER BY subject COLLATE NOCASE, aspect COLLATE NOCASE''',
        (KIND_LIST, json.dumps([name(subject) for subject in subjects]))))

def same_name(connection, subject, aspect):
    # 名稱一樣的那一條（新建時撞到唯一限制，重試要給它看）
    return rows(connection.execute('''SELECT * FROM vw_knowledge WHERE type IN (SELECT value FROM json_each(?))
        AND subject = ? COLLATE NOCASE AND aspect = ? COLLATE NOCASE''', (KIND_LIST, name(subject), name(aspect))))

# 判斷 D4：這句話有沒有切出任何段 → 查全文索引、或什麼都沒對上（空的查詢 FTS5 會報錯）
SEARCHES = {True: lambda connection, query: connection.execute('SELECT rowid, grams FROM knowledge_fts WHERE knowledge_fts MATCH ?', (query,)).fetchall(),
            False: lambda connection, query: []}

def matched(connection, said):
    # 這句話對上的知識編號，分數高的在前。每一段的分數是 BM25 的 IDF：ln((N + V − n + 0.5) / (n + 0.5))，N 是知識總數、n 是有這一段的知識數、V 是 virtual_documents
    # （假設另外有 V 條知識不含這一段；只有一條知識時也算得出來）。出現在一半左右以上的知識裡的段（例：每一條都有的「知識」「系統」）分數小於等於 0，不算數：
    # 它分不出是哪一條，算進去就會每一句都對上全部知識，越用越多。一條知識的分數是它對上的、分數大於 0 的段加總；加總大於 0 才算對上
    wanted = grams(said)
    query = ' OR '.join('"%s"' % gram for gram in wanted)
    hits = SEARCHES[bool(wanted)](connection, query)  # 判斷用 D4
    total = connection.execute('SELECT count(*) FROM knowledge_fts').fetchone()[0] + text.config['matching']['virtual_documents']
    counts = dict(connection.execute('SELECT term, doc FROM knowledge_fts_vocab WHERE term IN (SELECT value FROM json_each(?))', (json.dumps(wanted),)).fetchall())
    weight = {gram: max(0.0, math.log((total - count + 0.5) / (count + 0.5))) for gram, count in counts.items()}
    scored = [(sum(weight.get(gram, 0.0) for gram in set(row[1].split()) & set(wanted)), row[0]) for row in hits]
    return [key for score, key in sorted(filter(lambda pair: pair[0] > 0, scored), key=lambda pair: (-pair[0], pair[1]))]

def bound(connection, paths):
    # 綁在這些檔案上的知識的編號
    return [row['item_id'] for row in connection.execute('''SELECT DISTINCT item_id FROM vw_knowledge WHERE type = 'file'
        AND path IN (SELECT value FROM json_each(?)) ORDER BY item_id''', (json.dumps(list(paths)),))]

def reach(row, depth):
    # 這條往下追 uses 追得到、在 depth 層以內的編號（近的在前）
    return [hop['id'] for hop in filter(lambda hop: hop['depth'] <= depth, json.loads(row['reach']))]

def with_reach(connection, base, depth):
    # 這些知識，加上它們往下追 depth 層用到的；每條只出現一次，原本的在前
    extra = [key for row in base for key in reach(row, depth)]
    return items(connection, [*(row['id'] for row in base), *extra])

# ---- 自動給過的紀錄 ----
def add_context(connection, key):
    # 這段對話的上下文重新開始：之前記的 given 都不算了
    at = edge.now()
    connection.execute("INSERT INTO knowledge (type, session_key, created_at, updated_at) VALUES ('context', ?, ?, ?)", (key, at, at))

def add_given(connection, key, given):
    at = edge.now()
    connection.executemany("INSERT INTO knowledge (type, item_id, session_key, version, created_at, updated_at) VALUES ('given', ?, ?, ?, ?, ?)",
                           [(row['id'], key, row['version'], at, at) for row in given])

def prune(connection, days):
    # given、context、job 超過 days 天的刪掉（Claude Code 的對話檔也只留這麼久）
    connection.execute("DELETE FROM knowledge WHERE type IN ('given', 'context', 'job') AND created_at < ?", (edge.now() - days * 86400000,))

# ---- 背景工作 ----
def add_job(connection, turn_key, attempt):
    # 這一輪第 attempt 次的背景工作；同一輪同一次已經有了（同一輪重複觸發）回 0
    at = edge.now()
    cursor = connection.execute('''INSERT OR IGNORE INTO knowledge (type, turn_key, attempt, deadline, created_at, updated_at)
        VALUES ('job', ?, ?, ?, ?, ?)''', (turn_key, attempt, at + text.LIMITS['job_timeout_ms'], at, at))
    return cursor.lastrowid * cursor.rowcount

def job(connection, job_id):
    return rows(connection.execute("SELECT * FROM vw_knowledge WHERE type = 'job' AND id = ?", (job_id,)))

def stuck(connection):
    # 過了時限還沒有結果的背景工作（每一輪只算最新的一次）
    return rows(connection.execute("SELECT * FROM vw_knowledge WHERE type = 'job' AND stuck ORDER BY id"))

def unshown_failures(connection, session):
    # 這段對話裡沒寫進知識庫、還沒告訴過這段對話的那幾輪（告訴過的記一列 told：item_id 是那一列 job）
    return rows(connection.execute('''SELECT * FROM vw_knowledge j WHERE j.type = 'job' AND j.outcome = 'failed' AND substr(j.turn_key, 1, length(?) + 1) = ? || '/'
        AND NOT EXISTS (SELECT 1 FROM knowledge t WHERE t.type = 'told' AND t.item_id = j.id AND t.session_key = ?) ORDER BY j.id''', (session, session, session)))

def add_shown(connection, key, job_ids):
    # 記下這幾輪的失敗已經告訴過這段對話，之後不再說
    at = edge.now()
    connection.executemany("INSERT OR IGNORE INTO knowledge (type, item_id, session_key, created_at, updated_at) VALUES ('told', ?, ?, ?, ?)",
                           [(job_id, key, at, at) for job_id in job_ids])

def finish(connection, job_id, outcome, reason):
    # reason：沒寫進去的項目和原因（空字串存成 NULL）
    connection.execute("UPDATE knowledge SET outcome = ?, reason = nullif(?, ''), updated_at = ? WHERE type = 'job' AND id = ?", (outcome, reason[:500], edge.now(), job_id))

# ---- 寫知識（op 已經在入口整理過：名稱正規化、沒給的欄是 None；每一句都可能被資料庫限制擋下，由呼叫的一方包在 edge.refused 裡）----
def insert_item(connection, op):
    at = edge.now()
    return connection.execute('''INSERT INTO knowledge (type, subject, aspect, content, reason, version, created_at, updated_at) VALUES (?, ?, ?, ?, ?, 1, ?, ?)''',
                              (op['type'], op['subject'], op['aspect'], op['content'], op['reason'], at, at)).lastrowid

def update_item(connection, op):
    # 改寫：沒給的欄（None）維持原樣；版本不對（別的對話先改了）回 0 列
    return connection.execute('''UPDATE knowledge SET type = coalesce(?, type), subject = coalesce(?, subject), aspect = coalesce(?, aspect),
        content = coalesce(?, content), reason = coalesce(?, reason), version = version + 1, updated_at = ?
        WHERE id = ? AND version = ? AND type IN (SELECT value FROM json_each(?))''',
        (op['type'], op['subject'], op['aspect'], op['content'], op['reason'], edge.now(), op['id'], op['version'], KIND_LIST)).rowcount

def delete_item(connection, item_id, version):
    # 刪一條；版本不對回 0 列；還被別條用到時被外鍵擋下
    return connection.execute('DELETE FROM knowledge WHERE id = ? AND version = ? AND type IN (SELECT value FROM json_each(?))', (item_id, version, KIND_LIST)).rowcount

def set_uses(connection, item_id, targets):
    # 這條用到的整份換成 targets
    at = edge.now()
    connection.execute("DELETE FROM knowledge WHERE type = 'uses' AND item_id = ?", (item_id,))
    connection.executemany("INSERT INTO knowledge (type, item_id, target_id, created_at, updated_at) VALUES ('uses', ?, ?, ?, ?)",
                           [(item_id, target, at, at) for target in dict.fromkeys(targets)])

def set_files(connection, item_id, paths):
    # 這條綁的檔案整份換成 paths
    at = edge.now()
    connection.execute("DELETE FROM knowledge WHERE type = 'file' AND item_id = ?", (item_id,))
    connection.executemany("INSERT OR IGNORE INTO knowledge (type, item_id, path, created_at, updated_at) VALUES ('file', ?, ?, ?, ?)",
                           [(item_id, path, at, at) for path in dict.fromkeys(paths)])

def forget(connection, item_id):
    # 使用者刪一條（/ssot:forget）：先拿掉別條對它的 uses，再刪它；回刪掉的那條（不存在是空的）
    found = items(connection, [item_id])
    connection.execute("DELETE FROM knowledge WHERE type = 'uses' AND target_id = ?", (item_id,))
    connection.execute('DELETE FROM knowledge WHERE id = ? AND type IN (SELECT value FROM json_each(?))', (item_id, KIND_LIST))
    return found

# ---- 找知識用的：東西的叫法、關鍵詞、說法、切好的詞 ----
def add_names(connection, subject, aliases):
    # 這個東西多了這些叫法（已經有的不重複）
    at = edge.now()
    connection.executemany("INSERT OR IGNORE INTO knowledge (type, subject, content, created_at, updated_at) VALUES ('name', ?, ?, ?, ?)",
                           [(subject, alias, at, at) for alias in dict.fromkeys(filter(None, map(name, aliases)))])

def set_cues(connection, item_id, kind, cues):
    # 這條知識的關鍵詞（keyword）或說法（say）整份換成 cues；切好的詞跟著作廢
    connection.execute('DELETE FROM knowledge WHERE type = ? AND item_id = ?', (kind, item_id))
    add_cues(connection, item_id, kind, cues)

def add_cues(connection, item_id, kind, cues):
    # 這條知識多了這些關鍵詞或說法（已經有的不重複）；切好的詞跟著作廢
    at = edge.now()
    connection.executemany('INSERT OR IGNORE INTO knowledge (type, item_id, content, created_at, updated_at) VALUES (?, ?, ?, ?, ?)',
                           [(kind, item_id, cue, at, at) for cue in dict.fromkeys(filter(None, map(str.strip, cues)))])
    connection.execute("DELETE FROM knowledge WHERE type = 'terms' AND item_id = ?", (item_id,))

def aliases(connection):
    # 每個東西的叫法：[(叫法, 東西)]，東西本身的名稱也算一個叫法
    named = connection.execute("SELECT content, subject FROM knowledge WHERE type = 'name'").fetchall()
    subjects = connection.execute('SELECT DISTINCT subject, subject FROM knowledge WHERE type IN (SELECT value FROM json_each(?))', (KIND_LIST,)).fetchall()
    return [tuple(row) for row in [*named, *subjects]]

def keywords(connection):
    return [row[0] for row in connection.execute("SELECT DISTINCT content FROM knowledge WHERE type = 'keyword'")]

def cues(connection, ids):
    # 這些知識的關鍵詞和說法：{編號: [字, …]}
    found = {}
    for item_id, content in connection.execute("SELECT item_id, content FROM knowledge WHERE type IN ('keyword', 'say') AND item_id IN (SELECT value FROM json_each(?)) ORDER BY id", (json.dumps(list(ids)),)):
        found.setdefault(item_id, []).append(content)
    return found

def findable(connection):
    # 每條知識和它切好的詞（還沒切過的 terms 是 None）
    return rows(connection.execute('''SELECT k.id, k.subject, k.aspect, k.content, k.version, t.content AS terms, t.version AS terms_version, t.reason AS terms_stamp
        FROM knowledge k LEFT JOIN knowledge t ON t.type = 'terms' AND t.item_id = k.id
        WHERE k.type IN (SELECT value FROM json_each(?)) ORDER BY k.id''', (KIND_LIST,)))

def set_terms(connection, item_id, version, stamp, terms):
    at = edge.now()
    connection.execute("DELETE FROM knowledge WHERE type = 'terms' AND item_id = ?", (item_id,))
    connection.execute("INSERT INTO knowledge (type, item_id, version, reason, content, created_at, updated_at) VALUES ('terms', ?, ?, ?, ?, ?, ?)",
                       (item_id, version, stamp, ' '.join(terms), at, at))
