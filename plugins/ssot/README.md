# SSOT（Single Source of Truth）

SSOT 讓 Claude 記住你在對話裡定下來的事，之後你講到相關的事，它自動把那些事交給 Claude，你不用重講。

## 目錄

1. 名字的意思
2. 它做的兩件事
3. 安裝
4. 你可以做的事
5. 資料放在哪裡
6. 會花多少額度
7. 要知道的限制

## 1. 名字的意思

Single Source of Truth 的意思是：每件事只存一份，要用的時候都從這一份讀，要改也只改這一份。

SSOT 就是照這個做：
* 一件事只存一條，例：「公司報表：一律用 PDF 交」。
* 事情變了，就改寫原本那一條，不會多存一條新的。所以不會有新舊兩個版本互相矛盾。
* Claude 拿到的就是這一條，它會把這一條當成事實來用。

## 2. 它做的兩件事

裝好就會自己動，不用下指令。

**寫：對話快要忘掉的時候（對話被壓縮前、對話結束或 `/clear`）**
* 一個背景 AI 看這一段對話裡你說了什麼、Claude 回了什麼，再看已經存的相關知識，決定要新增、改寫還是刪掉哪幾條。同一段對話裡，Claude 本來就記得剛講過的事，所以不用每一輪都寫。
* 每段對話記得哪幾段已經寫成，下次只整理還沒寫成的地方：新說的話，和之前被擋、沒寫成的那一塊；寫成的不會再交給背景 AI。程式被強制關掉、沒整理到的，下次開新對話時會補整理（只補裝好之後開過的對話）。從舊版升上來時，舊版已經整理過的每一輪也照樣算寫成，不會從頭再整理。
* 只寫已經定下來的三種：
  * 事實，例：「服務埠用 9090」；
  * 決定和它的理由，例：「資料庫用 PostgreSQL，因為要用 RLS」；
  * 你的偏好，例：「回覆用繁體中文」。
* 不寫的只有這幾種：還在討論的、你說「如果」「假設」「先不要」「之後再說」的、Claude 自己提的建議但你還沒同意的。
* 很短的話也會整理：「注意不要用簡體中文」是一條規定，你回「好」也可能是在同意 Claude 的提議。

**給：你送出一句話時、Claude 讀改檔案前**
* 你送出一句話時，程式找出你在講哪個東西、問的是哪一點，把相關的知識交給 Claude。這一步是程式算的，不用 AI。
* 給幾條不是固定的：給到你這句話裡的每個重點都有知識講到為止。
* 同一段對話裡，同一條知識的同一個版本只給一次。
* Claude 讀或改某個檔案前，會拿到綁在那個檔上的知識。綁是自動的：某一輪 Claude 用讀檔、改檔的工具碰過一個檔，而那一輪寫下的知識講的就是那個檔，背景 AI 就把它們綁在一起，你不用設定。Claude 用終端機指令讀或改的檔不算。
* Claude 也可以自己用 `knowledge_get` 這個工具，照編號或名稱取某一條。

## 3. 安裝

在終端機（Windows 用 PowerShell 或命令提示字元）依序輸入：

1. 把 nginx 市集加進 Claude Code。不確定加過沒有，先輸入 `claude plugin marketplace list`，看得到 `nginx` 就跳過這一步：

   ```
   claude plugin marketplace add RuanLuojie/nginx
   ```

2. 安裝，並告訴它 Python 的指令：

   ```
   claude plugin install ssot@nginx --config python=python3
   ```

   * macOS、Linux 用 `python3`。輸入 `python3 --version`，看得到版本就對了。
   * Windows 把 `python3` 換成 `python` 或 `py`。在命令提示字元輸入 `python --version`，看得到版本就用 `python`；不行再試 `py --version`。
   * 一定要帶 `--config python=…`。不帶的話，SSOT 的每一個動作都會失敗，什麼都不會寫進去，Claude Code 會顯示錯誤 `Plugin option "python" isn't set`。看到這個錯誤，照下面第 4 節「改 Python 指令」補上。

3. 重新開一個對話，或在開著的對話輸入 `/reload-plugins`。

確認裝好了：輸入 `claude plugin list`，看得到 `ssot@nginx`。

需要的東西：電腦上有 Python 3。Windows 安裝 Python 時要勾「Add python.exe to PATH」。

## 4. 你可以做的事

