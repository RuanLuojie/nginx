#!/usr/bin/env python3
# 一輪的背景工作（knowledge.py 在一輪結束時開的脫鉤子行程）：備份、讀這一輪、問背景 AI 要新增改寫刪掉哪幾條、照資料庫的限制寫進去，被擋的帶原因再問一次
import functools, json, os, re, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from kn import db, edge, render, seek, text, turn

W = text.config['writer']
H = text.config['hook']
L = text.LIMITS
CODES = W['codes']

def blank(value):
    # 沒給的欄（None）當成空字串
    return {None: ''}.get(value, value)

def first(steps):
    # 照順序做每一步，第一個回了原因（被擋）的就停下，回那個原因；全部做完回 ''
    return next(filter(None, (step() for step in steps)), '')

# ---- 備份：每天第一次背景工作時做，留最近 backup_keep 份 ----
BACKUPS = text.DATA / 'backup'

# 每天的備份檔名（knowledge-日期.db）；升級前的備份（knowledge-before-v4.db 這種）不是每天的，不算在份數裡、也不刪
DAILY_NAME = re.compile('^' + re.escape(W['backup_name']).replace(re.escape('{{day}}'), r'\d{4}-\d{2}-\d{2}') + '$')

def _backup(connection):
    edge.backup(connection, BACKUPS / text.fill(W['backup_name'], day=edge.today()))
    days = list(filter(DAILY_NAME.match, edge.listdir(BACKUPS)))
    [edge.remove(BACKUPS / old) for old in days[:-L['backup_keep']]]

# 判斷 J1：今天的備份在不在 → 不做、或備份並清掉舊的
DAILY = {True: lambda connection: None, False: _backup}

# ---- 背景 AI ----
ENV_RULES = [(re.compile(rule['pattern']), rule['keep']) for rule in W['env_rules']]

def writer_env():
    # 判斷 J2：照順序，第一條符合的決定這個環境變數留不留：拿掉 Claude Code 自己的（主 AI 的對話設定不漏過去），留登入和雲端供應商的；再加上 HARDSKILL_INTERNAL=1（它自己的對話不觸發 knowledge）
    kept = dict(filter(lambda pair: next(filter(lambda rule: rule[0].match(pair[0]), ENV_RULES))[1], os.environ.items()))  # 判斷用 J2
    return {**kept, **W['env_set']}

# 背景 AI 的問法：說明、輸出格式、結果在哪一欄
STAGES = {'write': {'prompt': 'prompt-write', 'schema': 'schema-write.json', 'key': 'ops'},
          'says': {'prompt': 'prompt-says', 'schema': 'schema-says.json', 'key': 'items'}}

REQUEST = re.compile(W['request_pattern'])

# 判斷 J11：背景 AI 是不是被模型的安全機制擋下（回的 stop_reason 是 refusal）→ 原因寫「被擋」和 Request ID、或寫一般的「沒有回出結果」
# <remarks>被擋時 claude -p 回 is_error、stop_reason refusal，Request ID 只出現在 result 的錯誤訊息裡；Sonnet 5.5、Opus 5.5 這類帶安全分類器的模型，換哪台電腦都一樣會擋</remarks>
WHY = {True: lambda said: text.fill(W['writer_refused'], request=next(iter(REQUEST.findall(said)), W['no_request'])),
       False: lambda said: W['writer_failed']}

def _asked(stage, question):
    # 問背景 AI 一次：回 {'values', 'ok', 'why'}；跑不起來、逾時、被擋、回的不合格式（structured_output 沒有那一欄）都是 ok False，why 是沒寫進去的原因
    spec = STAGES[stage]
    values = {'model': L['writer_model'], 'schema': text.raw(spec['schema']), 'system': text.say(spec['prompt'])}
    command = [edge.claude_executable(), *(text.fill(part, **values) for part in W['arguments'])]
    done = edge.run(command, edge.ensure_dir(text.DATA / 'writer'), question, L['job_timeout_ms'] / 1000, writer_env())
    result = edge.json_of(done['stdout'], {})
    answer = edge.peek(result, ('structured_output',), {})
    ok = (done['code'] == 0) & (not edge.peek(result, ('is_error',), True)) & (spec['key'] in answer)
    found = edge.peek(answer, (spec['key'],), [])
    refused = edge.peek(result, ('stop_reason',), '') == W['refusal_stop']
    edge.log('writer', stage=stage, code=done['code'], ok=ok, refused=refused, cost=edge.peek(result, ('total_cost_usd',), 0.0), count=len(found), chars=len(question))
    return {'values': found, 'ok': ok, 'why': WHY[refused](edge.peek(result, ('result',), ''))}  # 判斷用 J11

