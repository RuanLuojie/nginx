-- 重建表：舊表的每一列照原樣搬到新表，再刪掉舊表（欄位沒變，只有 CHECK 變）
INSERT INTO knowledge SELECT * FROM knowledge_old;
DROP TABLE knowledge_old;
