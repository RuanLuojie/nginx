#!/usr/bin/env python3
# 整理一段對話的背景工作（knowledge.py 在對話壓縮前、結束時開的脫鉤子行程；開新對話時也開一支補整理）：備份、從上次整理到的地方讀到檔尾、
# 問背景 AI 要新增改寫刪掉哪幾條、照資料庫的限制寫進去，被擋的帶原因再問
import itertools, json, os, re, sys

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

# 每天的備份檔名（knowledge-日期.db）；升級前的備份（knowledge-before-v4.db 這種）不是每天的，不算在份數裡
DAILY_NAME = re.compile('^' + re.escape(W['backup_name']).replace(re.escape('{{day}}'), r'\d{4}-\d{2}-\d{2}') + '$')
BEFORE_NAME = re.compile(W['before_backup_pattern'])

def _backup(connection):
    edge.backup(connection, BACKUPS / text.fill(W['backup_name'], day=edge.today()))
    days = list(filter(DAILY_NAME.match, edge.listdir(BACKUPS)))
    [edge.remove(BACKUPS / old) for old in days[:-L['backup_keep']]]
    # 升級前的備份照每天備份的期限刪：每天的備份已經留滿 backup_keep 份、而且它比留下來最舊的那一份還舊，就刪（沒留滿時 oldest 是 0，一份都不刪）
    kept = days[-L['backup_keep']:]
    oldest = min(map(edge.mtime, (BACKUPS / day for day in kept)), default=0.0) * (len(kept) >= L['backup_keep'])
    [edge.remove(BACKUPS / old) for old in filter(lambda name: edge.mtime(BACKUPS / name) < oldest, filter(BEFORE_NAME.match, edge.listdir(BACKUPS)))]

# 判斷：今天的備份在不在 → 不做、或備份並清掉舊的
DAILY = {True: lambda connection: None, False: _backup}

# ---- 背景 AI ----
ENV_RULES = [(re.compile(rule['pattern']), rule['keep']) for rule in W['env_rules']]

def writer_env():
    # 判斷：照順序，第一條符合的決定這個環境變數留不留：拿掉 Claude Code 自己的（主 AI 的對話設定不漏過去），留登入和雲端供應商的；再加上 SSOT_INTERNAL=1（它自己的對話不觸發 knowledge）
    kept = dict(filter(lambda pair: next(filter(lambda rule: rule[0].match(pair[0]), ENV_RULES))[1], os.environ.items()))
    return {**kept, **W['env_set']}

# 背景 AI 的問法：說明、輸出格式、結果在哪一欄（關鍵詞和說法在同一次一起填，不另外再問）
STAGES = {'write': {'prompt': 'prompt-write', 'schema': 'schema-write.json', 'key': 'ops'}}

REQUEST = re.compile(W['request_pattern'])
TOO_LONG = re.compile(W['too_long_pattern'])
FALLBACKS = W['fallback_models']

# 判斷：背景 AI 是不是被模型的安全機制擋下（回的 stop_reason 是 refusal）→ 原因寫「被擋」和 Request ID、或寫一般的「沒有回出結果」
# <remarks>被擋時 claude -p 回 stop_reason refusal，Request ID 只出現在 result 的錯誤訊息裡；Sonnet 5.5、Opus 5.5 這類帶安全分類器的模型，換哪台電腦都一樣會擋</remarks>
WHY = {True: lambda said: text.fill(W['writer_refused'], request=next(iter(REQUEST.findall(said)), W['no_request'])),
       False: lambda said: W['writer_failed']}

def model():
    # 背景 AI 用的模型：使用者在外掛選項 model 選的（Claude Code 把選項放在環境變數 CLAUDE_PLUGIN_OPTION_MODEL 交給 hook，hook 開的背景工作照樣拿得到）；沒選就用 writer_model
    return next(filter(None, [edge.environ(W['model_env']).strip(), L['writer_model']]))

