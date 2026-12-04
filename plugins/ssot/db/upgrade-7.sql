-- 第 6 版升到第 7 版：改成只存發生過的事。重建表成現在的結構，每條知識現在的樣子搬成它的一版，整理紀錄搬成 start、piece，核對筆數。做之前程式已經先備份（hooks/kn/db.py）。
-- 搬資料要在建好表之後、建觸發器之前，所以順序和 init.sql 不同，只寫在這裡；程式把這幾支串成一支，在同一個交易裡跑完
.read rebuild-7-begin.sql
.read knowledge.sql
.read rebuild-7-copy.sql
.read vw_knowledge.sql
.read knowledge_triggers.sql
.read rebuild-7-end.sql
