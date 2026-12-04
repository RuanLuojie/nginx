-- 第 5 版升到第 6 版的第一段：搶寫入鎖、確認還沒升過，把切好的詞從「一條知識一列、整串用空白隔開」拆成「一個詞一列」。
-- 照原樣拆開搬過來（版本、詞表的指紋都不變，不用重切）；一個詞都沒有的知識留一列空的，表示切過了。拆完核對：每一條原本有切好的詞的知識，都還有
BEGIN IMMEDIATE;
CREATE TEMP TABLE upgrade_guard (version INTEGER NOT NULL CONSTRAINT already_upgraded CHECK (version < 6));
INSERT INTO upgrade_guard SELECT user_version FROM pragma_user_version;
DROP TABLE upgrade_guard;
CREATE TEMP TABLE old_terms AS SELECT item_id, version, reason, content, created_at, updated_at FROM knowledge WHERE type = 'terms';
DROP INDEX IF EXISTS knowledge_terms;
DELETE FROM knowledge WHERE type = 'terms';
INSERT INTO knowledge (type, item_id, version, reason, content, created_at, updated_at)
  WITH RECURSIVE split (item_id, version, reason, word, rest, created_at, updated_at) AS (
    SELECT item_id, version, reason, '', content || ' ', created_at, updated_at FROM temp.old_terms
    UNION ALL
    SELECT item_id, version, reason, substr(rest, 1, instr(rest, ' ') - 1), substr(rest, instr(rest, ' ') + 1), created_at, updated_at FROM split WHERE rest != '')
  SELECT DISTINCT 'terms', item_id, version, reason, word, created_at, updated_at FROM split WHERE word != ''
  UNION
  SELECT 'terms', item_id, version, reason, '', created_at, updated_at FROM temp.old_terms WHERE trim(content) = '';
CREATE TEMP TABLE split_check (same INTEGER NOT NULL CONSTRAINT words_count_mismatch CHECK (same = 1));
INSERT INTO split_check SELECT (SELECT count(DISTINCT item_id) FROM temp.old_terms) = (SELECT count(DISTINCT item_id) FROM knowledge WHERE type = 'terms');
DROP TABLE split_check;
DROP TABLE old_terms;
