---
name: remove
description: 移除 disegno：把 disegno 的外掛、資料、程式檔一次清掉，不留到 14 天後。只有使用者自己打 /disegno:remove 時用。
---

# 移除 disegno

使用者打了 `/disegno:remove`。照下面三步做，只動 disegno 自己的東西：別的外掛、別的對話正在用的都不碰。

位置：這個技能所在的資料夾往上三層，是 disegno 這一版的程式資料夾；再往上一層是 disegno 每一版的資料夾（下面叫「程式資料夾」），再往上一層的名字是市集名稱。

1. 看有沒有別的對話還在用：每一版的資料夾裡有 `.in_use/`，裡面一個檔是一個開著的 Claude Code，檔名是程序編號。逐一看那個程序還在不在（Windows：`tasklist /FI "PID eq <編號>" /NH`；macOS、Linux：`kill -0 <編號>`）。還在的超過一個（其中一個是這段對話自己），就停下來，告訴使用者還有幾段對話開著，請他先關掉再打一次 `/disegno:remove`。
2. 移除外掛和資料：`claude plugin uninstall disegno@<市集名稱>`。
3. 刪掉程式檔：把「程式資料夾」整個刪掉。

做完告訴使用者三件事：disegno 的外掛、資料、程式檔都刪了；這段對話關掉之前，每個動作可能出現找不到 disegno 掛鉤的訊息，關掉重開就沒有；哪一步沒做成就照實講是哪一步、為什麼。