def ask(question):
    # 問「怎麼寫進知識庫」：回 {'ops', 'ok', 'why'}
    answer = _asked('write', question)
    return {'ops': list(map(shaped_op, answer['values'])), 'ok': answer['ok'], 'why': answer['why']}

# ---- 背景 AI 交來的一項：入口整理一次（名稱正規化；沒給的欄是 None；uses、files、names、keywords、says 另記有沒有給）----
CUE_KEYS = ('names', 'keywords', 'says')
def _text(raw, key, clean):
    return next(map(clean, filter(None, [edge.shaped(raw.get(key), '').strip()])), None)

def shaped_op(given):
    raw = edge.shaped(given, {})
    return {'op': edge.shaped(raw.get('op'), ''), 'ref': edge.shaped(raw.get('ref'), ''), 'id': edge.shaped(raw.get('id'), 0), 'version': edge.shaped(raw.get('version'), 0),
            'type': _text(raw, 'type', str), 'subject': _text(raw, 'subject', db.name), 'aspect': _text(raw, 'aspect', db.name),
            'content': _text(raw, 'content', str), 'reason': _text(raw, 'reason', str),
            'uses': edge.shaped(raw.get('uses'), []), 'set_uses': isinstance(raw.get('uses'), list),
            'files': edge.shaped(raw.get('files'), []), 'set_files': isinstance(raw.get('files'), list),
            **{key: [value.strip() for value in map(lambda value: edge.shaped(value, ''), edge.shaped(raw.get(key), []))] for key in CUE_KEYS},
            **{'set_' + key: isinstance(raw.get(key), list) for key in CUE_KEYS}, 'raw': raw}

# ---- 寫一項 ----
class Batch:
    # 一次背景工作寫入時共用的：連線、這一輪讀改過的檔、背景 AI 看過完整內容的編號、同一批 create 的代號 → 編號
    def __init__(self, connection, files, seen):
        self.connection, self.files, self.seen, self.refs, self.touched = connection, set(files), set(seen), {}, []

# 判斷 J3：uses 的一項是什麼 → 編號照用；同一批 create 的代號換成編號（找不到是 0）；其他是 0
TARGETS = {int: lambda batch, value: value, str: lambda batch, value: batch.refs.get(value, 0)}

def _uses(batch, item_id, op):
    # 給了 uses 才整份換掉；有找不到的代號就擋
    targets = [edge.lookup(TARGETS, type(value), lambda batch, value: 0)(batch, value) for value in op['uses']]  # 判斷用 J3
    replace = lambda: first([lambda: {True: CODES['unknown_ref'], False: ''}[0 in targets], lambda: edge.refused(lambda: db.set_uses(batch.connection, item_id, targets))])
    return {True: replace, False: lambda: ''}[op['set_uses']]()

def _files(batch, item_id, op):
    # 給了 files 才整份換掉；只留這一輪讀改過的檔
    paths = list(filter(batch.files.__contains__, map(edge.normalized_path, filter(None, (edge.shaped(value, '') for value in op['files'])))))
    return {True: lambda: edge.refused(lambda: db.set_files(batch.connection, item_id, paths)), False: lambda: ''}[op['set_files']]()

def _cues(batch, item_id, op):
    # 給了 names 就加進這條的東西的叫法（叫法只會越來越多，不會整份換掉：別條知識也在用）；給了 keywords、says 就整份換掉
    # 判斷 J10：names、keywords、says 各有沒有給 → 寫、或不動
    subject = db.items(batch.connection, [item_id])[0]['subject']
    names = {True: lambda: edge.refused(lambda: db.add_names(batch.connection, subject, op['names'])), False: lambda: ''}[op['set_names']]  # 判斷用 J10
    kinds = [{True: lambda kind=kind, key=key: edge.refused(lambda: db.set_cues(batch.connection, item_id, kind, op[key])), False: lambda: ''}[op['set_' + key]]
             for kind, key in (('keyword', 'keywords'), ('say', 'says'))]  # 判斷用 J10
    return first([names, *kinds])

