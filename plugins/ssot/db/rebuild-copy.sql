-- 重建表：舊表的每一列照原樣搬到新表（編號、版本都不變），欄位照名字對。
-- 不照原樣搬的兩種：
--   told（舊版告訴過使用者哪一輪沒寫進去）：新版不通知使用者，這種紀錄沒有用處了
--   job（舊版一輪一輪的整理紀錄，用 turn_key＝對話編號/那一輪的編號記）：新版記「整理過對話檔的第幾列到第幾列」。
--     整理完的每一輪搬成一列 job，先記那一輪的編號（prompt_id），第一次整理那段對話時才讀對話檔換成列數（hooks/job.py），
--     升級時不讀對話檔（對話檔可能很大，hook 有時限）；不會因為升級就從頭再整理一次。沒整理完的（失敗的）不搬，那幾輪之後會被整理
INSERT INTO knowledge (id, type, subject, aspect, content, reason, version, item_id, target_id, path, session_key, attempt, deadline, outcome, created_at, updated_at)
  SELECT id, type, subject, aspect, content, reason, version, item_id, target_id, path, session_key, attempt, deadline, outcome, created_at, updated_at
  FROM knowledge_old WHERE type NOT IN ('told', 'job');
INSERT INTO knowledge (type, session_key, prompt_id, attempt, deadline, outcome, created_at, updated_at)
  SELECT 'job', substr(turn_key, 1, instr(turn_key || '/', '/') - 1), substr(turn_key, instr(turn_key || '/', '/') + 1), 1, coalesce(max(deadline), max(updated_at)), 'done', min(created_at), max(updated_at)
  FROM knowledge_old WHERE type = 'job' AND outcome IN ('done', 'skipped') GROUP BY turn_key;
-- 搬完核對：每一種 type 的筆數都要和舊表一樣，總數也要一樣；整理完的每一輪都要搬成一列 job。對不上就被 CHECK 擋下，整個交易不寫進去，舊表不動
CREATE TEMP TABLE rebuild_check (same INTEGER NOT NULL CONSTRAINT rebuild_count_mismatch CHECK (same = 1));
INSERT INTO rebuild_check SELECT
  NOT EXISTS (SELECT type, count(*) FROM knowledge_old WHERE type NOT IN ('told', 'job') GROUP BY type EXCEPT SELECT type, count(*) FROM knowledge GROUP BY type)
  AND (SELECT count(*) FROM knowledge_old WHERE type NOT IN ('told', 'job')) = (SELECT count(*) FROM knowledge WHERE type != 'job')
  AND (SELECT count(DISTINCT turn_key) FROM knowledge_old WHERE type = 'job' AND outcome IN ('done', 'skipped')) = (SELECT count(*) FROM knowledge WHERE type = 'job');
DROP TABLE rebuild_check;
DROP TABLE knowledge_old;
