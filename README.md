# hardskill

給 Claude Code 用的外掛市集：一個功能一個外掛，只裝你要的。

## 有哪些外掛

| 外掛 | 做什麼 | 會花 Claude 額度嗎 |
|---|---|---|
| `ssot`（Single Source of Truth） | 記住你在對話裡定下來的事（事實、決定、偏好），一件事只存一條，變了就改寫那一條。你之後講到相關的事，它自動把那些事交給 Claude，你不用重講。詳細說明見 [`plugins/ssot/README.md`](plugins/ssot/README.md)。以前叫 `knowledge`。 | 會。每一輪結束時背景 AI（sonnet）通常跑一到兩次、最多三次；很短的一輪（例：只說「好」）會跳過。 |
| `stress`（Collision Stress Test） | 壓力測試。計畫定下來、要推上去之前，Claude 會先問你要不要跑（你也可以自己打 `/stress:run`）。跑的時候，它照 thinking 的思考過程，開一群沒有對話記憶的 AI（金魚）：從多個方向推到極端、互相撞，找出唯一的問題點和它的根本。詳細說明見 [`plugins/stress/README.md`](plugins/stress/README.md)。還在實驗。 | 會，而且很多，但只在你說好、或自己打指令的時候。一次會開十幾到幾十隻金魚，交界處分不出來就再跑一輪。 |

這幾個外掛互不依賴，只裝你要的。

## 需要什麼

* 已經裝好 Claude Code，而且已經登入。用電腦版 Claude（桌面應用程式）也可以；但下面的安裝指令要在終端機輸入，所以終端機（Windows 用 PowerShell 或命令提示字元）要能執行 `claude`（輸入 `claude --version` 看得到版本）。用終端機裝好的外掛，電腦版 Claude 一樣會載入。
* `ssot` 和 `stress` 需要：電腦上有 Python 3，而且 `python`（Windows）或 `python3`（macOS、Linux）在系統的 `PATH` 裡找得到。Windows 安裝 Python 時請勾「Add python.exe to PATH」。電腦版 Claude 不讀 PowerShell 的設定檔，`PATH` 要設在 Windows 的使用者或系統環境變數裡，改完要把電腦版 Claude 完全關掉再開。

## 安裝

在終端機（Windows 用 PowerShell 或命令提示字元）依序輸入：

1. 把這個市集加進 Claude Code：

   ```
   claude plugin marketplace add RuanLuojie/hardskill
   ```

2. 裝你要的外掛（不用全部都裝）：

   ```
   claude plugin install stress@hardskill
   ```

   `stress` 要電腦上有 Python 3，而且 Claude Code 要夠新（`claude --help` 裡看得到 `--restricted`）。

   `ssot` 一定要在安裝時告訴它 Python 的指令（**每個系統都要，包含 macOS、Linux**；原因和怎麼選見 [`plugins/ssot/README.md`](plugins/ssot/README.md) 的「3. 安裝」）：

   ```
   claude plugin install ssot@hardskill --config python=python3
   ```

   Windows 把 `python3` 換成 `python` 或 `py`。

3. 重新開一個 `claude` 對話。已經開著的對話，輸入 `/reload-plugins` 也可以。

確認裝好了：輸入 `claude plugin list`，會看到你裝的那幾個（`ssot@hardskill`、`stress@hardskill`）。

## ssot 怎麼用、資料在哪、從 knowledge 升級

都寫在 [`plugins/ssot/README.md`](plugins/ssot/README.md)。

## 關掉、再打開、移除

把 `名稱` 換成 `ssot` 或 `stress`：

| 想做什麼 | 指令 |
|---|---|
| 暫時關掉（資料留著） | `claude plugin disable 名稱@hardskill` |
| 再打開 | `claude plugin enable 名稱@hardskill` |
| 移除 | `claude plugin uninstall 名稱@hardskill` |
| 更新到最新版 | 兩步，見下面「更新」 |

改完開新的對話（或 `/reload-plugins`）才會生效。

### 更新

作者推了新版以後，先把市集的清單更新，再更新要的外掛（兩步都要；只做第二步看不到新版）：

```
claude plugin marketplace update hardskill
claude plugin update ssot@hardskill
claude plugin update stress@hardskill
```

印出 `already at the latest version` 就是已經是最新。更新後開新的對話（或 `/reload-plugins`）才會用新版。更新不會刪你的資料（知識資料庫留著）；不要用「移除再重裝」代替更新，移除會刪資料（見下面）。

注意：

* `ssot` 沒有一直開著的程式：每一輪結束時開一個背景工作，做完就自己結束。
* 移除外掛時，Claude Code 預設會連它的資料資料夾和你設定的選項一起刪掉：`ssot` 的知識資料庫和備份都在資料資料夾裡，刪了就沒了。想留著資料，移除時加 `--keep-data`：`claude plugin uninstall ssot@hardskill --keep-data`。`--keep-data` 只留資料資料夾；選項（Python 指令）還是會被清掉，之後重裝要再帶一次 `--config python=…`。只是暫時不用，請用 `disable`，不要 `uninstall`。

### 裝過 `egm` 的人

`egm` 已經從 hardskill 拿掉，由 `stress` 取代。市集更新後，你電腦上的 `egm` 資料（`packs` 裡你自己放的知識標準檔）還在，但要自己移除外掛：

```
claude plugin uninstall egm@hardskill --keep-data
```

加 `--keep-data` 會留著資料資料夾 `~/.claude/plugins/data/egm-hardskill/`；不要的話就不加。

### 裝過舊的 `memory` 的人

`memory`（claude-mem 的翻版）已經從 hardskill 拿掉，由 `ssot` 取代。裝過的話：

1. 移除：`claude plugin uninstall memory@hardskill`（想留著舊的記憶資料庫，後面加 `--keep-data`）。
2. 它開過的兩種背景程式不會自己停：網頁服務（`python … serve.py`）和每個對話的「觀察 AI」（`claude -p --input-format stream-json …`）。重開機就沒了；要馬上停就結束它們：

   | shell | 先找出來 | 再結束（把 `<PID>` 換成找到的行程編號） |
   |---|---|---|
   | macOS、Linux | `ps -eo pid,args \| grep -E "memory/[^ ]*/hooks/serve\.py\|input-format stream-json.*no-session-persistence"` | `kill <PID>` |
   | Windows PowerShell | `Get-CimInstance Win32_Process \| Where-Object { $_.CommandLine -match 'memory\\[^ ]*\\hooks\\serve\.py\|input-format stream-json.*no-session-persistence' } \| Format-List ProcessId, CommandLine` | `Stop-Process -Id <PID>` |

   電腦版 Claude 自己的對話也帶 `input-format stream-json`，但不會有 `no-session-persistence`，所以上面的條件不會找到它。結束前還是看一下完整指令列：網頁服務的路徑裡有 `hardskill\memory\…\serve.py`；觀察 AI 有 `--strict-mcp-config` 和 `--no-session-persistence`。