| 想做什麼 | 怎麼做 |
|---|---|
| 改掉寫錯的知識 | 直接在對話裡說哪裡不對，例：「那個不對，Python 是裝在 Docker 裡」。這段對話 Claude 會以你說的為準；整理這段對話時，那條知識會被改寫或刪掉 |
| 看某一條知識 | 請 Claude 用 `knowledge_get` 取，例：「用 knowledge_get 取公司報表的知識」 |
| 救回被改錯的知識 | 見下一節的「救回被改錯的知識」 |
| 改 Python 指令 | 在對話輸入 `/plugin configure ssot@nginx`，改「Python 指令」那一格 |
| 換背景 AI 的模型 | 在對話輸入 `/plugin configure ssot@nginx`，在「背景 AI 的模型」填 `haiku`、`sonnet` 或 `opus`；不填、或填了不存在的模型，就用 `sonnet` |

## 5. 資料放在哪裡

資料資料夾：
* macOS、Linux：`~/.claude/plugins/data/ssot-nginx/`
* Windows：`C:\Users\你的帳號\.claude\plugins\data\ssot-nginx\`

裡面有：

| 檔案 | 是什麼 |
|---|---|
| `knowledge.db` | 知識資料庫 |
| `knowledge.log` | 背景工作的紀錄。知識一直沒寫進去時，先看這裡 |
| `backup/` | 備份。每天第一次跑背景工作時備份一份，檔名是 `knowledge-日期.db`（例：`knowledge-2026-11-28.db`），留最近 7 份（沒有對話的日子不備份，所以可能跨超過 7 天）。另外，升級資料庫前會多備份一份（例：`knowledge-before-v5.db`），不算在 7 份裡，等每天的備份換過一輪就自動刪掉。備份沒做成就不升級 |

**救回被改錯的知識**：把整個資料庫換回某一天的備份。那一天之後寫的知識會一起不見。
1. 把 Claude Code 全部關掉（包含電腦版），再等背景工作結束：打開資料資料夾的 `knowledge.log`，隔一會兒再看一次，最後一行沒有變，就是結束了。
2. 把 `knowledge.db` 改名成 `knowledge-old.db`，留著以防萬一。同一個資料夾裡如果有 `knowledge.db-wal`、`knowledge.db-shm`，也一起改名（例：`knowledge-old.db-wal`），不然會被套到換回來的檔上。
3. 把 `backup/` 裡那一天的檔（例：`knowledge-2026-11-28.db`）複製到資料資料夾，改名成 `knowledge.db`。
4. 重新開 Claude Code。

**移除時資料會被刪掉**：`claude plugin uninstall ssot@nginx` 預設會連資料資料夾一起刪，知識和備份都會不見。想留著，後面加 `--keep-data`：`claude plugin uninstall ssot@nginx --keep-data`。`--keep-data` 只留資料，Python 指令還是會被清掉，之後重裝要再帶一次 `--config python=…`。只是暫時不用的話，改用 `claude plugin disable ssot@nginx`，資料不會動。

## 6. 會花多少額度

* **給知識**：不花。全部是程式算的。
* **寫知識**：每段對話壓縮前、結束時，背景 AI（sonnet）整理一次這一段：
  * 一次寫知識，連同關鍵詞和你之後可能怎麼講到它的說法；
  * 有幾條被資料庫擋下時（例：和已經有的同名），帶著原因再問；被擋的數量不再減少就停；
  * 一段太長讀不下、或被安全機制擋下時，切成兩半各問一次（切到找出問題的那一輪為止）。
* 背景 AI 用的是你自己的 Claude 帳號。

## 7. 要知道的限制

* 知識是全域的，不分專案。每條知識放在它真正在講的那個東西底下，由背景 AI 決定。例：你在做列印程式時講到 POS 的設定檔，這條會放在「POS」底下（講的是它的設定檔），不會放在「列印程式」底下。
* 知識是背景 AI 從對話整理的，可能寫錯或過時。跟現在的程式或你剛說的不一致時，Claude 會以現在的為準。
* 背景 AI 用的 Sonnet 5.5、Opus 5.5 帶有安全機制，正常的對話也可能被擋下。被擋時程式會把那一段對半切開，找出被擋的那一輪，其他照寫；被擋的那一輪原封不動交給官方指定的備援模型重跑（Sonnet 5.5 → Sonnet 5、Opus 5.5 → Opus 5）。Haiku 5.5 官方沒有備援模型；備援也被擋的那一輪，下次整理時會再試一次。整個過程不會打斷你。
* 知識要等那段對話壓縮或結束後才寫進去。同時開兩段對話時，這段剛定的事，另一段要等這段整理完才拿得到。
