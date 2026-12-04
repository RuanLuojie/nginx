-- 第 6 版升到第 7 版：舊表搬到新表，編號、版本都不變
--   知識：現在的樣子搬成它的一版（沒記是哪段對話寫的，專案由 vw_knowledge 歸到第一段記下資料夾的對話）；
--   uses、file、keyword、say、terms：本來掛在那一條上，那一條的編號就是它這一版那一列，照原樣搬
--   name、given、context：照原樣搬
--   job：寫了結果的搬成 piece（舊版搬來、只記那一輪編號的也是）；還沒有結果的搬成 start
INSERT INTO knowledge (id, type, subject, aspect, content, reason, version, item_id, target_id, path, session_key, created_at, updated_at)
  SELECT id, type, subject, aspect, content, reason, version, item_id, target_id, path, session_key, created_at, updated_at
  FROM knowledge_old WHERE type IN ('fact', 'decision', 'preference', 'uses', 'file', 'keyword', 'say', 'terms', 'name', 'given', 'context');
INSERT INTO knowledge (type, session_key, path, start_line, end_line, prompt_id, attempt, outcome, reason, created_at, updated_at)
  SELECT 'piece', session_key, path, start_line, end_line, prompt_id, CASE WHEN prompt_id IS NULL THEN attempt END, outcome, reason, updated_at, updated_at
  FROM knowledge_old WHERE type = 'job' AND outcome IS NOT NULL;
INSERT INTO knowledge (type, session_key, path, start_line, end_line, attempt, deadline, created_at, updated_at)
  SELECT 'start', session_key, path, start_line, end_line, attempt, deadline, created_at, created_at
  FROM knowledge_old WHERE type = 'job' AND outcome IS NULL;
-- 搬完核對：照原樣搬的每一種 type 筆數都要和舊表一樣，整理紀錄的筆數也要一樣。對不上就被 CHECK 擋下，整個交易不寫進去，舊表不動
CREATE TEMP TABLE rebuild_check (same INTEGER NOT NULL CONSTRAINT rebuild_count_mismatch CHECK (same = 1));
INSERT INTO rebuild_check SELECT
  NOT EXISTS (SELECT type, count(*) FROM knowledge_old WHERE type != 'job' GROUP BY type EXCEPT SELECT type, count(*) FROM knowledge WHERE type NOT IN ('piece', 'start') GROUP BY type)
  AND (SELECT count(*) FROM knowledge_old WHERE type != 'job') = (SELECT count(*) FROM knowledge WHERE type NOT IN ('piece', 'start'))
  AND (SELECT count(*) FROM knowledge_old WHERE type = 'job') = (SELECT count(*) FROM knowledge WHERE type IN ('piece', 'start'));
DROP TABLE rebuild_check;
DROP TABLE knowledge_old;
