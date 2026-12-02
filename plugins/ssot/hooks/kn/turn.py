# 一段對話的內容：從對話檔讀出某一列到檔尾之間，使用者說的話、主 AI 的回答（照順序）、讀改過的檔，和這一段之前主 AI 的最後回答；用完就丟，不寫進資料庫
import functools, itertools, re

from . import edge, text

T = text.config['turn']
FILE_TOOLS = text.config['hook']['file_tools']
PRIVATE = re.compile(T['private_pattern'], re.S | re.I)

def _content(row):
    # 一則訊息的內容整理成清單（字串的內容當成一段文字）
    content = edge.peek(row, ('message',), {}).get('content')
    return [*({'type': 'text', 'text': piece} for piece in filter(None, [edge.shaped(content, '')])), *edge.shaped(content, [])]

def _pieces(rows, role, kind):
    # 這幾列裡某一種角色的某一種內容（例：主 AI 的文字、主 AI 的工具呼叫）
    return [piece for row in filter(lambda row: edge.peek(row, ('type',), '') == role, rows) for piece in filter(lambda piece: edge.peek(piece, ('type',), '') == kind, map(lambda piece: edge.shaped(piece, {}), _content(row)))]

def _file(piece):
    # 一次讀改檔案的工具呼叫指到的檔（不是讀改檔案的工具是空字串）
    field = edge.lookup(FILE_TOOLS, edge.peek(piece, ('name',), ''), '')
    return edge.peek(piece, ('input', field), '')

def cleaned(value):
    # 拿掉 <private>…</private>，去掉頭尾空白
    return PRIVATE.sub('', value).strip()

def _human(row):
    # 使用者自己說的話：origin.kind 不是 human 的（例：背景工作完成的通知 task-notification）不算；沒有 origin 的算（claude -p 沒有，電腦版是 {"kind": "human"}）；
    # 壓縮時 Claude Code 自己寫的摘要（isCompactSummary）、系統塞的訊息（isMeta）也不算
    return (edge.peek(row, ('type',), '') == 'user') & (edge.peek(row, ('origin', 'kind'), T['human_origin']) == T['human_origin']) \
        & (not edge.peek(row, ('isCompactSummary',), False)) & (not edge.peek(row, ('isMeta',), False))

def _said(row):
    return cleaned('\n'.join(edge.peek(piece, ('text',), '') for piece in _pieces(list(filter(_human, [row])), 'user', 'text')))

def _answered(row):
    return cleaned('\n'.join(edge.peek(piece, ('text',), '') for piece in _pieces([row], 'assistant', 'text')))

def _lines(row):
    # 一列對話檔變成交給背景 AI 的字：使用者說的、主 AI 回答的；工具結果和其他的列不給
    said, answered = _said(row), _answered(row)
    return [*(text.fill(T['said_line'], text=said) for _ in filter(None, [said])), *(text.fill(T['answer_line'], text=answered) for _ in filter(None, [answered]))]

class Transcript:
    # 一個對話檔：只先記每一行從檔案的哪裡開始（對話檔可能有幾百 MB，不整份放進記憶體），要用到哪幾行才讀、才解那幾行的 JSON
    def __init__(self, path):
        self.path = path
        self.starts = edge.line_starts(path)
        self.row = functools.lru_cache(maxsize=None)(self._row)

    def __len__(self):
        return len(self.starts) - 1

    def lines(self, start, end):
        # 第 start 行到第 end 行（不含）的字，一行一行交出
        return edge.lines_from(self.path, self.starts[start], max(0, end - start))

    def _row(self, at):
        return edge.json_of(next(iter(self.lines(at, at + 1)), ''), {})

    def rows(self, start, end):
        # 第 start 行到第 end 行（不含）解好的每一列，一列一列交出
        return (edge.json_of(line, {}) for line in self.lines(start, end))

def transcript(path):
    return Transcript(path)

