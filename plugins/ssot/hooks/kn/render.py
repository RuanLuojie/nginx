# 給主 AI 和背景 AI 看的字：目錄、一條知識、包起來的區塊；長度上限都在這裡照 config 截
import itertools, json

from . import text

R = text.config['render']
# 內容裡的 < > 換成全形，不讓它跳出 <hardskill-knowledge> 標籤
SAFE = str.maketrans({'<': '＜', '>': '＞'})

def safe(value):
    return str(value).translate(SAFE)

def fitted(pieces, limit, joiner):
    # 照順序放，總長度到 limit 為止（第一個就放不下也不硬塞）；回放得下的那幾個
    sizes = itertools.accumulate(len(piece) + len(joiner) for piece in pieces)
    return [piece for piece, size in itertools.takewhile(lambda pair: pair[1] <= limit + len(joiner), zip(pieces, sizes))]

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

def notice(failed):
    # 沒寫進知識庫的那幾輪（job 列）和原因，叫主 AI 告訴使用者；沒有就是空字串
    lines = '\n'.join(text.fill(R['notice_line'], reason=safe(next(filter(None, [row['reason'], R['notice_unknown']])))) for row in failed)
    return ''.join(text.fill(R['notice'], count=len(failed), lines=lines) for _ in filter(None, [failed]))

def items(rows, limit):
    # 好幾條知識，放到 limit 字為止；回 (字, 放進去的那幾列)
    pieces = list(map(item, rows))
    kept = fitted(pieces, limit, R['item_joiner'])
    return R['item_joiner'].join(kept), rows[:len(kept)]
