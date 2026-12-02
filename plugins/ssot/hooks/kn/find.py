# 你送出一句話時，要給主 AI 哪幾條知識（全部是程式算的，不用 AI）：
# 1. 在講哪個東西：這句話和主 AI 上一則回覆裡，點名了哪些東西（只算只指一個東西的名稱），或它們的重點詞出現在哪些東西的知識內容裡；都沒指到就看全部的知識
# 2. 在講那個東西的哪一點：只在那些東西的知識裡挑。你這句話的重點詞（名詞、形容詞、英文；東西的叫法也是，算在那個東西底下的每一條知識裡），要在全部知識裡出現不到一半左右
#    （BM25 原本的 RSJ 權重 ln((N+V-n+.5)/(n+.5)) 大於 0；N 是知識總數、n 是有這個詞的條數、V 是 virtual_documents，假設另外有 V 條不含這個詞，
#    知識只有一兩條時也算得出來），一半以上都有的詞分不出是哪一條，不算。權重用全部知識算，不只用那個東西的：東西只有一兩條知識時，只看它自己永遠分不出來
# 3. 證據要夠（只有給主 AI 時）：一條知識對上這句話的詞權重加總，至少要跟「只有一條知識有的詞」一樣強，不夠的不給；給背景 AI 看的舊知識不設這個門檻
# 4. 給到你這句的每個重點詞都有知識講到為止：每一輪挑出能多講到最多「還沒講到的重點」的知識（一樣多的一起給），再也加不出新的重點就停。所以給幾條是自己變的，沒有固定數量
import collections, math

from . import text, words

VIRTUAL = text.config['matching']['virtual_documents']

def _spaced(tokens):
    # 一串詞前後和中間都隔一個空格，用來比「這幾個詞連在一起出現」
    return ' ' + ' '.join(tokens) + ' '

def named_things(aliases, splitter, said):
    # 點名了哪些東西：一個名稱切出來的詞，連在一起出現在 said 切出來的詞裡（不是字串裡藏著就算），而且這個名稱只指一個東西；
    # 也回本身就是一個詞的名稱（不拿來當重點詞；好幾個詞組成的名稱，裡面的詞照樣可以是重點詞）
    owners = collections.defaultdict(set)
    for alias, subject in aliases:
        owners[tuple(splitter.cut(alias))].add(subject)
    seen = _spaced(splitter.cut(said))
    single = filter(lambda pair: bool(pair[0]) & (len(pair[1]) == 1) & (_spaced(pair[0]) in seen), owners.items())
    return {next(iter(subjects)) for tokens, subjects in single}, {tokens[0] for tokens in filter(lambda tokens: len(tokens) == 1, owners)}

def _cover(docs, weight, covered, picked):
    # 還沒講到的重點詞，每條知識能多講到多少；最多的那幾條一起給；沒有能多講的就停
    left = list(filter(lambda key: key not in picked, docs))
    gain = {key: sum(weight[word] for word in (docs[key] & weight.keys()) - covered) for key in left}
    best = max(gain.values(), default=0.0)
    tied = list(filter(lambda key: gain[key] == best, left))
    more = lambda: _cover(docs, weight, covered.union(*(docs[key] & weight.keys() for key in tied)), [*picked, *tied])
    # 判斷：還有沒有知識能多講到還沒講到的重點 → 給這幾條再挑下一輪、或停
    return {True: more, False: lambda: picked}[best > 0]()

def _rsj(total, count):
    # BM25 的 RSJ 權重：total 條知識（含 V 條假設的）裡有 count 條有這個詞
    return math.log((total - count + 0.5) / (count + 0.5))

def _weights(rows, wanted):
    # 每個詞的 RSJ 權重，用全部的知識算；只留大於 0 的（一半以上的知識都有的詞分不出是哪一條）
    count = collections.Counter(word for row in rows for word in set(row['terms']))
    weight = {word: _rsj(len(rows) + VIRTUAL, count[word]) for word in wanted & count.keys()}
    return dict(filter(lambda pair: pair[1] > 0, weight.items()))

def _enough(row, proof, need):
    # 這條知識對上這句話的證據（它有的、這句話裡的詞的權重加總，東西的叫法也算）夠不夠
    return sum(proof[word] for word in set(row['terms']) & proof.keys()) >= need

def _with_names(rows, aliases, splitter, said):
    # 這句話點名的東西：它的叫法（這句話裡出現的那幾個詞）算在那個東西底下的每一條知識裡。知識本來就是在講那個東西，
    # 問「介面主題之前怎麼決定的」時，「介面主題」就是重點，內容裡沒有再寫一次這個名稱也算。
    # 只加這句話點名的東西、這句話裡出現的叫法：其他的詞照原本的知識算權重，不會因為某個詞剛好也是別的東西的叫法就被拉低
    things, names = named_things(aliases, splitter, said)
    spoken = set(splitter.cut(said))
    owned = collections.defaultdict(set)
    for alias, subject in filter(lambda pair: pair[1] in things, aliases):
        owned[subject].update(set(splitter.cut(alias)) & spoken)
    return [dict(row, terms=[*row['terms'], *owned[row['subject']]]) for row in rows]

# 判斷：給誰 → 證據門檻。給主 AI（strict）：至少跟「只有一條知識有的詞」一樣強，不相干的不塞給它；
# 給背景 AI 看的舊知識：不設門檻，對上任何一個重點詞的都算，因為漏給一條，背景 AI 就看不到要改寫的那一條，會另外新增一條、或刪不掉
NEEDS = {True: lambda total: _rsj(total, 1), False: lambda total: 0.0}

def chosen(rows, aliases, splitter, special, said, previous, strict=True):
    # rows：每條知識 {'id', 'subject', 'terms'（已切好的詞）}；aliases：[(名稱, 東西)]；回要給的編號，照挑到的順序
    # 在講哪個東西：這句話和主 AI 上一則回覆裡，點名了哪些東西；或它們的重點詞出現在哪些東西的知識內容裡
    rows = _with_names(rows, aliases, splitter, said)
    things = named_things(aliases, splitter, said + '\n' + previous)[0]
    told = _weights(rows, set(splitter.content(said + '\n' + previous, special)))
    things = things | {row['subject'] for row in filter(lambda row: bool(set(row['terms']) & told.keys()), rows)}
    # 判斷：有沒有指到任何東西 → 只看那些東西的知識、或看全部
    pool = list(filter(lambda row: {True: row['subject'] in things, False: True}[bool(things)], rows))
    # 證據要夠（給主 AI 時）：機率檢索的判斷，對上的證據要大過它本來就不相干的可能。
    # 例：只回「好」，「好」在很多條知識裡（寫好、建好…），證據不夠，一條都不給；「Python 只能在 Docker 跑嗎」兩個詞都對上的那幾條夠
    weight = _weights(rows, set(splitter.content(said, special)))
    need = NEEDS[strict](len(rows) + VIRTUAL)
    docs = {row['id']: set(row['terms']) for row in filter(lambda row: _enough(row, weight, need), pool)}
    return _cover(docs, weight, set(), [])
