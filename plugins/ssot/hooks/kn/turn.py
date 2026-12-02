# 一輪的內容：hook 交接過來的（對話檔在哪、最後的回答），加上從對話檔讀出的使用者那一句、主 AI 中途的文字、讀改過的檔；用完就丟，不寫進資料庫
import hashlib, re

from . import edge, text

T = text.config['turn']
FILE_TOOLS = text.config['hook']['file_tools']
PRIVATE = re.compile(T['private_pattern'], re.S | re.I)

def handoff(turn_key):
    # 交接檔的位置：DATA/turns/<這一輪的雜湊>.json
    return text.DATA / 'turns' / (hashlib.sha256(turn_key.encode('utf-8')).hexdigest()[:32] + '.json')

def _content(row):
    # 一則訊息的內容整理成清單（字串的內容當成一段文字）
    content = edge.peek(row, ('message',), {}).get('content')
    return [*({'type': 'text', 'text': piece} for piece in filter(None, [edge.shaped(content, '')])), *edge.shaped(content, [])]

def _starts_turn(row, prompt_id):
    # 這一列是不是這一輪的開頭（使用者那一句或工具結果都帶 promptId，第一個就是開頭）
    return (edge.peek(row, ('type',), '') == 'user') & (edge.peek(row, ('promptId',), '') == prompt_id)

def _starts_other(row, prompt_id):
    # 這一列是不是下一輪的開頭（帶別的 promptId 的使用者訊息）
    other = edge.peek(row, ('promptId',), '')
    return (edge.peek(row, ('type',), '') == 'user') & (other != '') & (other != prompt_id)

def _bounds(rows, prompt_id):
    # 這一輪在對話檔裡從第幾列到第幾列（不含）
    start = next(filter(lambda pair: _starts_turn(pair[1], prompt_id), enumerate(rows)), (len(rows), None))[0]
    end = next(filter(lambda pair: _starts_other(pair[1], prompt_id), enumerate(rows[start:], start)), (len(rows), None))[0]
    return start, end

def _pieces(segment, role, kind):
    # 這一輪裡某一種角色的某一種內容（例：主 AI 的文字、主 AI 的工具呼叫）
    return [piece for row in filter(lambda row: edge.peek(row, ('type',), '') == role, segment) for piece in filter(lambda piece: edge.peek(piece, ('type',), '') == kind, map(lambda piece: edge.shaped(piece, {}), _content(row)))]

def _said(segment):
    # 使用者那一句：這一輪第一列使用者訊息的文字。origin.kind 不是 human 的（例：背景工作完成的通知 task-notification）不算使用者說的；
    # 沒有 origin 的算（claude -p 的使用者訊息沒有 origin，電腦版是 {"kind": "human"}）
    asked = list(filter(lambda row: (edge.peek(row, ('type',), '') == 'user') & (edge.peek(row, ('origin', 'kind'), T['human_origin']) == T['human_origin']), segment[:1]))
    return '\n'.join(edge.peek(piece, ('text',), '') for piece in _pieces(asked, 'user', 'text'))

def _file(piece):
    # 一次讀改檔案的工具呼叫指到的檔（不是讀改檔案的工具是空字串）
    field = edge.lookup(FILE_TOOLS, edge.peek(piece, ('name',), ''), '')
    return edge.peek(piece, ('input', field), '')

def cleaned(value):
    # 拿掉 <private>…</private>，去掉頭尾空白
    return PRIVATE.sub('', value).strip()

def read(given):
    # given：交接檔的內容。回 {'said', 'answer', 'files', 'previous'}：使用者那一句、主 AI 這一輪的文字（最後一則用 hook 給的，對話檔可能還沒寫到）、讀改過的檔（正規化、不重複）、上一輪主 AI 的最後一段文字
    rows = [edge.json_of(line, {}) for line in edge.read_lines(given['transcript_path'])]
    start, end = _bounds(rows, given['prompt_id'])
    segment = rows[start:end]
    # 上一輪主 AI 的最後一段文字：使用者這一句常是在回答它（例：「3.全域 5.不用」），沒有它看不懂
    previous = [edge.peek(piece, ('text',), '') for piece in _pieces(rows[:start], 'assistant', 'text')][-1:]
    texts = [edge.peek(piece, ('text',), '') for piece in _pieces(segment, 'assistant', 'text')]
    last = given['last_assistant_message']
    answer = [*filter(lambda piece: piece.strip() != last.strip(), texts), last]
    files = list(dict.fromkeys(map(edge.normalized_path, filter(None, map(_file, _pieces(segment, 'assistant', 'tool_use'))))))
    return {'said': cleaned(_said(segment)), 'answer': cleaned('\n\n'.join(filter(None, answer))), 'files': files,
            'previous': cleaned(''.join(previous))[-text.LIMITS['previous_max_chars']:]}

def material(turn):
    # 交給背景 AI 的這一輪：照 turn_max_chars 截斷，保留結尾（最後的結論在後面）
    said = next(filter(None, [turn['said'], T['nothing_said']]))
    files = next(filter(None, ['\n'.join(turn['files']), T['no_files']]))
    previous = next(filter(None, [turn['previous'], T['no_previous']]))
    body = text.fill(T['template'], said=said, answer=turn['answer'], files=files)
    return text.fill(T['previous'], previous=previous) + body[-text.LIMITS['turn_max_chars']:]

def trivial(turn):
    # 不用交給背景 AI 的一輪：沒有讀改任何檔，使用者的話加上最後的回答也很短（例：「好」「收到」）
    return (not turn['files']) & (len(turn['said']) + len(turn['answer']) < text.LIMITS['skip_below_chars'])

def _asks(row):
    # 這一列是不是使用者說的一句話（有文字；工具結果也是 user，但沒有文字）
    return (edge.peek(row, ('type',), '') == 'user') & bool(_pieces([row], 'user', 'text'))

def last_answer(path):
    # 你送出這一句時，主 AI 上一則回覆的文字：對話檔裡最後一句使用者的話之後，主 AI 寫的每一段文字（你這一句可能是在回它）
    rows = [edge.json_of(line, {}) for line in edge.read_lines(path)]
    start = max((pair[0] + 1 for pair in filter(lambda pair: _asks(pair[1]), enumerate(rows))), default=0)
    texts = [edge.peek(piece, ('text',), '') for piece in _pieces(rows[start:], 'assistant', 'text')]
    return cleaned('\n'.join(texts))[-text.LIMITS['previous_max_chars']:]