def _seen(batch, item_id):
    # 改寫、刪掉之前要看過完整內容
    return {True: '', False: CODES['unseen']}[item_id in batch.seen]

def _counted(holder):
    # 改寫、刪掉時版本對不上（別的對話先改了，或編號不是知識）是 0 列
    return {0: CODES['version']}.get(holder['count'], '')

def _create(batch, op):
    holder = {}
    reason = first([lambda: edge.refused(lambda: holder.update(id=db.insert_item(batch.connection, op))),
                    lambda: _uses(batch, holder['id'], op), lambda: _files(batch, holder['id'], op), lambda: _cues(batch, holder['id'], op)])
    return reason, lambda: (batch.refs.update({op['ref']: holder['id']}), batch.seen.add(holder['id']), batch.touched.append(holder['id']))

def _rewrite(batch, op):
    holder = {}
    reason = first([lambda: _seen(batch, op['id']), lambda: edge.refused(lambda: holder.update(count=db.update_item(batch.connection, op))),
                    lambda: _counted(holder), lambda: _uses(batch, op['id'], op), lambda: _files(batch, op['id'], op), lambda: _cues(batch, op['id'], op)])
    return reason, lambda: batch.touched.append(op['id'])

def _delete(batch, op):
    holder = {}
    reason = first([lambda: _seen(batch, op['id']), lambda: edge.refused(lambda: holder.update(count=db.delete_item(batch.connection, op['id'], op['version']))),
                    lambda: _counted(holder)])
    return reason, lambda: None

# 判斷 J4：背景 AI 交來的是哪一種 → 怎麼寫；不認得的直接擋
OPS = {'create': _create, 'rewrite': _rewrite, 'delete': _delete}

# 判斷 J5：這一項有沒有被擋 → 退回這一項（ROLLBACK TO）、或保留並做寫成之後的事（記下代號、算看過）
ENDS = {True: lambda batch, after: batch.connection.execute('ROLLBACK TO op').execute('RELEASE op'),
        False: lambda batch, after: (batch.connection.execute('RELEASE op'), after())}

def apply_one(batch, op):
    # 一項包在自己的 SAVEPOINT 裡：被擋就只退回這一項；回被擋的原因（沒被擋是 ''）
    batch.connection.execute('SAVEPOINT op')
    reason, after = edge.lookup(OPS, op['op'], lambda batch, op: (CODES['bad_op'], lambda: None))(batch, op)  # 判斷用 J4
    ENDS[bool(reason)](batch, after)  # 判斷用 J5
    return reason

def apply_all(batch, ops):
    # 照順序寫每一項；回被擋的 [(項目, 原因)]
    return list(filter(lambda pair: pair[1], ((op, apply_one(batch, op)) for op in ops)))

# ---- 被擋的原因（資料庫給的字 → 給背景 AI 看的說明）----
EXPLAINED = [(re.compile(rule['pattern']), rule['message']) for rule in W['explain']]

def explain(reason):
    # 判斷 J6：照順序第一條符合的說明；都不符合就附上資料庫原本的字
    return next(map(lambda rule: rule[1], filter(lambda rule: rule[0].search(reason), EXPLAINED)), text.fill(W['explain_other'], reason=reason))  # 判斷用 J6

# ---- 被擋的再問一次 ----
def _related(batch, rejected):
    # 被擋的項目牽涉到的知識：它要改寫、刪掉、用到的編號，和新建時撞名的那一條
    ids = [*(op['id'] for op, reason in rejected), *(value for op, reason in rejected for value in filter(lambda value: isinstance(value, int), op['uses']))]
    clashes = [row for op, reason in rejected for row in db.same_name(batch.connection, blank(op['subject']), blank(op['aspect']))]
    return db.items(batch.connection, [*ids, *(row['id'] for row in clashes)])

def retry(batch, rejected):
    # 帶著被擋的項目、原因、相關知識的現況再問一次，只寫回來的那幾項；回還是被擋的
    related = _related(batch, rejected)
    batch.seen.update(row['id'] for row in related)
    listed = '\n'.join(text.fill(W['rejected_line'], op=json.dumps(op['raw'], ensure_ascii=False), why=explain(reason)) for op, reason in rejected)
    known = render.items(related, L['get_max_chars'])[0]
    answer = ask(text.fill(W['retry_question'], rejected=listed, known=next(filter(None, [known, W['nothing_known']]))))
    return {True: lambda: apply_all(batch, answer['ops']), False: lambda: rejected}[answer['ok']]()

