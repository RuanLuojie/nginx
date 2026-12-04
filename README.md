# nginx

給 Claude Code 用的外掛市集：一個功能一個外掛，只裝你要的。

## 有哪些外掛

| 外掛 | 做什麼 | 會花 Claude 額度嗎 |
|---|---|---|
| `ssot`（Single Source of Truth） | 記住你在對話裡定下來的事（事實、決定、偏好），一件事只存一條，變了就改寫那一條。你之後講到相關的事，它自動把那些事交給 Claude，你不用重講。詳細說明見 [`plugins/ssot/README.md`](plugins/ssot/README.md)。 | 會。每段對話壓縮前、結束時，背景 AI 整理一次那一段（預設 sonnet，可以換成 haiku 等便宜的模型）；有幾條被資料庫擋下、或一段太長、被安全機制擋下時會再問幾次。給知識不花額度。 |
| `wei`（唯、為、way） | 照作者的思維做事。平常做事時，Claude 照「劃線」（一件事出現兩個答案就還不是根本，追到只剩一個）和「偏離」（做的事要對得上目的）去想，寫的字照「文本」寫（讀的人讀一遍就懂，用你自己的語氣），放檔案、設計資料庫照「專案結構」「資料庫設計」做；計畫定下來、工具執行失敗、你要它寫一份字時，開沒有對話記憶的子 AI，從不同角色的位置對撞，找出唯一的根本。詳細說明見 [`plugins/wei/README.md`](plugins/wei/README.md)。 | 會。對撞時開子 AI（sonnet）：每次先開一個找角色，需要對撞才再開各角色的子 AI。平常做事不花額度。 |
| `disegno` | 做畫面、修畫面時照同一套觀念和範本做，做出來不像 AI 做的。開對話時只交一段很短的指路，Claude 做畫面前才去讀規則和範本 `library.html`（用瀏覽器打開就看得到每條規則做出來的樣子）。詳細說明見 [`plugins/disegno/README.md`](plugins/disegno/README.md)。 | 不會。 |

這幾個外掛互不依賴，只裝你要的。

## 需要什麼

* 已經裝好 Claude Code，而且已經登入。用電腦版 Claude（桌面應用程式）也可以；但下面的安裝指令要在終端機輸入，所以終端機（Windows 用 PowerShell 或命令提示字元）要能執行 `claude`（輸入 `claude --version` 看得到版本）。用終端機裝好的外掛，電腦版 Claude 一樣會載入。
* 每個外掛要的東西不一樣：

  | 外掛 | 要先裝 Python 嗎 | 可以用的電腦 |
  |---|---|---|
  | `wei` | 不用，外掛自己帶了 Python | 下面「wei 可以用的電腦」那張表 |
  | `ssot`、`disegno` | 要，見下面「ssot、disegno 要的 Python」 | 裝得了 Python 3 的 Windows、macOS、Linux |

### wei 可以用的電腦

先照你的系統看一下你的電腦是哪一種，再對下面的表：

* Windows：開「設定」→「系統」→「關於」，看「系統類型」。寫「x64 型處理器」就是 x64；寫「ARM 型處理器」就是 ARM。
* Mac：點左上角的蘋果 → 「關於這台 Mac」，看「晶片」。寫 Apple M1、M2、M3 這類就是 Apple 晶片；寫「處理器」、後面是 Intel 就是 Intel。
* Linux：在終端機輸入 `uname -m`。印出 `x86_64` 就是 x64；印出 `aarch64` 就是 ARM64。

| 你的電腦 | 能用嗎 | 測過的系統 |
|---|---|---|
| Windows，x64 | 能 | Windows Server 2025 |
| Mac，Apple 晶片 | 能 | macOS 26 |
| Mac，Intel | 能 | macOS 26 |
| Ubuntu、Debian 這類 Linux，x64 | 能 | Ubuntu 24.04 |
| Ubuntu、Debian 這類 Linux，ARM64（例：樹莓派裝 64 位元系統） | 能 | Ubuntu 24.04 |
| Alpine Linux，x64 或 ARM64 | 能 | Alpine 3.20 |
| Windows，ARM | 沒測過，不保證 | — |
| 32 位元的系統（例：樹莓派裝 32 位元系統） | 不能 | — |

