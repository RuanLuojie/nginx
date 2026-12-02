#!/usr/bin/env python3
# SSOT 的 hook：對話開始重新計算給過哪些、你送出時給這句話對上的知識、讀改檔案前給綁在檔上的知識、一輪結束排背景工作、/ssot:forget 直接刪。入口把這次交來的整理一次，之後不再問有沒有
import json, os, re, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from kn import db, edge, render, seek, text, turn

H = text.config['hook']
R = text.config['render']
L = text.LIMITS
GIVEN = edge.completed(edge.json_of(edge.stdin_text(), {}), H['payload'])
EVENT = GIVEN['hook_event_name']
SESSION = GIVEN['session_id']
# 自動給過的紀錄記在誰身上：主 AI 是 session_id，子代理再加 /agent_id（子代理看到的，主 AI 沒看到）
WHO = '/'.join(filter(None, [SESSION, GIVEN['agent_id']]))

# 判斷 H1：有沒有要交給主 AI 的字 → hook 回什麼（沒有就什麼都不交）
REPLIES = {True: lambda event, context: {'hookSpecificOutput': {'hookEventName': event, 'additionalContext': context}}, False: lambda event, context: {}}

def _reply(event, context):
    return REPLIES[bool(context)](event, context)  # 判斷用 H1

# ---- 對話開始 ----
def opening(connection):
    # 新開、/clear、壓縮、繼續舊對話都一樣：之前自動給過的不算了（記一列 context），之後每一句話、每次讀改檔案重新照需要給。不給目錄：目錄會跟著知識變多而變長，每次開場都要花
    db.add_context(connection, SESSION)
    return {}

# ---- 讀改檔案前：綁在檔上的知識 ----
def before_file(connection):
    # 這個檔綁的知識和它們用到的，扣掉這段對話已經拿到這一版的；實際放進去的才記成給過
    path = edge.normalized_path(edge.peek(GIVEN, ('tool_input', edge.lookup(H['file_tools'], GIVEN['tool_name'], '')), ''))
    found = db.with_reach(connection, db.items(connection, db.bound(connection, [path])), L['uses_depth'])
    fresh = [row for row in filter(lambda row: WHO not in json.loads(row['given_keys']), found)]
    body, given = render.items(fresh, L['inject_max_chars'])
    db.add_given(connection, WHO, given)
    return _reply(EVENT, render.block(body, text.fill(R['file_head'], path=render.safe(path))))

# ---- 一輪結束：排背景工作（交接檔放這一輪的對話檔位置和最後的回答，背景工作做完就刪，不寫進資料庫）----

def _start(job_id):
    # 開脫鉤的子行程跑 job.py，不讓主 AI 等
    return edge.spawn_detached([sys.executable, '-B', str(text.ROOT / 'hooks' / 'job.py'), str(job_id)], str(text.DATA))

def _redo(connection, row):
    # 卡住的那一輪：還沒到次數上限就排下一次，到了就算失敗
    STUCK[row['attempt'] < L['job_attempts_max']](connection, row)  # 判斷用 H2

# 判斷 H2：卡住的背景工作還能不能再跑一次 → 排下一次並開跑、或寫失敗並刪掉交接檔
STUCK = {
    True: lambda connection, row: [_start(job_id) for job_id in filter(None, [db.add_job(connection, row['turn_key'], row['attempt'] + 1)])],
    False: lambda connection, row: (db.finish(connection, row['id'], 'failed', H['gave_up']), edge.remove(turn.handoff(row['turn_key']))),
}

def turn_end(connection):
    # 記一列 job（同一輪重複觸發只有第一次寫得進去），寫交接檔、開背景工作；順便處理卡住的、清掉過期的紀錄
    turn_key = '/'.join([SESSION, GIVEN['prompt_id']])
    edge.write_json(turn.handoff(turn_key), {key: GIVEN[key] for key in H['handoff']})
    [_start(job_id) for job_id in filter(None, [db.add_job(connection, turn_key, 1)])]
    [_redo(connection, row) for row in db.stuck(connection)]
    db.prune(connection, L['trail_keep_days'])
    return {}

# ---- 你送出：/ssot:forget，或給這句話對上的知識 ----
FORGET = re.compile(H['forget_pattern'])

def _forgot(connection, item_id):
    # 刪掉並說刪了什麼；沒有這條也說
    gone = db.forget(connection, item_id)
    said = [*(text.fill(R['forgot'], item=render.item(row)) for row in gone), text.fill(R['forget_missing'], id=item_id)]
    return {'decision': 'block', 'reason': said[0]}

def _recall(connection, said):
    # 你這句話要給的知識（hooks/kn/find.py：先找點名的東西，再給到你講的每個重點都有知識講到為止），加上它們用到的，
    # 扣掉這段對話已經拿到這一版的；放到 inject_max_chars 為止，實際放進去的才記成給過
    found = db.with_reach(connection, db.items(connection, seek.chosen(connection, said, turn.last_answer(GIVEN['transcript_path']))), L['uses_depth'])
    fresh = [row for row in filter(lambda row: WHO not in json.loads(row['given_keys']), found)]
    body, given = render.items(fresh, L['inject_max_chars'])
    db.add_given(connection, WHO, given)
    return _reply(EVENT, '\n\n'.join(filter(None, [_failures(connection), render.block(body, R['prompt_head'])])))

def _failures(connection):
    # 這段對話之前有哪幾輪沒寫進知識庫（例：背景 AI 被安全機制擋下）：告訴主 AI 一次，由它告訴使用者；說過的不再說
    failed = db.unshown_failures(connection, SESSION)
    db.add_shown(connection, SESSION, [row['id'] for row in failed])
    return render.notice(failed)

# 判斷 H3：使用者這一句是不是 /ssot:forget、有沒有給編號 → 刪、說用法、或給對上的知識（不是這個指令）
FORGETS = {
    (True, True): lambda connection, said, ids: _forgot(connection, int(ids[0])),
    (True, False): lambda connection, said, ids: {'decision': 'block', 'reason': R['forget_usage']},
    (False, False): lambda connection, said, ids: _recall(connection, said),
    (False, True): lambda connection, said, ids: _recall(connection, said),
}

def prompt(connection):
    said = GIVEN['prompt'].strip()
    ids = FORGET.findall(said)
    return FORGETS[(said.split(' ', 1)[0] == H['forget_command'], bool(ids))](connection, said, ids)  # 判斷用 H3

# 判斷 H4：哪個時間點 → 做什麼；背景 AI 自己的對話（HARDSKILL_INTERNAL=1）什麼都不做
EVENTS = {'SessionStart': opening, 'PreToolUse': before_file, 'Stop': turn_end, 'UserPromptSubmit': prompt}
RUNS = {True: lambda: {}, False: lambda: edge.sqlite(lambda: edge.lookup(EVENTS, EVENT, lambda connection: {})(db.connect()), {})}

edge.stdout_write(json.dumps(RUNS[edge.environ(H['internal_env']) == '1'](), ensure_ascii=False))  # 判斷用 H4
