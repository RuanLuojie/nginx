# disegno

做畫面、修畫面時，讓 Claude 照同一套範本做，做出來不像 AI 做的。不花額度。disegno 是義大利文的 design。

## 需要什麼

- 支援的系統見 nginx 的 [README](../../README.md#支援的系統)，不用另外裝程式

## 安裝

在終端機輸入：

```
claude plugin install disegno --marketplace RuanLuojie/nginx
```

再開新的對話，或在對話裡輸入 `/reload-plugins`。

## 怎麼用

裝好就會自己動：叫 Claude 做畫面、修畫面，它會先讀規則和範本再動手。

看範本：用瀏覽器打開 `~/.claude/plugins/cache/nginx/disegno/版本/library.html`（`版本` 是最新的那個資料夾），不用連網。最後兩區是兩種樣子並排，跟 Claude 說每一項要哪一邊。

## 資料放在哪裡

`~/.claude/plugins/data/disegno-nginx/`：哪一段對話讀過規則的紀錄。

移除：先開著一段 Claude Code 的對話，再用 `claude plugin uninstall disegno@nginx`，程式和紀錄會馬上刪掉。

## 授權

MIT，© 2026 RuanLuojie（[LICENSE](LICENSE)）
