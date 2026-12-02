# SSOT（Single Source of Truth）

SSOT 讓 Claude 記住你在對話裡定下來的事，之後你講到相關的事，它自動把那些事交給 Claude，你不用重講。

## 目錄

1. 名字的意思
2. 它做的兩件事
3. 安裝
4. 你可以做的事
5. 資料放在哪裡
6. 從 knowledge 升級
7. 會花多少額度
8. 要知道的限制

## 1. 名字的意思

Single Source of Truth 的意思是：每件事只存一份，要用的時候都從這一份讀，要改也只改這一份。

SSOT 就是照這個做：
* 一件事只存一條，例：「公司報表：一律用 PDF 交」。
* 事情變了，就改寫原本那一條，不會多存一條新的。所以不會有新舊兩個版本互相矛盾。
* Claude 拿到的就是這一條，它會把這一條當成事實來用。

## 2. 它做的兩件事

裝好就會自己動，不用下指令。

**寫：每一輪對話結束時**
* 一個背景 AI 看這一輪你說了什麼、Claude 回了什麼，再看已經存的相關知識，決定要新增、改寫還是刪掉哪幾條。
* 只寫已經定下來的三種：
  * 事實，例：「服務埠用 9090」；
  * 決定和它的理由，例：「資料庫用 PostgreSQL，因為要用 RLS」；
  * 你的偏好，例：「回覆用繁體中文」。
* 不寫的只有這幾種：還在討論的、你說「如果」「假設」「先不要」「之後再說」的、Claude 自己提的建議但你還沒同意的。
* 你說的話加上 Claude 的回覆不到 20 個字、而且沒有讀改任何檔案的一輪，會跳過，不花額度。例：你只說「好」，Claude 回「收到」。

**給：你送出一句話時、Claude 讀改檔案前**
* 你送出一句話時，程式找出你在講哪個東西、問的是哪一點，把相關的知識交給 Claude。這一步是程式算的，不用 AI。
* 給幾條不是固定的：給到你這句話裡的每個重點都有知識講到為止。
* 同一段對話裡，同一條知識的同一個版本只給一次。
* Claude 讀或改某個檔案前，會拿到綁在那個檔上的知識。綁是自動的：某一輪 Claude 用讀檔、改檔的工具碰過一個檔，而那一輪寫下的知識講的就是那個檔，背景 AI 就把它們綁在一起，你不用設定。Claude 用終端機指令讀或改的檔不算。
* Claude 也可以自己用 `knowledge_get` 這個工具，照編號或名稱取某一條。

## 3. 安裝

在終端機（Windows 用 PowerShell 或命令提示字元）依序輸入：

1. 把 hardskill 市集加進 Claude Code。不確定加過沒有，先輸入 `claude plugin marketplace list`，看得到 `hardskill` 就跳過這一步：

   ```
   claude plugin marketplace add RuanLuojie/hardskill
   ```

2. 安裝，並告訴它 Python 的指令：

   ```
   claude plugin install ssot@hardskill --config python=python3
   ```

   * macOS、Linux 用 `python3`。輸入 `python3 --version`，看得到版本就對了。
   * Windows 把 `python3` 換成 `python` 或 `py`。在命令提示字元輸入 `python --version`，看得到版本就用 `python`；不行再試 `py --version`。
   * 一定要帶 `--config python=…`。不帶的話，SSOT 的每一個動作都會失敗，什麼都不會寫進去，Claude Code 會顯示錯誤 `Plugin option "python" isn't set`。看到這個錯誤，照下面第 4 節「改 Python 指令」補上。

3. 重新開一個對話，或在開著的對話輸入 `/reload-plugins`。

確認裝好了：輸入 `claude plugin list`，看得到 `ssot@hardskill`。

需要的東西：電腦上有 Python 3。Windows 安裝 Python 時要勾「Add python.exe to PATH」。

## 4. 你可以做的事

| 想做什麼 | 怎麼做 |
|---|---|
| 刪掉一條寫錯的知識 | 在對話輸入 `/ssot:forget 編號`，例：`/ssot:forget 7`。直接刪，不經過 Claude。編號可以請 Claude 告訴你（它拿到的每條知識前面都有 `#編號`） |
| 看某一條知識 | 請 Claude 用 `knowledge_get` 取，例：「用 knowledge_get 取公司報表的知識」 |
| 救回被改錯的知識 | 見下一節的「救回被改錯的知識」 |
| 改 Python 指令 | 在對話輸入 `/plugin configure ssot@hardskill`，改「Python 指令」那一格 |

**有一輪沒寫進去時**：例如背景 AI 被模型的安全機制擋下。你送出下一句話時，Claude 會在回覆開頭告訴你，同一段對話只說一次。要的話，把那一輪的重點再說一次就好。

