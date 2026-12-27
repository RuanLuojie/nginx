# wei（唯、為、way）

讓 Claude 照作者的思維做事：新的功能先講會做成什麼，你同意了才動工。

## 它做什麼

| 功能 | 做什麼 | 花額度嗎 |
|---|---|---|
| 思維 | 開對話時交給 Claude，平常做事照著做 | 不會 |
| 先定才動工 | 新的功能，Claude 先用幾行講會做成什麼，你同意了才動工；定過的直接做，做完講改了哪一行 | 不會 |
| 對撞 | 每次回覆你之前，Claude 先站在不同的人的位置挑問題 | 不會另外花：不開子 AI |
| 知識 | 把你定下的事整理成知識，一件事一條，改口就換掉舊的；Claude 讀檔、改檔之前，給它跟你那句話最像的 5 條 | 會：對話快被壓縮、結束時，在背景用 Sonnet 5.5 整理 |
| 文本風格 | 存你認可的字，寫字時照它的語氣寫 | 不會 |

## 需要什麼

- 支援的系統見 nginx 的 [README](../../README.md#支援的系統)，不用另外裝程式

## 安裝

在終端機輸入：

```
claude plugin install wei --marketplace RuanLuojie/nginx
```

再開新的對話，或在對話裡輸入 `/reload-plugins`。

## 怎麼用

裝好就會自己動，不用下指令。

| 要做什麼 | 怎麼做 |
|---|---|
| 存一個風格 | 輸入 `/wei:style`，換行貼上一段字，在選單選存進哪個風格 |
| 看或刪風格 | 只輸入 `/wei:style`，在選單選 |
| 用風格寫字 | 在要求裡寫風格名，例：「用公司回信的風格回這封信」 |
| 回你時也用某個風格 | 存的時候在風格名後面加「對話用」 |

## 資料放在哪裡

都在你自己的電腦：

| 位置 | 放什麼 |
|---|---|
| `~/.claude/wei/` | `data.json` 是每個專案的功能要做成什麼，和知識 |
| `~/.claude/plugins/data/wei-nginx/` | 你存的風格在 `style/`，一覽頁是 `style/styles.html`；其他是暫存和紀錄 |

- 在對話裡輸入 `/wei:remove` 移除：先把每個專案的功能寫進那個專案的 `PLAN.md`，再把上面兩個位置都刪掉，知識和風格一起刪。
- 用 `claude plugin uninstall` 移除：`~/.claude/wei/` 留著，風格會刪掉；風格也要留就加 `--keep-data`，暫時不用就用 `disable`。
- 開對話時，wei 會刪掉 stress（wei 的舊名）留下的三個資料夾：`~/.stress-runs/`、`~/.claude/plugins/data/stress-nginx/`、`~/.claude/plugins/data/stress-hardskill/`。

## 授權

- wei：MIT，© 2026 RuanLuojie（[LICENSE](LICENSE)）
- 向量模型 bge-small-zh-v1.5：MIT，© BAAI
