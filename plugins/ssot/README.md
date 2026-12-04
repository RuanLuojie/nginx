# ssot（Single Source of Truth）

讓 Claude 記住你在對話裡定下的事，之後你講到相關的事，自動交給 Claude，不用重講。

## 它做什麼

| 功能 | 做什麼 | 花額度嗎 |
|---|---|---|
| 記住 | 對話壓縮前、結束時，背景 AI 把這段對話裡定下的事記下來 | 會 |
| 交給 Claude | 你講到相關的事、Claude 讀改相關的檔時，把記住的事交給 Claude | 不會 |

記住的事照開對話時所在的資料夾分開：在 A 資料夾開的對話記下的，只交給在 A 資料夾開的對話。

## 安裝

在終端機依序輸入：

1. 加入市集（加過就跳過）：

   ```
   claude plugin marketplace add RuanLuojie/nginx
   ```

2. 安裝，一定要帶 Python 指令：

   ```
   claude plugin install ssot@nginx --config python=python3
   ```

   - Windows 把 `python3` 換成 `python`；輸入 `python --version` 看不到版本，就換成 `py`
   - 沒帶的話什麼都不會記，Claude Code 會顯示 `Plugin option "python" isn't set`；照下面「改 Python 指令」補上

3. 開新的對話，或在對話裡輸入 `/reload-plugins`。

從還不分資料夾的舊版更新時，更新完第一次要在你平常開對話的資料夾開對話，以前記下的事會歸到那個資料夾。

## 你可以做的事

| 要做什麼 | 怎麼做 |
|---|---|
| 改掉記錯的事 | 在對話裡直接說哪裡不對 |
| 看某一條記住的事 | 叫 Claude 用 `knowledge_get` 取 |
| 改 Python 指令 | 在對話裡輸入 `/plugin configure ssot@nginx` |
| 換背景 AI 的模型 | 在對話裡輸入 `/plugin configure ssot@nginx`，填 `haiku`、`sonnet` 或 `opus`，沒填用 `sonnet` |
| 救回被改錯的資料 | 照下面「換回備份」 |

## 資料放在哪裡

`~/.claude/plugins/data/ssot-nginx/`（Windows：`C:\Users\你的帳號\.claude\plugins\data\ssot-nginx\`）

| 檔 | 是什麼 |
|---|---|
| `knowledge.db` | 記住的事 |
| `knowledge.log` | 背景工作的紀錄；一直沒記下來時看這裡 |
| `backup/` | 每天一份備份，留最近 7 份 |

### 換回備份

那一天之後記的事會一起不見。

1. 關掉所有 Claude Code（包含電腦版），等 `knowledge.log` 最後一行不再變。
2. 把 `knowledge.db` 改名成 `knowledge-old.db`；有 `knowledge.db-wal`、`knowledge.db-shm` 也一起改名。
3. 把 `backup/` 裡那一天的檔複製到資料夾，改名成 `knowledge.db`。
4. 重新開 Claude Code。

### 移除

- 移除會連資料和備份一起刪；要留就加 `--keep-data`：`claude plugin uninstall ssot@nginx --keep-data`
- 重裝時要再帶一次 `--config python=…`
- 只是暫時不用，改用 `claude plugin disable ssot@nginx`