def _last_text(row):
    # 一列裡主 AI 寫的最後一段文字（不是主 AI 的、沒有文字的是空字串）
    return ''.join([edge.peek(piece, ('text',), '') for piece in _pieces([row], 'assistant', 'text')][-1:])

def segment(paper, start, end):
    # 對話檔第 start 列到第 end 列（不含）這一段：{'end', 'conversation', 'files', 'previous', 'asks'}。一列一列讀過去，只留要交給背景 AI 的字（工具結果不留）：
    # previous 是這一段之前主 AI 的最後一段文字（往前找到就停）；asks 是使用者說的每一句和它前面主 AI 的最後回答
    # （找要給背景 AI 看的舊知識時，跟你送出那一句時一樣一句一句找）
    previous = cleaned(next(filter(None, (_last_text(paper.row(at)) for at in range(start - 1, -1, -1))), ''))
    lines, files, asks, last = [], [], [], previous
    for row in paper.rows(start, end):
        said, answered = _said(row), _answered(row)
        lines.extend(_lines(row))
        files.extend(map(edge.normalized_path, filter(None, map(_file, _pieces([row], 'assistant', 'tool_use')))))
        asks.extend((said, last) for _ in filter(None, [said]))
        last = next(filter(None, [answered, last]), '')
    return {'end': end, 'conversation': T['line_joiner'].join(lines), 'files': list(dict.fromkeys(files)), 'previous': previous, 'asks': asks}

def cuts(paper, start, end):
    # 這一段裡可以切開的地方：使用者說話的那幾列（不含 start 自己），切在這裡不會把一輪切成兩半
    return [at for at, row in filter(lambda pair: bool(_said(pair[1])), enumerate(paper.rows(start + 1, end), start + 1))]

def material(part):
    # 交給背景 AI 的這一段：這一段之前主 AI 的最後回答、這一段的對話、讀改過的檔；整段給，不截斷
    files = next(filter(None, ['\n'.join(part['files']), T['no_files']]))
    previous = next(filter(None, [part['previous'], T['no_previous']]))
    return text.fill(T['previous'], previous=previous) + text.fill(T['template'], conversation=part['conversation'], files=files)

def _asks(row):
    # 這一列是不是使用者說的一句話（有文字；工具結果也是 user，但沒有文字）
    return (edge.peek(row, ('type',), '') == 'user') & bool(_pieces([row], 'user', 'text'))

def last_answer(path):
    # 你送出這一句時，主 AI 上一則回覆的文字：從對話檔尾往前，到最後一句使用者的話為止，主 AI 寫的每一段文字（你這一句可能是在回它）。
    # 只從檔尾往前讀到那一句，不讀整個對話檔（hook 有時限，對話檔可能很大）
    rows = [edge.json_of(line, {}) for line in edge.tail_until(path, lambda line: _asks(edge.json_of(line, {})))]
    texts = [edge.peek(piece, ('text',), '') for piece in _pieces(rows, 'assistant', 'text')]
    return cleaned('\n'.join(texts))

PROMPT = re.compile(r'"promptId"\s*:\s*"([^"\\]+)"')

def prompt_spans(paper, prompts):
    # 對話檔裡 prompts 那幾輪各是第幾列到第幾列：{那一輪的編號: (開始, 結束)}。一輪從使用者那一句（promptId）開始，到下一輪的第一列之前
    # （主 AI 的回答、工具結果都算在這一輪）。對話檔可能有好幾萬列：只用文字找每一列的 promptId，不解開整列的 JSON
    # （內容字串裡的引號會被跳脫成 \"，不會被當成這一列的欄位）
    ids = [''.join(PROMPT.findall(line)[:1]) for line in paper.lines(0, len(paper))]
    carried = [''] + list(itertools.accumulate(ids, lambda before, now: next(filter(None, [now, before]), '')))
    starts = list(filter(lambda at: (ids[at] != '') & (ids[at] != carried[at]), range(len(ids))))
    return {ids[start]: (start, end) for start, end in filter(lambda span: ids[span[0]] in prompts, zip(starts, [*starts[1:], len(ids)]))}