* wei 帶的 Python 跟 wei 的其他檔放在一起，在 Claude Code 存外掛的資料夾裡；不會裝進系統，也不會動你電腦上原本的 Python 和 `PATH`。裝好後約佔 160 MB 硬碟，下載量也差不多。
* 在 Mac、Linux 上，wei 帶的 Python 在你的電腦上跑不起來時，開新對話時 Claude 會跟你說「wei 沒有啟動」，並給你兩個值。你不用自己裝 Python，把這兩個值貼到 <https://github.com/RuanLuojie/nginx/issues> 回報就好。

### ssot、disegno 要的 Python

電腦上要有 Python 3，而且 `python`（Windows）或 `python3`（macOS、Linux）在系統的 `PATH` 裡找得到。Windows 安裝 Python 時請勾「Add python.exe to PATH」。電腦版 Claude 不讀 PowerShell 的設定檔，`PATH` 要設在 Windows 的使用者或系統環境變數裡，改完要把電腦版 Claude 完全關掉再開。

## 安裝

在終端機（Windows 用 PowerShell 或命令提示字元）依序輸入：

1. 把這個市集加進 Claude Code：

   ```
   claude plugin marketplace add RuanLuojie/nginx
   ```

2. 裝你要的外掛（不用全部都裝）。

   `wei` 直接裝：

   ```
   claude plugin install wei@nginx
   ```

   `ssot`、`disegno` 一定要在安裝時告訴它 Python 的指令（**每個系統都要，包含 macOS、Linux**；原因和怎麼選見 [`plugins/ssot/README.md`](plugins/ssot/README.md) 的「3. 安裝」）：

   ```
   claude plugin install ssot@nginx --config python=python3
   claude plugin install disegno@nginx --config python=python3
   ```

   Windows 把 `python3` 換成 `python` 或 `py`。

3. 重新開一個 `claude` 對話。已經開著的對話，輸入 `/reload-plugins` 也可以。

確認裝好了：輸入 `claude plugin list`，會看到你裝的那幾個（`ssot@nginx`、`wei@nginx`、`disegno@nginx`）。

## ssot 怎麼用、資料在哪

都寫在 [`plugins/ssot/README.md`](plugins/ssot/README.md)。

## 關掉、再打開、移除

把 `名稱` 換成 `ssot`、`wei` 或 `disegno`：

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
claude plugin update wei@nginx
claude plugin update disegno@nginx
```

印出 `already at the latest version` 就是已經是最新。更新後開新的對話（或 `/reload-plugins`）才會用新版。更新不會刪你的資料（知識資料庫留著）；不要用「移除再重裝」代替更新，移除會刪資料（見下面）。

注意：

* `ssot` 沒有一直開著的程式：對話壓縮前、結束時、開新對話時開一個背景工作，做完就自己結束。
* 移除外掛時，Claude Code 預設會連它的資料資料夾和你設定的選項一起刪掉：`ssot` 的知識資料庫和備份都在資料資料夾裡，刪了就沒了。想留著資料，移除時加 `--keep-data`：`claude plugin uninstall ssot@nginx --keep-data`。`--keep-data` 只留資料資料夾；`ssot`、`disegno` 安裝時設的選項（Python 指令）還是會被清掉，之後重裝要再帶一次 `--config python=…`。只是暫時不用，請用 `disable`，不要 `uninstall`。

## 授權

nginx 用 [MIT 授權](LICENSE)，Copyright (c) 2026 [RuanLuojie](https://github.com/RuanLuojie)。可以自由使用、修改、再發布，包含商用；再發布時要保留 `LICENSE` 裡的版權聲明。軟體照現狀提供，不附任何保證。

每個外掛資料夾裡也有一份同樣的 `LICENSE`，因為安裝時只會拿到那個外掛的資料夾。

別人的東西保留它自己的授權：

| 在哪裡 | 是什麼 | 授權 |
|---|---|---|
| `plugins/ssot/dict/words.txt` | jieba 0.42.1 的詞典 | MIT，見 [`LICENSE-jieba.txt`](plugins/ssot/dict/LICENSE-jieba.txt) |
| `plugins/ssot/dict/TWPhrasesRev.txt`、`TSPhrases.txt`、`TSCharacters.txt` | OpenCC 的轉換表 | Apache-2.0，見 [`LICENSE-opencc.txt`](plugins/ssot/dict/LICENSE-opencc.txt) |

來源和用途寫在 [`plugins/ssot/dict/README.md`](plugins/ssot/dict/README.md)。
