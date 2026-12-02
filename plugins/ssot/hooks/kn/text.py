# 位置和字：plugin 檔案在 ROOT、資料在 DATA；給人和 AI 看的字、所有上限都在 ROOT/text/，這支負責讀出來、把 {{名字}} 換成值
import json, os, pathlib, re, tempfile

def place(variable, default):
    # 一個位置：環境變數有值就用它，沒有（或是空的）用 default
    return next(filter(str.strip, [os.environ.get(variable, ''), default]))

ROOT = pathlib.Path(place('CLAUDE_PLUGIN_ROOT', str(pathlib.Path(__file__).resolve().parents[2])))
DATA = pathlib.Path(place('CLAUDE_PLUGIN_DATA', str(pathlib.Path(tempfile.gettempdir()) / 'hardskill-knowledge-data')))
TEXT = ROOT / 'text'
config = json.loads((TEXT / 'config.json').read_text(encoding='utf-8'))['knowledge']
LIMITS = config['limits']
PLACEHOLDER = re.compile(r'\{\{(\w+)\}\}')

def fill(template, **values):
    # {{名字}} 換成值；只換一輪，換進去的字（例：知識內容）裡就算有 {{…}} 也不會再被換
    return PLACEHOLDER.sub(lambda m: str(values[m.group(1)]), template)

def say(name, **values):
    # 讀 text/<name>.md，換好值、去掉頭尾空白
    return fill((TEXT / (name + '.md')).read_text(encoding='utf-8'), **values).strip()

def raw(name):
    # 讀 text/ 底下的一個檔，原樣
    return (TEXT / name).read_text(encoding='utf-8')
