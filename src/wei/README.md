# wei（唯、為、way）

讓 Claude 照作者的思維做事：你講的需求存成 PLAN，你同意了才動工。

## 它做什麼

| 功能 | 做什麼 | 花額度嗎 |
|---|---|---|
| 思維 | 開對話時交給 Claude，平常做事照著做 | 不會 |
| PLAN | 你定下的需求存在這裡；新的功能，Claude 先用幾行講會做成什麼，你同意了才動工 | 不會 |
| PLAN 面板 | 在對話右邊看每個專案的 PLAN，Claude 一改就跟著變 | 不會 |
| 對撞 | 每次回覆你之前，Claude 先站在不同的人的位置挑問題 | 不會另外花：不開子 AI |

## 需要什麼

- 支援的系統見 nginx 的 [README](../../README.md#支援的系統)，不用另外裝程式
- 硬碟空間約 1.1 GB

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
| 記下一個需求 | 直接跟 Claude 講；它說會做成什麼，你回「好」就開始做 |
| 看 PLAN | 在對話裡輸入 `/plan-pane`，右邊打開面板；上面的格子打字就能找 |
| 改 PLAN、拿掉一筆 | 直接跟 Claude 講要改成什麼 |
| 關掉在背景跑的 wei | Windows：在右下角的 wei 圖示按右鍵，選「關閉 wei」；重開機或再開對話就會打開 |

Windows 開機時 wei 會自己打開；Linux 是開對話時打開，關機時關掉。

## 資料放在哪裡

都在你自己的電腦，只有這台連得到：

| 位置 | 放什麼 |
|---|---|
| `~/.claude/plugins/data/wei-nginx/` | PLAN（自己的 Postgres 資料庫，在 `database/`）、更新前的備份、暫存和紀錄 |

- 移除：`claude plugin uninstall wei@nginx`，PLAN、程式、開機啟動都會刪掉；移除之前先開著一段 Claude Code 的對話，才會馬上刪完。
- PLAN 要留著就用 `claude plugin disable wei@nginx`。

## 授權

- wei：MIT，© 2026 RuanLuojie（[LICENSE](LICENSE)）
- 找最像的 PLAN 用的模型 EmbeddingGemma 300M（Google）：[Gemma 使用條款](model/GEMMA_TERMS.md)、[使用限制](model/GEMMA_PROHIBITED_USE.md)，改過的地方見 [NOTICE](model/NOTICE)
- 其他帶的東西（例：Postgres）：見 [THIRD-PARTY.md](THIRD-PARTY.md)