def _kind(done, result, ok):
    # 這次問的結果是哪一種（照順序第一個符合的）：
    # ok 寫得進去；bad_model 沒有這個模型（使用者填錯）；refused 被安全機制擋下；
    # split 這一段太大（讀不下、交回的寫不完、跑超過時間）切小就可能過；failed 其他（claude 跑不起來、登入、網路…），切小也沒用
    stop = edge.peek(result, ('stop_reason',), '')
    checks = [(ok, 'ok'),
              (edge.peek(result, ('api_error_type',), '') == W['missing_model'], 'bad_model'),
              (stop == W['refusal_stop'], 'refused'),
              (stop in W['split_stops'], 'split'),
              (bool(TOO_LONG.search(edge.peek(result, ('result',), ''))), 'split'),
              (done['timeout'], 'split'),
              (True, 'failed')]
    return next(kind for hit, kind in filter(lambda check: check[0], checks))

def _asked(stage, question, chosen):
    # 用 chosen 這個模型問背景 AI 一次：回 {'values', 'ok', 'why', 'kind', 'models'}；models 是這次實際跑的模型（找備援用）；跑不起來、逾時、被擋、回的不合格式（structured_output 沒有那一欄）都是 ok False
    spec = STAGES[stage]
    values = {'model': chosen, 'schema': text.raw(spec['schema']), 'system': text.say(spec['prompt'])}
    command = [edge.claude_executable(), *(text.fill(part, **values) for part in W['arguments'])]
    done = edge.run(command, edge.ensure_dir(text.DATA / 'writer'), question, L['job_timeout_ms'] / 1000, writer_env())
    result = edge.json_of(done['stdout'], {})
    answer = edge.peek(result, ('structured_output',), {})
    ok = (done['code'] == 0) & (not edge.peek(result, ('is_error',), True)) & (spec['key'] in answer)
    found = edge.peek(answer, (spec['key'],), [])
    kind = _kind(done, result, ok)
    edge.log('writer', stage=stage, model=chosen, code=done['code'], ok=ok, kind=kind, cost=edge.peek(result, ('total_cost_usd',), 0.0), count=len(found), chars=len(question))
    return {'values': found, 'ok': ok, 'kind': kind, 'models': [*edge.peek(result, ('modelUsage',), {}), chosen],
            'why': WHY[kind == 'refused'](edge.peek(result, ('result',), ''))}

def ask(question, chosen):
    # 問「怎麼寫進知識庫」：回 {'ops', 'ok', 'why', 'kind', 'models'}
    answer = _asked('write', question, chosen)
    return {**answer, 'ops': list(map(shaped_op, answer['values']))}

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
            'distinct': list(filter(lambda value: type(value) is int, edge.shaped(raw.get('distinct'), []))),
            **{key: [value.strip() for value in map(lambda value: edge.shaped(value, ''), edge.shaped(raw.get(key), []))] for key in CUE_KEYS},
            **{'set_' + key: isinstance(raw.get(key), list) for key in CUE_KEYS}, 'raw': raw}

# ---- 寫一項 ----
class Batch:
    # 一次背景工作寫入時共用的：連線、這一輪讀改過的檔、背景 AI 看過完整內容的編號、同一批 create 的代號 → 編號
    # chosen：這一段用哪個模型問（沒給是使用者選的）；renew：每次問背景 AI 前延長這次整理的時限
    def __init__(self, connection, files, seen, chosen='', renew=lambda: None):
        self.connection, self.files, self.seen, self.refs, self.touched = connection, set(files), set(seen), {}, []
        self.model, self.renew, self.broken = next(filter(None, [chosen, model()])), renew, ''
        self.prep = seek.prepared(connection)

# 判斷：uses 的一項是什麼 → 編號照用；同一批 create 的代號換成編號（找不到是 0）；其他是 0
TARGETS = {int: lambda batch, value: value, str: lambda batch, value: batch.refs.get(value, 0)}

def _uses(batch, item_id, op):
    # 給了 uses 才整份換掉；有找不到的代號就擋
    targets = [edge.lookup(TARGETS, type(value), lambda batch, value: 0)(batch, value) for value in op['uses']]
    replace = lambda: first([lambda: {True: CODES['unknown_ref'], False: ''}[0 in targets], lambda: edge.refused(lambda: db.set_uses(batch.connection, item_id, targets))])
    return {True: replace, False: lambda: ''}[op['set_uses']]()

def _files(batch, item_id, op):
    # 給了 files 才整份換掉；只留這一輪讀改過的檔
    paths = list(filter(batch.files.__contains__, map(edge.normalized_path, filter(None, (edge.shaped(value, '') for value in op['files'])))))
    return {True: lambda: edge.refused(lambda: db.set_files(batch.connection, item_id, paths)), False: lambda: ''}[op['set_files']]()

