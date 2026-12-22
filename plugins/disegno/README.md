# disegno

做畫面、修畫面時，讓 Claude 照同一套範本做，做出來不像 AI 做的。不花額度。disegno 是義大利文的 design。

## 安裝

照 nginx 的 [README](../../README.md) 裝，不用先裝 Python 或其他軟體，支援的系統見那一份的[表](../../README.md#支援的系統)：

```
claude plugin install disegno@nginx
```

## 看範本

用瀏覽器打開 `~/.claude/plugins/cache/nginx/disegno/版本/library.html`（`版本` 是資料夾裡唯一的那個資料夾），不用連網。

最後兩區是還沒定的：兩種樣子並排，跟 Claude 說每一項要哪一邊。
