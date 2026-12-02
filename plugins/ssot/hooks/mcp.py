#!/usr/bin/env python3
# knowledge 給主 AI 用的 MCP 工具：只有 knowledge_get（照編號或對象名稱取知識的完整內容，加上它們用到的）。Claude Code 用標準輸入輸出跟它講話（一行一個 JSON-RPC 2.0 訊息）
import json, os, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from kn import db, edge, render, text

M = text.config['mcp']
L = text.LIMITS

def _wanted(arguments):
    # 要的編號（整數）和對象名稱（字串），合計最多 get_max_names 個
    ids = list(filter(lambda value: type(value) is int, edge.shaped(arguments.get('ids'), [])))
    subjects = list(filter(None, (edge.shaped(value, '').strip() for value in edge.shaped(arguments.get('subjects'), []))))
    return ids[:L['get_max_names']], subjects[:max(0, L['get_max_names'] - len(ids))]

def _missing(ids, subjects, found):
    # 要的編號、對象裡找不到的，各一行「沒有這條知識」
    have_ids = {row['id'] for row in found}
    have_subjects = {row['subject'].casefold() for row in found}
    return [*(text.fill(M['missing_id'], id=key) for key in filter(lambda key: key not in have_ids, ids)),
            *(text.fill(M['missing_subject'], subject=render.safe(subject)) for subject in filter(lambda subject: db.name(subject).casefold() not in have_subjects, subjects))]

def knowledge_get(connection, arguments):
    # 照編號、對象名稱取知識，加上用到的（追 uses_depth 層），放到 get_max_chars 字為止；找不到的也說。主 AI 自己要的，給過也照給，不記 given
    ids, subjects = _wanted(arguments)
    base = [*db.items(connection, ids), *db.named(connection, subjects)]
    found = db.with_reach(connection, base, L['uses_depth'])
    body = render.items(found, L['get_max_chars'])[0]
    said = '\n'.join(filter(None, [*_missing(ids, subjects, base), render.block(body, M['head'])]))
    return {'text': next(filter(None, [said, M['nothing_asked']])), 'error': False}

# 判斷 M1：哪個工具
HANDLERS = {'knowledge_get': knowledge_get}

def _unknown(connection, arguments):
    return {'text': M['unknown_tool'], 'error': True}

def _call(params):
    # tools/call：跑工具；資料庫出錯回一段說明
    name = edge.peek(params, ('name',), '')
    reply = edge.sqlite(lambda: edge.lookup(HANDLERS, name, _unknown)(db.connect(), edge.peek(params, ('arguments',), {})), {'text': M['failed'], 'error': True})  # 判斷用 M1
    return {'result': {'content': [{'type': 'text', 'text': reply['text']}], 'isError': reply['error']}}

TOOLS = [{'name': 'knowledge_get', 'description': text.say('tool-knowledge_get'), 'annotations': {'readOnlyHint': True},
          'inputSchema': {'type': 'object', 'additionalProperties': False, 'properties': {
              'ids': {'type': 'array', 'items': {'type': 'integer'}, 'description': M['ids_description']},
              'subjects': {'type': 'array', 'items': {'type': 'string'}, 'description': M['subjects_description']}}}}]

def _initialize(params):
    return {'result': {'protocolVersion': next(filter(None, [edge.peek(params, ('protocolVersion',), ''), M['protocol_version']])), 'capabilities': {'tools': {}},
                       'serverInfo': {'name': M['server_name'], 'version': M['server_version']}}}

def _envelope(message, reply):
    return {'jsonrpc': '2.0', 'id': message['id'], **reply}

def _method(name, handler):
    # 一種方法的一列：(是這個方法, 怎麼回)
    return (lambda message: edge.peek(message, ('method',), '') == name, lambda message: [_envelope(message, handler(edge.peek(message, ('params',), {})))])

# 判斷 M2：收到哪一種訊息 → 怎麼回（照順序，第一個符合的算數）：不是 JSON 物件回解析錯誤；沒有 id 的是通知，不用回；四種方法；其他是「沒有這個方法」
ANSWERS = [
    (lambda message: not message, lambda message: [{'jsonrpc': '2.0', 'id': None, 'error': {'code': -32700, 'message': M['parse_error']}}]),
    (lambda message: 'id' not in message, lambda message: []),
    _method('initialize', _initialize),
    _method('tools/list', lambda params: {'result': {'tools': TOOLS}}),
    _method('tools/call', _call),
    _method('ping', lambda params: {'result': {}}),
    (lambda message: True, lambda message: [_envelope(message, {'error': {'code': -32601, 'message': M['unknown_method']}})]),
]

for line in filter(bytes.strip, sys.stdin.buffer):
    message = edge.json_of(line, {})
    [edge.stdout_write(json.dumps(answer, ensure_ascii=False) + '\n') for answer in next(filter(lambda row: row[0](message), ANSWERS))[1](message)]  # 判斷用 M2
