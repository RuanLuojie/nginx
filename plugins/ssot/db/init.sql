-- 建資料庫的順序只寫在這裡：表（含索引），再來 view、表的觸發器，最後找知識用的全文索引
.read knowledge.sql
.read vw_knowledge.sql
.read knowledge_triggers.sql
.read knowledge_fts.sql