def _cues(batch, item_id, op):
    # 給了 names 就加進這條的東西的叫法（叫法只會越來越多，不會整份換掉：別條知識也在用）；給了 keywords、says 就整份換掉
    # 判斷：names、keywords、says 各有沒有給 → 寫、或不動
    subject = db.items(batch.connection, [item_id])[0]['subject']
    names = {True: lambda: edge.refused(lambda: db.add_names(batch.connection, subject, op['names'])), False: lambda: ''}[op['set_names']]
    kinds = [{True: lambda kind=kind, key=key: edge.refused(lambda: db.set_cues(batch.connection, item_id, kind, op[key])), False: lambda: ''}[op['set_' + key]]
             for kind, key in (('keyword', 'keywords'), ('say', 'says'))]
    return first([names, *kinds])

def _seen(batch, item_id):
    # 改寫、刪掉之前要看過完整內容
    return {True: '', False: CODES['unseen']}[item_id in batch.seen]

def _counted(holder):
    # 改寫、刪掉時版本對不上（別的對話先改了，或編號不是知識）是 0 列
    return {0: CODES['version']}.get(holder['count'], '')

def _same(batch, op):
    # 新增前由程式核對有沒有重複：用這一條的名稱、面向、內容去比全部舊知識，找出跟它互相最像的那幾條（seek.same_as），
    # 對得上的就退回（附上那幾條的完整內容，見 _related），請背景 AI 判斷：是同一件事就改寫那一條，確定不同才在 distinct 填編號再交。
    # 判斷還是 AI 做，但程式保證它在判斷之前一定看過那幾條（不靠 AI 自己記得用同一個名稱）
    said = ' '.join(filter(None, [op['subject'], op['aspect'], op['content']]))
    found = seek.same_as(batch.connection, batch.prep, said, frozenset(op['distinct']))
    return {True: '', False: CODES['maybe_same'] + ':' + ','.join(map(str, found))}[not found]

