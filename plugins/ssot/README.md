# ssot（Single Source of Truth）

知識庫：你在對話裡定下的事，整理成一條一條的知識；之後 Claude 讀檔、改檔之前，先拿到跟這件事有關的知識。

## 一條知識長什麼樣子

```
#3（shop）每日備份：資料庫壞掉時還原得回來
- 時間：每天凌晨 03:00
- 保留份數：最近 14 份
- 存放位置：NAS
```

第一行是編號、專案、知識名稱、知識目的，下面每行一條內容。專案是這條知識在講的那個專案的名稱，跟每個專案都有關的（例：你的偏好）沒有專案。在哪個資料夾開的對話，都找得到每一條知識。

## 怎麼運作

1. 對話快被壓縮、對話結束時，ssot 在背景把這段對話交給 Sonnet 5.5 整理：已經有的主題就在那一條裡加一行、改一行或刪一行，沒有的才新增一條。只收事實、決定和理由、你的偏好；待辦、進度、還在討論的、你說「先不要」「之後再說」的都不收。
2. Claude 讀檔、改檔之前，ssot 用你最後一句話和那個檔名找知識，把相關的整條交給 Claude。分不出是哪幾條、或你的話沒有重點（例：「好」）時，什麼都不給；同一段對話給過、之後沒改過的不再給。
3. Claude 要再看某一條，可以用編號或知識名稱查（工具 `knowledge_get`），找不到時回「沒有這一條」。

整理用你的 Claude 額度（Sonnet 5.5），在背景跑，不會打斷你。找知識在你自己的電腦上算，不花額度。整理沒做完（例：電腦關機），下次開對話時自動補。

## 安裝

在終端機依序輸入：

1. 加入市集（加過就跳過）：

   ```
   claude plugin marketplace add RuanLuojie/nginx
   ```

2. 安裝：

   ```
   claude plugin install ssot@nginx
   ```

3. 開新的對話，或在對話裡輸入 `/reload-plugins`。

不用裝 Python 或 .NET。支援的系統跟 wei 一樣（Windows x64、macOS、Ubuntu、Alpine Linux），見[市集的說明](../../README.md)。

## 從舊版更新

更新到這一版後第一次開對話，舊版存的知識和資料都會刪掉，從空的知識庫開始。

## 知識存在哪

你自己的電腦，Claude Code 給外掛的資料夾裡（`~/.claude/plugins/data/ssot-nginx/kb/`）：

- `knowledge.json`：整個知識庫
- `backup/`：每天一份，留最近 7 份
- `ssot.log`：整理失敗、沒寫進去的項目會記在這裡

## 授權

- ssot：MIT，© 2026 RuanLuojie（[LICENSE](LICENSE)）
- 向量模型 bge-small-zh-v1.5：MIT，© BAAI
