#!/usr/bin/env python3
# SSOT 的 hook：對話開始重新計算給過哪些、你送出時給這句話對上的知識、讀改檔案前給綁在檔上的知識、一輪結束排背景工作。入口把這次交來的整理一次，之後不再問有沒有
import json, os, sys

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

# 給主 AI 的字送出去之後才做的事（記「給過」）：先記再送的話，hook 超過時間被 Claude Code 停掉時，會記成給過、主 AI 卻沒拿到，之後同一版都不再給
LATER = []

# 判斷：有沒有要交給主 AI 的字 → hook 回什麼（沒有就什麼都不交）
REPLIES = {True: lambda event, context: {'hookSpecificOutput': {'hookEventName': event, 'additionalContext': context}}, False: lambda event, context: {}}

def _reply(event, context):
    return REPLIES[bool(context)](event, context)

# ---- 對話開始 ----
def _spawn(*args):
    # 開脫鉤的子行程跑 job.py，不讓主 AI 等
    return edge.spawn_detached([sys.executable, '-B', str(text.ROOT / 'hooks' / 'job.py'), *args], str(text.DATA))

def opening(connection):
    # 新開、/clear、壓縮、繼續舊對話都一樣：之前自動給過的不算了（記一列 context，順便記下對話檔在哪），之後每一句話、每次讀改檔案重新照需要給。
    # 不給目錄：目錄會跟著知識變多而變長，每次開場都要花。另外開一支背景工作，補整理之前沒整理完的對話；清掉過期的紀錄
    db.add_context(connection, SESSION, GIVEN['transcript_path'])
    _spawn(text.config['writer']['catch_up_flag'], SESSION)
    db.prune(connection, L['trail_keep_days'])
    return {}

# ---- 對話快要忘掉的時候（壓縮前、結束或 /clear）：整理這段對話從上次整理到的地方到現在 ----
def forgetting(connection):
    _spawn(SESSION, GIVEN['transcript_path'])
    return {}

# ---- 讀改檔案前：綁在檔上的知識 ----
def before_file(connection):
    # 這個檔綁的知識和它們用到的，扣掉這段對話已經拿到這一版的，全部給；給了的記成給過
    path = edge.normalized_path(edge.peek(GIVEN, ('tool_input', edge.lookup(H['file_tools'], GIVEN['tool_name'], '')), ''))
    found = db.with_reach(connection, db.items(connection, db.bound(connection, [path])))
    fresh = [row for row in filter(lambda row: WHO not in json.loads(row['given_keys']), found)]
    body, given = render.every(fresh)
    LATER.append(lambda: db.add_given(connection, WHO, given))
    return _reply(EVENT, render.block(body, text.fill(R['file_head'], path=render.safe(path))))


# ---- 你送出：給這句話對上的知識 ----
def prompt(connection):
    # 你這句話要給的知識（hooks/kn/find.py：只看內容、證據要夠，給到你講的每個重點都有知識講到為止），加上它們用到的，
    # 扣掉這段對話已經拿到這一版的，全部給（給幾條由 find.py 算到每個重點都講到為止，不另外截字數），給了的記成給過。
    # 只看你自己打的字：貼上的內容、系統塞進來的訊息、引用的段落不算（turn.own_words）
    said = turn.own_words(GIVEN['prompt'])
    found = db.with_reach(connection, db.items(connection, seek.chosen(connection, said)))
    fresh = [row for row in filter(lambda row: WHO not in json.loads(row['given_keys']), found)]
    body, given = render.every(fresh)
    LATER.append(lambda: db.add_given(connection, WHO, given))
    return _reply(EVENT, render.block(body, R['prompt_head']))

# 判斷：哪個時間點 → 做什麼；背景 AI 自己的對話（SSOT_INTERNAL=1）什麼都不做
EVENTS = {'SessionStart': opening, 'PreToolUse': before_file, 'PreCompact': forgetting, 'SessionEnd': forgetting, 'UserPromptSubmit': prompt}
def _opened():
    # 開連線，設好這段對話和它的專案（第一次來時記下開對話時所在的資料夾）：之後只看、只給這個專案的知識
    connection = db.connect()
    db.enter(connection, SESSION, GIVEN['cwd'])
    return connection

RUNS = {True: lambda: {}, False: lambda: edge.sqlite(lambda: edge.lookup(EVENTS, EVENT, lambda connection: {})(_opened()), {})}

edge.stdout_write(json.dumps(RUNS[edge.environ(H['internal_env']) == '1'](), ensure_ascii=False))
edge.sqlite(lambda: [later() for later in LATER], None)