def _create(batch, op):
    holder = {}
    reason = first([lambda: _same(batch, op), lambda: edge.refused(lambda: holder.update(id=db.insert_item(batch.connection, op))),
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

# 判斷：背景 AI 交來的是哪一種 → 怎麼寫；不認得的直接擋
OPS = {'create': _create, 'rewrite': _rewrite, 'delete': _delete}

# 判斷：這一項有沒有被擋 → 退回這一項（ROLLBACK TO）、或保留並做寫成之後的事（記下代號、算看過）
ENDS = {True: lambda batch, after: batch.connection.execute('ROLLBACK TO op').execute('RELEASE op'),
        False: lambda batch, after: (batch.connection.execute('RELEASE op'), after())}

def apply_one(batch, op):
    # 一項包在自己的 SAVEPOINT 裡：被擋就只退回這一項；回被擋的原因（沒被擋是 ''）
    batch.connection.execute('SAVEPOINT op')
    reason, after = edge.lookup(OPS, op['op'], lambda batch, op: (CODES['bad_op'], lambda: None))(batch, op)
    ENDS[bool(reason)](batch, after)
    return reason

def apply_all(batch, ops):
    # 照順序寫每一項；回被擋的 [(項目, 原因)]
    return list(filter(lambda pair: pair[1], ((op, apply_one(batch, op)) for op in ops)))

# ---- 被擋的原因（資料庫給的字 → 給背景 AI 看的說明）----
EXPLAINED = [(re.compile(rule['pattern']), rule['message']) for rule in W['explain']]

def explain(reason):
    # 判斷：照順序第一條符合的說明；都不符合就附上資料庫原本的字
    return next(map(lambda rule: rule[1], filter(lambda rule: rule[0].search(reason), EXPLAINED)), text.fill(W['explain_other'], reason=reason))

# ---- 被擋的再問一次 ----
def _same_ids(reason):
    # 被核對成可能重複時，對上的那幾條的編號（原因寫成 maybe_same:編號,編號）
    return [int(value) for value in re.findall(r'\d+', reason.split(':', 1)[-1])][:len(reason) * reason.startswith(CODES['maybe_same'])]

def _related(batch, rejected):
    # 被擋的項目牽涉到的知識：它要改寫、刪掉、用到的編號，新建時撞名的那一條，和核對成可能重複的那幾條
    ids = [*(op['id'] for op, reason in rejected), *(value for op, reason in rejected for value in filter(lambda value: isinstance(value, int), op['uses'])),
           *(value for op, reason in rejected for value in _same_ids(reason))]
    clashes = [row for op, reason in rejected for row in db.same_name(batch.connection, blank(op['subject']), blank(op['aspect']))]
    return db.items(batch.connection, [*ids, *(row['id'] for row in clashes)])

def retry(batch, rejected):
    # 帶著被擋的項目、原因、相關知識的現況再問一次（同一個模型），只寫回來的那幾項；回還是被擋的。
    # 這次問沒有交回結果（被安全機制擋、逾時、跑不起來），記在 batch.broken：這一塊就不算寫成，下次重新整理
    related = _related(batch, rejected)
    batch.seen.update(row['id'] for row in related)
    listed = '\n'.join(text.fill(W['rejected_line'], op=json.dumps(op['raw'], ensure_ascii=False), why=explain(reason)) for op, reason in rejected)
    known = render.every(related)[0]
    batch.renew()
    answer = ask(text.fill(W['retry_question'], rejected=listed, known=next(filter(None, [known, W['nothing_known']]))), batch.model)
    batch.broken = {True: batch.broken, False: answer['why']}[answer['ok']]
    return {True: lambda: apply_all(batch, answer['ops']), False: lambda: []}[answer['ok']]()

# 判斷：還有沒有被擋的 → 再問一次、或不用再問
ROUNDS = {True: retry, False: lambda batch, rejected: rejected}

def rounds(batch, rejected):
    # 被擋的一直交回背景 AI 重寫；被擋的數量不再減少（重寫也避不開）就停，不數次數
    again = ROUNDS[bool(rejected)](batch, rejected)
    # 判斷：這次被擋的有沒有比上次少、而且還有剩 → 再來一次、或停
    return {True: lambda: rounds(batch, again), False: lambda: again}[0 < len(again) < len(rejected)]()

# ---- 整理一塊：交給背景 AI 這一塊和講同一件事的舊知識（完整內容），一次決定新增、改寫或刪掉 ----
# 講同一件事的舊知識：這一塊讀改的檔綁的、這一塊講到的東西的全部知識，加上這一塊裡使用者說的每一句照「給知識」會對上的
# （hooks/kn/find.py，跟你送出那一句時給主 AI 的是同一套，一句一句找，不是把整塊當成一句）。
# 講到的東西要給全部：只給重點詞對上的，例「日落時天空是紅的」就看不到「天空｜顏色：藍」，會另外新增一條。
# 給的是有講到、有對上的那幾條，不是整個知識庫，所以知識總數變多時，每一塊交出去的字不會跟著變多
def _related_to(connection, part):
    found = seek.chosen_each(connection, [(turn.own_words(said), previous) for said, previous in part['asks']])
    # 使用者自己點名的東西：那個東西的全部知識都給（主 AI 回答裡點名的，已經在上面當證據，不再整個給，回答很長、會講到很多東西）
    named = [row['id'] for row in db.named(connection, seek.mentioned(connection, '\n'.join(turn.own_words(said) for said, previous in part['asks'])))]
    return db.items(connection, [*db.bound(connection, part['files']), *named, *found])

def _asked_writer(connection, part, chosen, renew):
    known, shown = render.every(_related_to(connection, part))
    batch = Batch(connection, part['files'], [row['id'] for row in shown], chosen, renew)
    renew()
    answer = ask(text.fill(W['question'], known=next(filter(None, [known, W['nothing_known']])), turn=turn.material(part)), batch.model)
    return {True: lambda: _finished(batch, answer['ops']), False: lambda: answer}[answer['ok']]()

def write(connection, part, chosen='', renew=lambda: None):
    # 回 {'kind', 'why', 'models'}：kind 是 ok（寫完；why 是被資料庫擋下沒寫進去的項目）或 _kind 的其他種類。
    # 判斷：這一塊有沒有任何人說的話、主 AI 的回答 → 問背景 AI、或沒東西可整理（例：對話檔裡只有系統的列），直接算寫成，不花額度
    empty = lambda: {'kind': 'ok', 'why': '', 'models': [next(filter(None, [chosen, model()]))]}
    return {True: lambda: _asked_writer(connection, part, chosen, renew), False: empty}[bool(part['conversation'])]()

def _finished(batch, ops):
    rejected = rounds(batch, apply_all(batch, ops))
    seek.refresh(batch.connection)
    dropped = '；'.join(text.fill(W['dropped_line'], op=op['op'], name=next(filter(None, ['.'.join(filter(None, [op['subject'], op['aspect']])), str(op['id'])])), why=explain(reason))
                       for op, reason in rejected)
    # 判斷：重問的時候背景 AI 有沒有交回結果 → 寫成、或這一塊算失敗（已經寫進去的留著，位置不推，下次重新整理）
    return {True: {'kind': 'ok', 'why': dropped, 'models': [batch.model]},
            False: {'kind': 'failed', 'why': batch.broken, 'models': [batch.model]}}[not batch.broken]

# ---- 一塊整理不下來時：在使用者說的話之間對半切開；切到只剩一輪還被擋，換官方指定的備援模型、內容一字不改重跑 ----
# 每一塊的結果是 (開始列, 結束列, 結果, 原因)；結果是 done、fallback（不是用使用者選的模型寫的）、refused、failed。
# tried：這一塊已經用哪些模型問過，同一塊不會再用同一個模型問（不會在備援和預設模型之間來回）
def _piece(start, end, outcome, why):
    return [(start, end, outcome, why)]

def _halves(connection, paper, start, end, chosen, renew, single):
    # 判斷：這一塊還有沒有可以切開的地方（使用者說話的那幾列）→ 從中間那一個切開，前一半寫完、後一半才問（後一半看得到前一半剛寫好的知識）；或只剩一輪，交給 single
    places = turn.cuts(paper, start, end)
    middle = places[len(places) // 2:][:1]
    halves = lambda: [*_settle(connection, paper, start, middle[0], chosen, renew, frozenset()),
                      *_settle(connection, paper, middle[0], end, chosen, renew, frozenset())]
    return {True: halves, False: single}[bool(middle)]()

def _fallback(connection, paper, start, end, chosen, renew, tried, answer):
    # 這次跑的模型有官方指定的備援、而且這一塊還沒用它問過 → 用它重跑同一塊（內容一字不改）；沒有就是被擋，這一塊先不寫
    backup = next(filter(lambda name: name not in tried, (FALLBACKS[name] for name in filter(FALLBACKS.__contains__, answer['models']))), '')
    edge.log('fallback', start=start, end=end, model=chosen, backup=backup)
    return {True: lambda: _settle(connection, paper, start, end, backup, renew, tried),
            False: lambda: _piece(start, end, 'refused', answer['why'])}[bool(backup)]()

def _default_model(connection, paper, start, end, chosen, renew, tried, answer):
    # 沒有這個模型（使用者填錯，或帳號沒有這個備援模型）：判斷：這一塊用預設的問過沒有 → 改用預設的重跑、或算失敗
    return {True: lambda: _settle(connection, paper, start, end, L['writer_model'], renew, tried),
            False: lambda: _piece(start, end, 'failed', answer['why'])}[L['writer_model'] not in tried]()

def _refused(connection, paper, start, end, chosen, renew, tried, answer):
    return _halves(connection, paper, start, end, chosen, renew, lambda: _fallback(connection, paper, start, end, chosen, renew, tried, answer))

def _too_big(connection, paper, start, end, chosen, renew, tried, answer):
    return _halves(connection, paper, start, end, chosen, renew, lambda: _piece(start, end, 'failed', answer['why']))

def _written(connection, paper, start, end, chosen, renew, tried, answer):
    return _piece(start, end, {True: 'done', False: 'fallback'}[chosen == model()], answer['why'])

def _failed(connection, paper, start, end, chosen, renew, tried, answer):
    return _piece(start, end, 'failed', answer['why'])

# 判斷：這一塊問的結果是哪一種 → 接下來怎麼做
NEXT = {'ok': _written, 'bad_model': _default_model, 'refused': _refused, 'split': _too_big, 'failed': _failed}

def _settle(connection, paper, start, end, chosen, renew, tried):
    answer = write(connection, turn.segment(paper, start, end), chosen, renew)
    return NEXT[answer['kind']](connection, paper, start, end, chosen, renew, tried | {chosen}, answer)

# ---- 一段對話：只整理還沒寫成的地方（從沒整理過的新內容，和之前沒寫成的那幾塊）----
def _busy(connection, session):
    # 這段對話正在跑的整理：過了時限的寫失敗讓出來（那一塊下次重來）；回還有沒有正在跑的
    now = db.running(connection, session)
    [db.finish(connection, row['id'], 'failed', H['gave_up'], row['end_line']) for row in filter(lambda row: row['stuck'], now)]
    return any(not row['stuck'] for row in now)

def _wait(connection, session):
    # 等這段對話正在跑的整理做完（一直等到它結束或過了時限；用迴圈等，不會越等越深）
    [edge.sleep(L['job_wait_ms']) for _ in itertools.takewhile(lambda _: _busy(connection, session), itertools.count())]

def _still_mine(count):
    # 判斷：這次整理的紀錄還是不是自己的（過了時限會被別支寫成失敗、讓出去）→ 繼續、或停下這支（已經寫進去的知識留著）
    {0: lambda: edge.blocked(H['taken_over'])}.get(count, lambda: None)()

def _work(connection, job_id, session, path, paper, holes):
    DAILY[edge.exists(BACKUPS / text.fill(W['backup_name'], day=edge.today()))](connection)
    renew = lambda: _still_mine(db.renew(connection, job_id))
    pieces = [piece for start, end in holes for piece in _settle(connection, paper, start, end, model(), renew, frozenset())]
    # 搶來的那一列記成第一塊的結果，其他塊各記一列；寫成的（done、fallback）才算蓋到那幾列
    first = pieces[0]
    _still_mine(db.finish(connection, job_id, first[2], first[3], first[1]))
    [db.add_piece(connection, session, path, *piece) for piece in pieces[1:]]
    [edge.log('piece', job=job_id, start=piece[0], end=piece[1], outcome=piece[2], why=piece[3]) for piece in pieces]

def _place(connection, session, path, paper):
    # 從舊版搬來的整理紀錄（只記了那一輪的編號）對上這個對話檔的列數；對不上的（對話檔裡找不到那一輪）留著不動
    waiting = db.unplaced(connection, session)
    [db.place(connection, waiting[prompt], path, start, end) for prompt, (start, end) in turn.prompt_spans(paper, set(waiting)).items()]

def organize(connection, session, path):
    # 等這段對話正在跑的整理結束，再搶「還沒寫成的地方」；別支先搶到了就交給它。
    # 對話檔先只讀成一行一行的字，要用到哪一列才解那一列的 JSON（補整理時不用把每個舊對話檔整份解開）
    _wait(connection, session)
    paper = turn.transcript(path)
    _place(connection, session, path, paper)
    holes = db.gaps(db.covered(connection, session), len(paper))
    # 判斷：有沒有還沒寫成的地方 → 搶（從第一個空著的地方到檔尾）、或沒有要整理的
    claimed = {True: lambda: db.add_job(connection, session, path, holes[0][0], len(paper)), False: lambda: 0}[bool(holes)]()
    [_work(connection, job_id, session, path, paper, holes) for job_id in filter(None, [claimed])]

def catch_up(connection, current):
    # 開新對話時：先把知識切好的詞補齊（詞典、知識庫的詞表變了要重切；在背景做，你送出一句話時就不用等），
    # 再把裝好之後開過、對話檔還在、還沒整理完的舊對話補整理（正在開的這段不算）
    seek.refresh(connection)
    [organize(connection, session, path) for session, path in filter(lambda pair: (pair[0] != current) & edge.exists(pair[1]), db.known_sessions(connection))]

# 判斷：怎麼被叫起來的 → 開新對話時補整理（--catch-up 這段對話的編號）、或整理一段對話（對話編號 對話檔）
MODES = {True: lambda connection, args: catch_up(connection, ''.join(args[1:2])),
         False: lambda connection, args: organize(connection, ''.join(args[0:1]), ''.join(args[1:2]))}

def main():
    connection = db.connect()
    args = sys.argv[1:]
    MODES[''.join(args[:1]) == W['catch_up_flag']](connection, args)

edge.sqlite(main, None)