## 5. 資料放在哪裡

資料資料夾：
* macOS、Linux：`~/.claude/plugins/data/ssot-hardskill/`
* Windows：`C:\Users\你的帳號\.claude\plugins\data\ssot-hardskill\`

裡面有：

| 檔案 | 是什麼 |
|---|---|
| `knowledge.db` | 知識資料庫 |
| `knowledge.log` | 背景工作的紀錄。知識一直沒寫進去時，先看這裡 |
| `backup/` | 備份。每天第一次跑背景工作時備份一份，檔名是 `knowledge-日期.db`（例：`knowledge-2026-11-28.db`），留最近 7 份（沒有對話的日子不備份，所以可能跨超過 7 天）。另外，升級資料庫前會多備份一份（例：`knowledge-before-v4.db`），不算在 7 份裡，也不會被刪 |

**救回被改錯的知識**：把整個資料庫換回某一天的備份。那一天之後寫的知識會一起不見。
1. 把 Claude Code 全部關掉（包含電腦版），再等背景工作結束：打開資料資料夾的 `knowledge.log`，隔一會兒再看一次，最後一行沒有變，就是結束了。
2. 把 `knowledge.db` 改名成 `knowledge-old.db`，留著以防萬一。同一個資料夾裡如果有 `knowledge.db-wal`、`knowledge.db-shm`，也一起改名（例：`knowledge-old.db-wal`），不然會被套到換回來的檔上。
3. 把 `backup/` 裡那一天的檔（例：`knowledge-2026-11-28.db`）複製到資料資料夾，改名成 `knowledge.db`。
4. 重新開 Claude Code。

**移除時資料會被刪掉**：`claude plugin uninstall ssot@hardskill` 預設會連資料資料夾一起刪，知識和備份都會不見。想留著，後面加 `--keep-data`：`claude plugin uninstall ssot@hardskill --keep-data`。`--keep-data` 只留資料，Python 指令還是會被清掉，之後重裝要再帶一次 `--config python=…`。只是暫時不用的話，改用 `claude plugin disable ssot@hardskill`，資料不會動。

## 6. 從 knowledge 升級

SSOT 以前叫 knowledge。改名後你的知識不會不見：

1. 更新市集：`claude plugin marketplace update hardskill`
2. 重新開一個對話。Claude Code 會自己把你的安裝設定從 knowledge 換成 ssot，Python 指令也會一起帶過去，你不用動手。
3. 輸入 `claude plugin list`：
   * 看得到 `ssot@hardskill`：完成。之後如果看到錯誤 `Plugin option "python" isn't set`，代表 Python 指令沒有帶過去，照第 4 節「改 Python 指令」設一次。
   * 看不到：照上面第 3 節「安裝」的第 2 步裝一次。市集是從 GitHub 加的（例：用 `claude plugin marketplace add RuanLuojie/hardskill` 加的），比較可能遇到這種情況。
4. SSOT 第一次開資料庫時，會把舊資料夾 `knowledge-hardskill` 裡的知識和備份，整份複製到新資料夾 `ssot-hardskill`。舊資料夾不會動。
5. 用一陣子確認知識都在，再自己刪掉舊資料夾 `knowledge-hardskill`。

以前的指令 `/knowledge:forget` 改成 `/ssot:forget`。

> 第 2、4 步在 Linux 上、用本機的市集實際跑過。從 GitHub 加的市集，Claude Code 文件說可能要照第 3 節「安裝」的第 2 步再裝一次，這點還沒實測。

## 7. 會花多少額度

* **給知識**：不花。全部是程式算的。
* **寫知識**：每一輪結束時，背景 AI（sonnet）通常跑一到兩次，最多三次：
  * 一次寫知識；
  * 有幾條被資料庫擋下時（例：格式不對），帶著原因再問一次；
  * 有寫到知識時，再一次替它多寫幾句你之後可能怎麼講到它，讓之後找得到。
* 背景 AI 用的是你自己的 Claude 帳號。

## 8. 要知道的限制

* 知識是全域的，不分專案。每條知識放在它真正在講的那個東西底下，由背景 AI 決定。例：你在做列印程式時講到 POS 的設定檔，這條會放在「POS」底下（講的是它的設定檔），不會放在「列印程式」底下。
* 知識是背景 AI 從對話整理的，可能寫錯或過時。跟現在的程式或你剛說的不一致時，Claude 會以現在的為準。
* 背景 AI 用的 Sonnet 5.5 帶有安全機制，某些內容會被擋下，那一輪就不會寫進去。被擋時會照第 4 節的說法告訴你。
* 被擋的那段對話如果之後沒再送出任何一句，就不會告訴你。
