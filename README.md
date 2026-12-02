# nginx

給 Claude Code 用的外掛市集：一個功能一個外掛，只裝你要的。

## 有哪些外掛

| 外掛 | 做什麼 | 會花 Claude 額度嗎 |
|---|---|---|
| `ssot`（Single Source of Truth） | 記住你在對話裡定下來的事（事實、決定、偏好），一件事只存一條，變了就改寫那一條。你之後講到相關的事，它自動把那些事交給 Claude，你不用重講。詳細說明見 [`plugins/ssot/README.md`](plugins/ssot/README.md)。 | 會。每段對話壓縮前、結束時，背景 AI 整理一次那一段（預設 sonnet，可以換成 haiku 等便宜的模型）；有幾條被資料庫擋下、或一段太長、被安全機制擋下時會再問幾次。給知識不花額度。 |
| `stress`（Collision Stress Test） | 壓力測試。計畫定下來、要推上去之前，Claude 會先問你要不要跑（你也可以自己打 `/stress:run`）。跑的時候，它照 thinking 的思考過程，開一群沒有對話記憶的 AI（金魚）：從多個方向推到極端、互相撞，找出唯一的問題點和它的根本。詳細說明見 [`plugins/stress/README.md`](plugins/stress/README.md)。還在實驗。 | 會，而且很多，但只在你說好、或自己打指令的時候。一次會開十幾到幾十隻金魚，交界處分不出來就再跑一輪。 |

這幾個外掛互不依賴，只裝你要的。

## 需要什麼

* 已經裝好 Claude Code，而且已經登入。用電腦版 Claude（桌面應用程式）也可以；但下面的安裝指令要在終端機輸入，所以終端機（Windows 用 PowerShell 或命令提示字元）要能執行 `claude`（輸入 `claude --version` 看得到版本）。用終端機裝好的外掛，電腦版 Claude 一樣會載入。
* `ssot` 和 `stress` 需要：電腦上有 Python 3，而且 `python`（Windows）或 `python3`（macOS、Linux）在系統的 `PATH` 裡找得到。Windows 安裝 Python 時請勾「Add python.exe to PATH」。電腦版 Claude 不讀 PowerShell 的設定檔，`PATH` 要設在 Windows 的使用者或系統環境變數裡，改完要把電腦版 Claude 完全關掉再開。

## 安裝

在終端機（Windows 用 PowerShell 或命令提示字元）依序輸入：

1. 把這個市集加進 Claude Code：

   ```
   claude plugin marketplace add RuanLuojie/nginx
   ```

2. 裝你要的外掛（不用全部都裝）：

   ```
   claude plugin install stress@nginx
   ```

   `stress` 要電腦上有 Python 3，而且 Claude Code 要夠新（`claude --help` 裡看得到 `--restricted`）。

   `ssot` 一定要在安裝時告訴它 Python 的指令（**每個系統都要，包含 macOS、Linux**；原因和怎麼選見 [`plugins/ssot/README.md`](plugins/ssot/README.md) 的「3. 安裝」）：

   ```
   claude plugin install ssot@nginx --config python=python3
   ```

   Windows 把 `python3` 換成 `python` 或 `py`。

3. 重新開一個 `claude` 對話。已經開著的對話，輸入 `/reload-plugins` 也可以。

確認裝好了：輸入 `claude plugin list`，會看到你裝的那幾個（`ssot@nginx`、`stress@nginx`）。

## ssot 怎麼用、資料在哪

都寫在 [`plugins/ssot/README.md`](plugins/ssot/README.md)。

## 關掉、再打開、移除

把 `名稱` 換成 `ssot` 或 `stress`：

| 想做什麼 | 指令 |
|---|---|
| 暫時關掉（資料留著） | `claude plugin disable 名稱@nginx` |
| 再打開 | `claude plugin enable 名稱@nginx` |
| 移除 | `claude plugin uninstall 名稱@nginx` |
| 更新到最新版 | 兩步，見下面「更新」 |

改完開新的對話（或 `/reload-plugins`）才會生效。

### 更新

作者推了新版以後，先把市集的清單更新，再更新要的外掛（兩步都要；只做第二步看不到新版）：

```
claude plugin marketplace update nginx
claude plugin update ssot@nginx
claude plugin update stress@nginx
```

印出 `already at the latest version` 就是已經是最新。更新後開新的對話（或 `/reload-plugins`）才會用新版。更新不會刪你的資料（知識資料庫留著）；不要用「移除再重裝」代替更新，移除會刪資料（見下面）。

注意：

* `ssot` 沒有一直開著的程式：對話壓縮前、結束時、開新對話時開一個背景工作，做完就自己結束。
* 移除外掛時，Claude Code 預設會連它的資料資料夾和你設定的選項一起刪掉：`ssot` 的知識資料庫和備份都在資料資料夾裡，刪了就沒了。想留著資料，移除時加 `--keep-data`：`claude plugin uninstall ssot@nginx --keep-data`。`--keep-data` 只留資料資料夾；選項（Python 指令）還是會被清掉，之後重裝要再帶一次 `--config python=…`。只是暫時不用，請用 `disable`，不要 `uninstall`。

## 授權

nginx 用 [MIT 授權](LICENSE)，Copyright (c) 2026 [RuanLuojie](https://github.com/RuanLuojie)。可以自由使用、修改、再發布，包含商用；再發布時要保留 `LICENSE` 裡的版權聲明。軟體照現狀提供，不附任何保證。

每個外掛資料夾裡也有一份同樣的 `LICENSE`，因為安裝時只會拿到那個外掛的資料夾。

別人的東西保留它自己的授權：

| 在哪裡 | 是什麼 | 授權 |
|---|---|---|
| `plugins/ssot/dict/words.txt` | jieba 0.42.1 的詞典 | MIT，見 [`LICENSE-jieba.txt`](plugins/ssot/dict/LICENSE-jieba.txt) |
| `plugins/ssot/dict/TWPhrasesRev.txt`、`TSPhrases.txt`、`TSCharacters.txt` | OpenCC 的轉換表 | Apache-2.0，見 [`LICENSE-opencc.txt`](plugins/ssot/dict/LICENSE-opencc.txt) |

來源和用途寫在 [`plugins/ssot/dict/README.md`](plugins/ssot/dict/README.md)。
