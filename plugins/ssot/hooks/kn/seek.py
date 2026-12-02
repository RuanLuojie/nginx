# 找知識的準備和入口：知識庫自己的詞（東西的叫法、關鍵詞）加進斷詞的詞典；每條知識的面向、內容、關鍵詞、說法切好存起來（terms），
# 內容改了、關鍵詞或說法換了、知識庫的詞表變了才重切；再交給 find.chosen 決定給哪幾條
import hashlib

from . import db, find, words

CONTENT_TAGS = words.CONTENT_TAGS | {words.W['extra_tag']}

def prepared(connection):
    # 回 (斷詞器, 一律留下的詞, 詞表的指紋, [(叫法, 東西)])
    aliases = db.aliases(connection)
    names = {words.simplified(alias) for alias, subject in aliases}
    keywords = {words.simplified(word) for word in db.keywords(connection)}
    splitter = words.Splitter(names | keywords)
    special = names | set(filter(lambda word: splitter.tag(word) in CONTENT_TAGS, keywords))
    stamp = hashlib.sha256('\n'.join(sorted(names | keywords)).encode('utf-8')).hexdigest()[:16]
    return splitter, special, stamp, aliases

def _fresh(row, stamp):
    return (row['terms'] is not None) & (row['terms_version'] == row['version']) & (row['terms_stamp'] == stamp)

def rows(connection, splitter, special, stamp):
    # 每條知識 {'id', 'subject', 'terms'}；還沒切或過期的現在切好存起來
    found = db.findable(connection)
    stale = list(filter(lambda row: not _fresh(row, stamp), found))
    cues = db.cues(connection, [row['id'] for row in stale])
    made = {row['id']: splitter.words(' '.join([row['aspect'], row['content'], *cues.get(row['id'], [])]), special) for row in stale}
    [db.set_terms(connection, key, row['version'], stamp, made[key]) for key, row in ((row['id'], row) for row in stale)]
    return [{'id': row['id'], 'subject': row['subject'], 'terms': made.get(row['id'], {None: ''}.get(row['terms'], row['terms']).split())} for row in found]

def refresh(connection):
    # 背景工作寫完後先切好，主 AI 送出時就不用等
    splitter, special, stamp, aliases = prepared(connection)
    rows(connection, splitter, special, stamp)

def chosen(connection, said, previous):
    # 你這句話（加上主 AI 上一則回覆）要給的知識編號
    splitter, special, stamp, aliases = prepared(connection)
    return find.chosen(rows(connection, splitter, special, stamp), aliases, splitter, special, said, previous)
