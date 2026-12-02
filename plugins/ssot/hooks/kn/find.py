# 你送出一句話時，要給主 AI 哪幾條知識（全部是程式算的，不用 AI）：
# 1. 在講哪個東西：這句話和主 AI 上一則回覆裡，點名了哪些東西（只算只指一個東西的名稱）；都沒點名就看全部的知識
# 2. 在講那個東西的哪一點：只在那些東西的知識裡挑。你這句話的重點詞（名詞、形容詞，不含任何東西的名稱），要在全部知識裡出現不到一半左右
#    （BM25 原本的 RSJ 權重 ln((N+V-n+.5)/(n+.5)) 大於 0；N 是知識總數、n 是有這個詞的條數、V 是 virtual_documents，假設另外有 V 條不含這個詞，
#    知識只有一兩條時也算得出來），一半以上都有的詞分不出是哪一條，不算。權重用全部知識算，不只用那個東西的：東西只有一兩條知識時，只看它自己永遠分不出來
# 3. 給到你這句的每個重點詞都有知識講到為止：每一輪挑出能多講到最多「還沒講到的重點」的知識（一樣多的一起給），再也加不出新的重點就停。所以給幾條是自己變的，沒有固定數量
import collections, math

from . import text, words

VIRTUAL = text.config['matching']['virtual_documents']

def _things(aliases, seen):
    # 點名了哪些東西：名稱出現在 seen 裡（已轉簡體小寫），而且這個名稱只指一個東西、至少兩個字；也回所有名稱（不拿來當重點詞）
    owners = collections.defaultdict(set)
    for alias, subject in aliases:
        owners[words.simplified(alias)].add(subject)
    single = filter(lambda pair: (len(pair[1]) == 1) & (len(pair[0]) >= 2) & (pair[0] in seen), owners.items())
    return {next(iter(subjects)) for alias, subjects in single}, set(owners)

def _cover(docs, weight, covered, picked):
    # 還沒講到的重點詞，每條知識能多講到多少；最多的那幾條一起給；沒有能多講的就停
    left = list(filter(lambda key: key not in picked, docs))
    gain = {key: sum(weight[word] for word in (docs[key] & weight.keys()) - covered) for key in left}
    best = max(gain.values(), default=0.0)
    tied = list(filter(lambda key: gain[key] == best, left))
    more = lambda: _cover(docs, weight, covered.union(*(docs[key] & weight.keys() for key in tied)), [*picked, *tied])
    # 判斷 F1：還有沒有知識能多講到還沒講到的重點 → 給這幾條再挑下一輪、或停
    return {True: more, False: lambda: picked}[best > 0]()  # 判斷用 F1

def chosen(rows, aliases, splitter, special, said, previous):
    # rows：每條知識 {'id', 'subject', 'terms'（已切好的詞）}；aliases：[(名稱, 東西)]；回要給的編號，照挑到的順序
    things, names = _things(aliases, words.simplified(said + '\n' + previous))
    # 判斷 F2：有沒有點名任何東西 → 只看那些東西的知識、或看全部
    pool = list(filter(lambda row: {True: row['subject'] in things, False: True}[bool(things)], rows))  # 判斷用 F2
    docs = {row['id']: set(row['terms']) for row in pool}
    count = collections.Counter(word for row in rows for word in set(row['terms']))
    total = len(rows) + VIRTUAL
    asked = set(splitter.content(said, special)) - names
    weight = {word: math.log((total - count[word] + 0.5) / (count[word] + 0.5)) for word in asked & count.keys()}
    weight = dict(filter(lambda pair: pair[1] > 0, weight.items()))
    return _cover(docs, weight, set(), [])
