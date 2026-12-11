# disegno 的 hook：開對話時（含對話壓縮後重開）交給 Claude 一段短短的指路：做畫面、修畫面之前先讀哪幾份規則和範本，路徑寫絕對路徑。
# 不交規則原文，Claude 做畫面時自己去讀；所以規則加多少條都不會超過 Claude Code 一次 10,000 字的上限，不做畫面的對話也只多讀這一段。
# 規則：不用 if、三元、try、match、and/or；一個判斷寫成一張表。外部依賴（輸入的 JSON）只在「邊界」那一段處理。
import contextlib, json, pathlib, sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
TEXT = json.loads((ROOT / 'text' / 'disegno.json').read_text(encoding='utf-8'))


# ---- 邊界：外部依賴只在這裡接例外，接到就交回正規化過的值 ----

def read_event(raw):
    # <remarks>外部依賴缺陷：輸入不是 JSON 時丟 ValueError；是 JSON 但不是物件時 dict() 丟 TypeError 或 ValueError；都當成沒有事件</remarks>
    with contextlib.suppress(ValueError, TypeError):
        return dict(json.loads(raw))
    return {}


# ---- 要給的東西 ----

def rule_paths():
    # 外掛裡 rules/ 底下每一份規則的絕對路徑，照檔名排，每次交出去的都一樣；多放一個檔就會一起給，不用改程式
    return [str(path) for path in sorted((ROOT / TEXT['rules_dir']).glob('*.md'))]


def pointer():
    # 指路：要讀的規則一行一份，最後是範本的位置
    rules = '\n'.join('* ' + path for path in rule_paths())
    return TEXT['pointer'].replace('{{rules}}', rules).replace('{{library}}', str(ROOT / TEXT['library']))


def session_start(event):
    return {'hookSpecificOutput': {'hookEventName': 'SessionStart', 'additionalContext': pointer()}}


def nothing(event):
    return {}


# 判斷：哪一種事件 → 哪一個處理；表上沒有的一律什麼都不給
EVENTS = {'SessionStart': session_start}


def handle(event):
    return EVENTS.get(event.get('hook_event_name', ''), nothing)(event)


# 輸入照 UTF-8 讀（Windows 的預設編碼不是 UTF-8）；輸出用 ASCII 跳脫，任何系統的編碼都寫得出去
print(json.dumps(handle(read_event(sys.stdin.buffer.read().decode('utf-8', 'replace')))))
