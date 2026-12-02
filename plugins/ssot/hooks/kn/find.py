# 你送出一句話時，要給主 AI 哪幾條知識（全部是程式算的，不用 AI）；背景 AI 要看的舊知識、新增前核對有沒有重複，也用同一套：
# 1. 只看內容，不用東西的名稱（目錄）圈範圍：名稱是 AI 填的，同一件事可能被放在兩個名稱底下，用名稱圈範圍會漏掉另一個名稱底下的。
#    候選是含有這句話任何一個重點詞的知識（照詞的索引找，不把全部知識看一遍），加上這句話點名的東西底下的每一條
# 2. 重點詞：這句話裡的名詞、形容詞、英文；東西的叫法也是，算在那個東西底下的每一條知識裡（只講名稱的問句也找得到），但不排除別的東西
#    權重用 BM25 原本的 RSJ 權重 ln((N+V-n+.5)/(n+.5))（N 是知識總數、n 是有這個詞的條數、V 是 virtual_documents，假設另外有 V 條不含這個詞，
#    知識只有一兩條時也算得出來），不大於 0 的不算：一半以上的知識都有的詞分不出是哪一條
# 3. 證據要夠：一條知識對上這句話的詞權重加總，至少要跟「只有一條知識有的詞」一樣強，不夠的不給
# 4. 給到這句的每個重點詞都有知識講到為止：每一輪挑出能多講到最多「還沒講到的重點」的知識（一樣多的一起給），再也加不出新的重點就停。所以給幾條是自己變的，沒有固定數量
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

def named_tokens(aliases, splitter, said):
    # 這句話點名的東西，和它的叫法在這句話裡出現的那幾個詞：{東西: {詞}}
    things = named_things(aliases, splitter, said)[0]
    spoken = set(splitter.cut(said))
    owned = collections.defaultdict(set)
    for alias, subject in filter(lambda pair: pair[1] in things, aliases):
        owned[subject].update(set(splitter.cut(alias)) & spoken)
    return dict(owned)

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

def weights(total, counts, wanted):
    # 每個詞的 RSJ 權重，用全部知識的條數算；只留大於 0 的（一半以上的知識都有的詞分不出是哪一條）
    weight = {word: _rsj(total + VIRTUAL, counts[word]) for word in wanted & counts.keys()}
    return dict(filter(lambda pair: pair[1] > 0, weight.items()))

def _enough(words, weight, need):
    # 這條知識對上這句話的證據（它有的、這句話裡的詞的權重加總）夠不夠
    return sum(weight[word] for word in words & weight.keys()) >= need

def chosen(total, docs, counts, asked, proof):
    # total：知識總數；docs：候選的知識 {編號: {它有的、這句話裡的詞}}（含有這句話任何一個詞的，加上這句話點名的東西底下的每一條，
    # 那個東西的叫法算在它的每一條裡）；counts：每個詞在全部知識裡有幾條；asked：這句話的重點詞（要講到的）；proof：當證據的詞（asked，給背景 AI 時再加上主 AI 上一則回答的）。回要給的編號，照挑到的順序。
    # 證據要夠：至少跟「只有一條知識有的詞」一樣強（機率檢索的判斷：對上的證據要大過它本來就不相干的可能）。
    # 例：只回「好」，「好」在很多條知識裡（寫好、建好…），證據不夠，一條都不給；「Python 只能在 Docker 跑嗎」兩個詞都對上的那幾條夠
    need = _rsj(total + VIRTUAL, 1)
    evidence = weights(total, counts, proof)
    eligible = dict(filter(lambda pair: _enough(pair[1], evidence, need), docs.items()))
    return _cover(eligible, weights(total, counts, asked), set(), [])

def closest(total, docs, counts, asked):
    # 跟這段字最像的舊知識：證據夠的裡面，對上的權重加總最高的那幾條（一樣高的一起），不像 chosen 一直挑到每個重點都講到；
    # 新增前核對重複用：要找的是「是不是已經有一條在講這件事」，一段知識的字很多，照 chosen 會挑出好幾條各講一部分的
    weight = weights(total, counts, asked)
    need = _rsj(total + VIRTUAL, 1)
    score = {key: sum(weight[word] for word in found & weight.keys()) for key, found in docs.items()}
    eligible = dict(filter(lambda pair: pair[1] >= need, score.items()))
    best = max(eligible.values(), default=0.0)
    return sorted(key for key, value in filter(lambda pair: pair[1] == best, eligible.items()))