# 判斷 J7：還有沒有被擋的 → 再問一次、或不用再問
ROUNDS = {True: retry, False: lambda batch, rejected: rejected}

# ---- 寫一輪：交給背景 AI 這一輪和講同一件事的舊知識（完整內容），一次決定新增、改寫或刪掉 ----
# 講同一件事的舊知識：這一輪讀改的檔綁的，加上使用者這一句會拿到的（hooks/kn/find.py，跟你送出時給主 AI 的是同一套），再加上用這一輪的字在全文索引對上的（db.matched：每一條都有的字不算數）。
# 給的是有對上的那幾條，不是整個知識庫，所以知識總數變多時，每一輪交出去的字不會跟著變多
def write(connection, material):
    text_of_turn = ' '.join([material['said'], material['previous'], material['answer']])
    found = seek.chosen(connection, material['said'], '\n'.join([material['previous'], material['answer']]))
    related = db.items(connection, [*db.bound(connection, material['files']), *found, *db.matched(connection, text_of_turn)])
    known, shown = render.items(related, L['get_max_chars'])
    answer = ask(text.fill(W['question'], known=next(filter(None, [known, W['nothing_known']])), turn=turn.material(material)))
    batch = Batch(connection, material['files'], [row['id'] for row in shown])
    return {True: lambda: _finished(batch, answer['ops']), False: lambda: ('failed', answer['why'])}[answer['ok']]()

# ---- 寫完之後：替這一輪新增、改寫的知識多寫幾句使用者可能的說法（doc2query），再把要找的詞切好 ----
def _says(batch):
    # 一次問完這一輪動到的每一條；只收這幾條的編號；問不到就算了（知識已經寫進去，只是少了說法）
    rows = db.items(batch.connection, dict.fromkeys(batch.touched))
    listed = '\n\n'.join(text.fill(W['says_line'], id=row['id'], subject=render.safe(row['subject']), content=render.safe(row['content'])) for row in rows)
    answer = _asked('says', listed)
    wanted = {row['id'] for row in rows}
    found = [edge.shaped(value, {}) for value in answer['values']]
    [db.add_cues(batch.connection, entry['id'], 'say', entry['says'])
     for entry in filter(lambda entry: entry['id'] in wanted, ({'id': edge.shaped(value.get('id'), 0), 'says': [edge.shaped(say, '') for say in edge.shaped(value.get('says'), [])]} for value in found))]

# 判斷 J9：這一輪有沒有新增、改寫到知識 → 補說法、或不用補
SAYS = {True: _says, False: lambda batch: None}

def _finished(batch, ops):
    rejected = functools.reduce(lambda left, round_: ROUNDS[bool(left)](batch, left), range(L['write_retry_max']), apply_all(batch, ops))  # 判斷用 J7
    SAYS[bool(batch.touched)](batch)  # 判斷用 J9
    seek.refresh(batch.connection)
    dropped = '；'.join(text.fill(W['dropped_line'], op=op['op'], name=next(filter(None, ['.'.join(filter(None, [op['subject'], op['aspect']])), str(op['id'])])), why=explain(reason))
                       for op, reason in rejected)
    return 'done', dropped

# 判斷 J8：這一輪要不要交給背景 AI → 跳過、或寫
STEPS = {True: lambda connection, material: ('skipped', ''), False: write}

def run(connection, row):
    DAILY[edge.exists(BACKUPS / text.fill(W['backup_name'], day=edge.today()))](connection)  # 判斷用 J1
    handoff = turn.handoff(row['turn_key'])
    material = turn.read(edge.completed(edge.read_json(handoff, {}), H['handoff_defaults']))
    outcome, reason = STEPS[turn.trivial(material)](connection, material)  # 判斷用 J8
    db.finish(connection, row['id'], outcome, reason)
    edge.remove(handoff)
    edge.log('job', job=row['id'], outcome=outcome, files=len(material['files']), dropped=reason)

def main():
    connection = db.connect()
    [run(connection, row) for row in db.job(connection, edge.json_of(''.join(sys.argv[1:2]), 0))]

edge.sqlite(main, None)
