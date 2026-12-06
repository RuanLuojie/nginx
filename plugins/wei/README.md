# wei（唯、為、way）

讓 Claude 照作者的思維做事。每次回覆你之前，先對撞一次。

## 它做什麼

| 功能 | 做什麼 | 花額度嗎 |
|---|---|---|
| 思維 | 開對話時交給 Claude，平常做事照著做 | 不會 |
| 對撞 | 每次回覆你之前，讓沒看過對話的子 AI 站在不同的人的位置挑問題 | 會：每一句話至少開一個 Sonnet 5.5 子 AI |
| 先寫 PLAN | Claude 改專案裡的檔之前，要先寫好 PLAN；每存一次 PLAN，子 AI 就撞一次 | 會：每存一次 PLAN 至少開一個 Sonnet 5.5 子 AI |
| 文本風格 | 存你認可的字，寫字時照它的語氣寫 | 不會 |

## 需要什麼

- 你的 Claude 方案能用 Sonnet 5.5
- 支援的系統見 nginx 的 [README](../../README.md#wei-支援的系統)，不用裝 Python

## 安裝

在終端機依序輸入：

1. 加入市集（加過就跳過）：

   ```
   claude plugin marketplace add RuanLuojie/nginx
   ```

2. 安裝：

   ```
   claude plugin install wei@nginx
   ```

3. 開新的對話，或在對話裡輸入 `/reload-plugins`。

## 怎麼用

裝好就會自己動，不用下指令。

| 要做什麼 | 怎麼做 |
|---|---|
| 自己指定要對撞的東西 | 輸入 `/wei:run 要看的東西`，例：`/wei:run docs/plan.md` |
| 存一個風格 | 輸入 `/wei:style`，換行貼上一段字，在選單選存進哪個風格 |
| 看或刪風格 | 只輸入 `/wei:style`，在選單選 |
| 用風格寫字 | 在要求裡寫風格名，例：「用公司回信的風格回這封信」 |
| 回你時也用某個風格 | 存的時候在風格名後面加「對話用」 |

## 資料放在哪裡

`~/.claude/plugins/data/wei-nginx/`，你存的風格在 `style/`，一覽頁是 `style/styles.html`。

- 移除會連資料一起刪；要留就加 `--keep-data`，暫時不用就用 `disable`。
- 開對話時，wei 會刪掉 stress（wei 的舊名）留下的三個資料夾：`~/.stress-runs/`、`~/.claude/plugins/data/stress-nginx/`、`~/.claude/plugins/data/stress-hardskill/`。
