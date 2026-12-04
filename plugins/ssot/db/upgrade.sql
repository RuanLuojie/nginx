-- 第 1～4 版升到第 5 版，都走同一步（之後再接第 5 版升第 6 版的 upgrade-6.sql）：重建表成現在的結構，舊的每一列照原樣搬過來、核對筆數。做之前程式已經先備份（hooks/kn/db.py）。
-- 搬資料要在建好表之後、建觸發器之前（觸發器會在搬 uses、file 時把版本加 1），所以順序和 init.sql 不同，只寫在這裡；程式把這幾支串成一支，在同一個交易裡跑完
.read rebuild-begin.sql
.read v6/knowledge.sql
.read rebuild-copy.sql
.read v6/vw_knowledge.sql
.read v6/knowledge_triggers.sql
.read rebuild-end.sql
