# 找知識的準備和入口：知識庫自己的詞（東西的叫法、關鍵詞）加進斷詞的詞典；每條知識的面向、內容、關鍵詞、說法切好存起來（terms，一個詞一列），
# 內容改了、關鍵詞或說法換了、知識庫的詞表變了才重切；查一句話時照詞的索引拿候選，再交給 find.chosen 決定給哪幾條
import collections, hashlib

from . import db, find, words

CONTENT_TAGS = words.CONTENT_TAGS | {words.W['extra_tag']}

def prepared(connection):
    # 回 (斷詞器, 一律留下的詞, 詞表的指紋, [(叫法, 東西)])
    aliases = db.aliases(connection)
    names = {words.simplified(alias) for alias, subject in aliases}
    keywords = {words.simplified(word) for word in db.keywords(connection)}
    splitter = words.Splitter(names | keywords)
    special = names | set(filter(lambda word: splitter.tag(word) in CONTENT_TAGS, keywords))
    stamp = hashlib.sha256('\n'.join([words.fingerprint(), *sorted(names | keywords)]).encode('utf-8')).hexdigest()[:16]
    return splitter, special, stamp, aliases

def _cut(connection, prep, found):
    # 把 found 這幾條知識切好存起來
    splitter, special, stamp, aliases = prep
    cues = db.cues(connection, [row['id'] for row in found])
    [db.set_terms(connection, row['row_id'], row['version'], stamp, splitter.words(' '.join([row['aspect'], row['content'], *cues.get(row['id'], [])]), special))
     for row in found]

def refresh(connection):
    # 背景工作寫完後、開新對話時：還沒切過、內容改了、詞表變了的知識都切好（詞表一變就要全部重切，在背景做，你送出一句話時不用等）
    prep = prepared(connection)
    _cut(connection, prep, db.to_cut(connection, prep[2]))

def _ready(connection):
    # 查之前：一次都還沒切過的（剛寫進來的）先切好；其他的照背景切好的用
    prep = prepared(connection)
    _cut(connection, prep, db.never_cut(connection))
    return prep

def _candidates(connection, prep, said, excluding, context=''):
    # 照詞的索引拿候選：含有這句話任何一個重點詞的知識，加上這句話（和 context）點名的東西底下的每一條（叫法算在它的每一條裡）。
    # 每個詞在全部知識裡有幾條就從候選算（含有那個詞的知識一定都在候選裡）；excluding 不算進候選（例：拿一條知識去比其他知識時，不比它自己），詞的條數照樣算它。
    # 回 (知識總數, 候選 {編號: {詞}}, 每個詞的條數, 這句話的重點詞, 當證據的詞（這句話的重點詞，加上這句話和 context 點名的東西的叫法）)
    splitter, special, stamp, aliases = prep
    asked = set(splitter.content(said, special))
    named = find.named_tokens(aliases, splitter, said + '\n' + context)
    proof = asked | {word for words in named.values() for word in words}
    docs = collections.defaultdict(set)
    for key, found in db.holders(connection, proof).items():
        docs[key] |= found
    for key, subject in db.members(connection, list(named)).items():
        docs[key] |= named[subject]
    counts = collections.Counter(word for found in docs.values() for word in found)
    return db.item_count(connection), dict(filter(lambda pair: pair[0] not in excluding, docs.items())), counts, asked, proof

def picked(connection, prep, said, context=''):
    # 一句話要給的知識編號（find.chosen：證據要夠、給到這句話的每個重點都講到為止）。
    # context（主 AI 上一則回答）只拿它點名的東西當證據、不加重點：「改用 DuckDB」單靠這句話分不出在改哪一條，前面講的是哪個東西的資料庫才分得出來；
    # 回答裡其他的詞不算，回答很長、講到很多事，全算的話背景 AI 會拿到一大批不相干的
    return find.chosen(*_candidates(connection, prep, said, frozenset(), context))

NEW = -1  # 還沒寫進去的那一條（新增前核對時，拿它當成知識庫裡的一條來比）

def _closest(connection, prep, said, excluding, extra):
    # 跟這段字最像的知識編號（find.closest）。東西的叫法不算證據：叫法說的是「哪個東西」，同一個東西底下講不同方面的知識都有它，
    # 不代表是同一條；要面向、內容的詞對得上才算。extra：{編號: {詞}}，當成知識庫裡也有的幾條一起比（例：還沒寫進去的新的一條）
    splitter, special, stamp, aliases = prep
    names = {word for alias, subject in aliases for word in splitter.cut(alias)}
    total, docs, counts, asked, proof = _candidates(connection, prep, said, excluding)
    asked = asked - names
    added = {key: found & asked for key, found in extra.items()}
    counts = counts + collections.Counter(word for found in added.values() for word in found)
    return find.closest(total + len(added), {**docs, **added}, counts, asked)

def same_as(connection, prep, said, excluding=frozenset()):
    # 新增前核對重複：跟這段字「互相最像」的舊知識——它是這段字最像的那一條，這段字（當成已經寫進去）也是它最像的那一條。
    # 只看單邊最像的話，一段字很長，總會有一條勉強最像；互相最像才代表兩條在講同一件事（不另外定一個分數門檻）
    splitter, special, stamp, aliases = prep
    mine = set(splitter.words(said, special))
    found = _closest(connection, prep, said, excluding, {})
    texts = {row['id']: ' '.join([row['subject'], row['aspect'], row['content']]) for row in db.items(connection, found)}
    return list(filter(lambda key: NEW in _closest(connection, prep, texts[key], {key}, {NEW: mine}), found))

def mentioned(connection, said):
    # 這段字講到的東西（照叫法找，只算只指一個東西的叫法）：背景 AI 要看這些東西的全部知識，才知道要改寫哪一條
    splitter, special, stamp, aliases = prepared(connection)
    return sorted(find.named_things(aliases, splitter, said)[0])

def chosen(connection, said):
    # 你這句話要給的知識編號
    return picked(connection, _ready(connection), said)

def chosen_each(connection, pairs):
    # 背景 AI 要看的舊知識：這一段裡使用者說的每一句（和它前面主 AI 的回答，只當證據）各自對上的知識編號，接在一起（詞表只準備一次，每一句照樣一句一句挑）
    prep = _ready(connection)
    return [key for said, previous in pairs for key in picked(connection, prep, said, previous)]
