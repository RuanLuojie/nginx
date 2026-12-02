---
name: forget
description: 刪掉一條知識（照編號）。只有使用者自己輸入 /ssot:forget 編號 才會用到。
disable-model-invocation: true
---

這個指令由 SSOT 的 hook 自己處理：使用者輸入 `/ssot:forget 編號` 時，hook 直接刪掉那一條並把結果顯示給使用者，不經過你。

你現在讀到這段，代表 hook 沒有攔下這個指令（hook 沒有跑，或沒有載入）。不要自己去改資料庫，只用繁體中文告訴使用者：「SSOT 的 hook 沒有回應；請用 `/plugin` 看 ssot 有沒有錯誤，並確認 Python 指令（`python`）設對了。」然後結束。
