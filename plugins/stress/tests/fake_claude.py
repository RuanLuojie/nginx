# 測試用的假 claude：照提示裡的角色交回固定格式的答案，不呼叫模型。
# FAKE_MODE=resolve：交界處分不出來、根本原因找到唯一的問題點。
# FAKE_MODE=runs：還沒有 runs 資料夾時，根本原因說要實際跑一次；有了就找到。
import json, os, re, sys

prompt = sys.stdin.read()
role = re.search(r'你是「([^」]+)」', prompt).group(1)
keys = re.findall(r'^(D\d+)｜', open('directions.md', encoding='utf-8').read(), re.M) if os.path.exists('directions.md') else []
have_runs = os.path.isdir('runs')
waiting = os.environ.get('FAKE_MODE') == 'runs' and not have_runs
head = '### 原始目的（用你自己的話）\n測試\n'
if role == '找方向':
    text = head + '### 方向\n方向甲｜proj/a.py:1｜第 1 段\n方向乙\n（接在上一行的說明）｜proj/a.py:1｜沒有直接碰到\n'
elif role == '推極端、互相撞':
    text = head + '### 我的方向推到的極端（一句話）\n沒有\n### 這個極端會發生的依據\n事實｜a.py:1\n### 撞其他方向\n' + '\n'.join('%s｜撐不住｜壞了｜a.py:1' % k for k in keys) + '\n### 查不到的\n無\n'
elif role == '找交界處':
    text = head + '### 撐不住的表\nD01｜D02｜a ← b｜第 1 段\n### 交界處\n還分不出來。兩群。\n### 還缺的\n無\n### 要實際跑一次才知道的\n無\n'
elif role == '找根本原因':
    point = '還分不出來。' if waiting else 'b 這個值寫了兩份。'
    text = head + '### 每一個點的根本\n點｜a ← b｜b｜不會\n### 唯一的問題點\n' + point + '\n### 還缺的\n' + ('缺 X｜因為' if waiting else '無') + '\n### 要實際跑一次才知道的\n' + ('跑 a.py｜看輸出' if waiting else '無') + '\n'
elif any(os.path.exists(name) for name in ('report.md', 'junction.md', 'root.md')):
    text = head + '### 判斷\n通過｜無｜a.py:1\n'
else:
    text = head + '### 逐一判斷\n' + '\n'.join('%s｜通過｜會變｜a.py:1' % k for k in keys) + '\n'
# FAKE_DRIFT=D01：第一次檢查 D01 的報告時判偏了
drifted = os.path.basename(os.getcwd()).endswith('_drift_push_' + os.environ.get('FAKE_DRIFT', '-'))
text = {True: head + '### 判斷\n偏了｜作法偏離｜第 1 行｜a.py:1\n', False: text}[drifted]
blocked = os.environ.get('FAKE_BLOCK', '') == role
text = {True: 'API Error: safeguards flagged this message. Request ID: req_FAKE123', False: text}[blocked]
print(json.dumps({'result': text, 'stop_reason': {True: 'refusal', False: 'end_turn'}[blocked], 'is_error': False, 'total_cost_usd': 0, 'num_turns': 1,
                  'argv': sys.argv[1:], 'roots': os.environ.get('GOLDFISH_ROOTS', '').split(os.pathsep)}, ensure_ascii=False))
