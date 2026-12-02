# 把一段字切成詞：先轉簡體（詞典的次數是用簡體統計的），再照詞典找整句機率最大的切法（jieba 的做法：每個位置往後看所有查得到的詞，動態規劃取最大），最後照詞性留下有意思的詞
# 資料檔在 ROOT/dict/（見那裡的 README）；只讀資料，不跑別人的程式
import functools, json, math, re

from . import text

W = text.config['words']
DICT = text.ROOT / 'dict'
STOP_TAGS = frozenset(W['stop_tags'])
CONTENT_TAGS = frozenset(W['content_tags'])
STOP_WORDS = frozenset(W['stop_words'])
RUNS = re.compile(W['runs_pattern'])
WIDE = re.compile(W['wide_pattern'])

def _pairs(name):
    # OpenCC 對照表：每行「原字<TAB>換成的字（有好幾個時取第一個）」
    lines = (line.rstrip('\n').split('\t') for line in (DICT / name).read_text(encoding='utf-8').splitlines())
    return {pair[0]: pair[1].split(' ')[0] for pair in filter(lambda pair: len(pair) == 2, lines)}

@functools.lru_cache(maxsize=1)
def _steps():
    # 轉簡體的三步：台灣用語、詞、字；每一步都是最長的先比
    tables = [_pairs(name) for name in W['convert_files']]
    return [(table, max(map(len, table))) for table in tables]

def _replace(value, table, longest):
    out, at = [], 0
    while at < len(value):
        end = next(filter(lambda end: value[at:end] in table, range(min(len(value), at + longest), at, -1)), at + 1)
        out.append(table.get(value[at:end], value[at:end]))
        at = end
    return ''.join(out)

@functools.lru_cache(maxsize=1)
def fingerprint():
    # 切詞的規則和詞典：任何一個變了，知識切好的詞都要重切（詞典換版、切詞的規則改了）
    files = [W['dictionary_file'], *W['convert_files']]
    return json.dumps([W, [(DICT / name).stat().st_size for name in files]], sort_keys=True, ensure_ascii=False)

def simplified(value):
    # 轉成簡體、小寫
    return functools.reduce(lambda done, step: _replace(done, *step), _steps(), str(value).lower())

@functools.lru_cache(maxsize=1)
def _dictionary():
    # 詞典：詞 → (次數, 詞性)
    rows = (line.split(' ') for line in (DICT / W['dictionary_file']).read_text(encoding='utf-8').splitlines())
    found = {row[0]: (int(row[1]), row[2]) for row in filter(lambda row: len(row) >= 3, rows)}
    return found, math.log(sum(count for count, tag in found.values()))

class Splitter:
    # extra：知識庫自己的詞（東西的名稱、關鍵詞，已轉簡體），詞典沒有的當成專有名詞加進去，不會被切碎
    def __init__(self, extra):
        base, self.total = _dictionary()
        self.known = {**{word: (W['extra_count'], W['extra_tag']) for word in extra}, **base}
        # 往後最多看幾個字：詞典（加上知識庫自己的詞）裡最長的詞有幾個字
        self.longest = max(map(len, self.known))

    def tag(self, word):
        # 詞性：詞典查得到用詞典的；判斷：查不到的是不是英文數字 → 算英文（eng）、或算名詞（n）
        return self.known.get(word, (0, {True: 'eng', False: 'n'}[word.isascii()]))[1]

    def _cut(self, run):
        # 一串中文的切法：best[i] = 從第 i 個字到結尾的最好分數和下一個切點；單一個字一定可以當一個詞
        size = len(run)
        best = [(0.0, size)] * (size + 1)
        score = lambda at, end: math.log(self.known.get(run[at:end], (1, ''))[0]) - self.total + best[end][0]
        for at in range(size - 1, -1, -1):
            ends = [at + 1, *filter(lambda end: run[at:end] in self.known, range(at + 2, min(size, at + self.longest) + 1))]
            best[at] = max((score(at, end), end) for end in ends)
        out, at = [], 0
        while at < size:
            out.append(run[at:best[at][1]])
            at = best[at][1]
        return out

    def cut(self, value):
        # 一段字切成詞（已轉簡體、小寫）：英文數字連在一起的一串是一個詞，中文照詞典切
        runs = RUNS.findall(simplified(value))
        # 判斷：一串是不是中文 → 照詞典切、或整串一個詞
        return [word for run in runs for word in {True: self._cut, False: lambda run: [run]}[bool(WIDE.match(run))](run)]

    def words(self, value, special):
        # 用來比對的詞：拿掉虛詞（代名詞、連接詞、副詞、介詞、助詞、語氣詞…）和停用詞；special（知識庫自己的詞）一律留下
        # 判斷：是不是知識庫自己的詞 → 留下、或看詞性和停用詞
        keep = lambda word: {True: True, False: (self.tag(word) not in STOP_TAGS) & (word not in STOP_WORDS)}[word in special]
        return list(filter(keep, self.cut(value)))

    def content(self, value, special):
        # 你這句話的重點詞候選：只留名詞、形容詞、英文（HQE 的 +POS），special 一律留下
        # 判斷：是不是知識庫自己的詞 → 留下、或看是不是名詞、形容詞、英文
        keep = lambda word: {True: True, False: self.tag(word) in CONTENT_TAGS}[word in special]
        return list(filter(keep, self.cut(value)))
