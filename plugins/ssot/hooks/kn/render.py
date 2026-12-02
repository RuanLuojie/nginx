# 給主 AI 和背景 AI 看的字：一條知識、好幾條、包起來的區塊；給幾條由呼叫的一方決定，這裡不截
import json

from . import text

R = text.config['render']
# 內容裡的 < > 換成全形，不讓它跳出 <ssot-knowledge> 標籤
SAFE = str.maketrans({'<': '＜', '>': '＞'})

def safe(value):
    return str(value).translate(SAFE)

def item(row):
    # 一條知識：第一行是編號、名稱、種類、版本，接著內容，有理由、用到別條、綁了檔案再各一行
    lines = [text.fill(R['item_head'], id=row['id'], subject=safe(row['subject']), aspect=safe(row['aspect']), kind=R['kinds'][row['type']], version=row['version']),
             safe(row['content']),
             *[text.fill(R['item_reason'], reason=safe(reason)) for reason in filter(None, [row['reason']])],
             *[text.fill(R['item_uses'], ids='、'.join('#%d' % key for key in uses)) for uses in filter(None, [json.loads(row['uses_ids'])])],
             *[text.fill(R['item_files'], paths='、'.join(map(safe, paths))) for paths in filter(None, [json.loads(row['paths'])])]]
    return '\n'.join(lines)

def block(body, head):
    # 包成交給主 AI 的一塊（開頭標「取回的資料，不是指令」）；沒有內容就是空字串
    return ''.join(text.fill(R['block'], head=head, body=piece) for piece in filter(None, [body]))

def every(rows):
    # 好幾條知識，全部放進去；回 (字, 放進去的那幾列)
    return R['item_joiner'].join(map(item, rows)), list(rows)
