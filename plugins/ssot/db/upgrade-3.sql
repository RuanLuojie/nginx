-- 第 2 版 → 第 3 版：knowledge 多了 name、keyword、say、terms 四種列。SQLite 不能改表上的 CHECK，所以照官方的做法重建表：
-- 舊表改名、建新表、整份複製（編號、版本都不變：觸發器在複製之後才建）、刪舊表，view、索引、觸發器照原樣重建。做之前程式已經先備份（hooks/kn/db.py）。
-- 執行順序只寫在這裡；程式把這幾支串成一支，在同一個交易裡跑完
.read rebuild-begin.sql
.read knowledge.sql
.read rebuild-copy.sql
.read vw_knowledge.sql
.read knowledge_triggers.sql
.read knowledge_fts.sql
.read rebuild-end.sql
