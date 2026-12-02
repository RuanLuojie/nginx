-- 第 3 版 → 第 4 版：knowledge 多了 told 一種列（哪一輪沒寫進知識庫，已經告訴過哪段對話）。和第 3 版一樣照官方的做法重建表，編號、版本都不變。做之前程式已經先備份（hooks/kn/db.py）。
-- 執行順序只寫在這裡；程式把這幾支串成一支，在同一個交易裡跑完
.read rebuild-begin.sql
.read knowledge.sql
.read rebuild-copy.sql
.read vw_knowledge.sql
.read knowledge_triggers.sql
.read knowledge_fts.sql
.read rebuild-end.sql
