# nginx

給 Claude Code 用的外掛市集，一個功能一個外掛，只裝你要的。

## 有哪些外掛

| 外掛 | 做什麼 | 花額度嗎 |
|---|---|---|
| [ssot](plugins/ssot/README.md) | 知識庫：把你定下的事整理成知識，Claude 讀改檔前交給它 | 會：對話快被壓縮、結束時用 Sonnet 5.5 整理 |
| [wei](plugins/wei/README.md) | 照作者的思維做事，每次回覆你之前先對撞 | 不會 |
| [disegno](plugins/disegno/README.md) | 做畫面照同一套範本，做出來不像 AI 做的 | 不會 |

## 需要什麼

- 裝好、登入的 Claude Code；在終端機輸入 `claude --version` 看得到版本
- 不用先裝 Python 或其他軟體，支援的系統見下表

### 支援的系統

| 作業系統 | 測過的版本 | 架構 |
|---|---|---|
| Windows | 11、Server 2025 | x64 |
| macOS | 26 | Apple 晶片、Intel |
| Ubuntu | 24.04 | x64、ARM64 |
| Alpine Linux | 3.20 | x64、ARM64 |

32 位元的系統不能用。

不知道自己的電腦是哪一種架構：

- Windows：設定 → 系統 → 關於 → 系統類型
- Mac：左上角蘋果 → 關於這台 Mac → 晶片
- Linux：終端機輸入 `uname -m`，`x86_64` 是 x64，`aarch64` 是 ARM64

wei 裝好約佔 160 MB，不會動你電腦上原本的 Python；ssot 裝好約佔 130 MB（向量模型約 96 MB）；disegno 裝好約佔 20 MB。跑不起來時，開對話時 Claude 會告訴你怎麼回報。

## 安裝

在終端機依序輸入：

1. 加入市集：

   ```
   claude plugin marketplace add RuanLuojie/nginx
   ```

2. 裝要的外掛：

   ```
   claude plugin install wei@nginx
   claude plugin install ssot@nginx
   claude plugin install disegno@nginx
   ```

3. 開新的對話，或在對話裡輸入 `/reload-plugins`。

## 關掉、打開、移除

`名稱` 換成 `ssot`、`wei` 或 `disegno`：

| 要做什麼 | 指令 |
|---|---|
| 暫時關掉，資料留著 | `claude plugin disable 名稱@nginx` |
| 再打開 | `claude plugin enable 名稱@nginx` |
| 移除，資料留著 | `claude plugin uninstall 名稱@nginx --keep-data` |
| 移除，資料一起刪 | `claude plugin uninstall 名稱@nginx` |
| 移除，資料和程式檔一次清掉 | 在對話裡輸入 `/名稱:remove` |

改完開新的對話才會生效。

只移除其中幾個時，程式檔由 Claude Code 在 14 天後自動刪掉。

全部都不用了，要刪得乾淨：

1. 移除市集，三個外掛和它們的資料會一起刪掉：

   ```
   claude plugin marketplace remove nginx
   ```

2. 關掉所有對話，刪掉留下的程式檔（一個外掛都沒裝時，Claude Code 不會自動刪）：

   Windows（PowerShell）：

   ```
   Remove-Item -Recurse -Force "$HOME\.claude\plugins\cache\nginx"
   ```

   macOS、Linux：

   ```
   rm -rf ~/.claude/plugins/cache/nginx
   ```

移除後還留著的只有一樣：用過 wei 的專案裡的 `private/.git`。那是 wei 替你留的修改紀錄，不會跟著刪；不要的話，自己刪掉那個資料夾。

## 更新

要做兩步：

1. 更新市集清單：

   ```
   claude plugin marketplace update nginx
   ```

2. 更新外掛：

   ```
   claude plugin update 名稱@nginx
   ```

開新的對話才會用新版。不要用移除再重裝代替更新，移除會刪掉資料。

## 回報問題

1. 在出問題的那段對話貼上這一句：

   ```
   把這個問題整理成一份回報給我看，不要寄出。要有：外掛和版本、作業系統、做了什麼、結果怎樣、錯誤訊息。拿掉密碼、金鑰、客戶資料。
   ```

2. 看過內容，用自己的信箱寄到 support@vaerontechnology.com。

## 授權

- nginx 和每個外掛：MIT，© 2026 RuanLuojie（[LICENSE](LICENSE)）
- ssot 帶的向量模型 bge-small-zh-v1.5：MIT，© BAAI
