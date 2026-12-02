-- 第 2 版（0.1.1）的資料庫結構，給升級測試用：原樣取自 0.1.1 的 db/knowledge.sql、vw_knowledge.sql、knowledge_fts.sql
-- 知識主題的表：一件事一列（fact、decision、preference），加上知識之間的連結（uses）、知識和檔案的綁定（file）、自動給過的紀錄（given、context）、每一輪的背景工作（job）
CREATE TABLE IF NOT EXISTS knowledge (
  id INTEGER PRIMARY KEY AUTOINCREMENT,                              -- 固定編號：改寫、改名都不變，刪掉後不重用
  type TEXT NOT NULL CONSTRAINT bad_type CHECK (type IN ('fact', 'decision', 'preference', 'uses', 'file', 'given', 'context', 'job')),  -- 種類
  subject TEXT CONSTRAINT subject_length CHECK (subject IS NULL OR (subject = trim(subject) AND length(subject) BETWEEN 1 AND 40)),            -- 對象，例：天空
  aspect TEXT CONSTRAINT aspect_length CHECK (aspect IS NULL OR (aspect = trim(aspect) AND length(aspect) BETWEEN 1 AND 40)),                -- 面向，例：顏色
  content TEXT CONSTRAINT content_length CHECK (content IS NULL OR (content = trim(content) AND length(content) BETWEEN 1 AND 1000)),         -- 內容
  reason TEXT CONSTRAINT reason_length CHECK (reason IS NULL OR length(reason) <= 500),       -- 知識：為什麼；job：沒寫進去的項目和原因
  version INTEGER CONSTRAINT bad_version CHECK (version IS NULL OR version >= 1),           -- 知識的版本：內容、名稱、uses、file 任何一項改動就加 1；given 記的是給出去的那一版
  item_id INTEGER REFERENCES knowledge(id) ON DELETE CASCADE,        -- uses、file、given 屬於哪一條知識
  target_id INTEGER REFERENCES knowledge(id),                        -- uses 用到哪一條；還被用到的知識刪不掉
  path TEXT CONSTRAINT path_length CHECK (path IS NULL OR length(path) BETWEEN 1 AND 4096), -- file 綁的檔案（正規化後的絕對路徑）
  session_key TEXT,                                                  -- given、context 是哪段對話：session_id，子代理再加 /agent_id
  turn_key TEXT,                                                     -- job 是哪一輪：session_id/prompt_id
  attempt INTEGER CONSTRAINT bad_attempt CHECK (attempt IS NULL OR attempt >= 1),           -- job 第幾次
  deadline INTEGER,                                                  -- job 的時限（毫秒）
  outcome TEXT CONSTRAINT bad_outcome CHECK (outcome IS NULL OR outcome IN ('done', 'skipped', 'failed')),  -- job 的結果；還沒結束是 NULL
  created_at INTEGER NOT NULL,                                       -- 毫秒
  updated_at INTEGER NOT NULL,                                       -- 毫秒；寫了就不改的列和 created_at 一樣
  CONSTRAINT item_shape CHECK (type NOT IN ('fact', 'decision', 'preference') OR (subject IS NOT NULL AND aspect IS NOT NULL AND content IS NOT NULL AND version IS NOT NULL
    AND item_id IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL AND turn_key IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL)),
  CONSTRAINT decision_reason CHECK (type != 'decision' OR length(trim(coalesce(reason, ''))) > 0),
  CONSTRAINT uses_shape CHECK (type != 'uses' OR (item_id IS NOT NULL AND target_id IS NOT NULL AND item_id != target_id
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND path IS NULL AND session_key IS NULL AND turn_key IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL)),
  CONSTRAINT file_shape CHECK (type != 'file' OR (item_id IS NOT NULL AND path IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND target_id IS NULL AND session_key IS NULL AND turn_key IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL)),
  CONSTRAINT given_shape CHECK (type != 'given' OR (item_id IS NOT NULL AND session_key IS NOT NULL AND version IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND target_id IS NULL AND path IS NULL AND turn_key IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL)),
  CONSTRAINT context_shape CHECK (type != 'context' OR (session_key IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND path IS NULL AND turn_key IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL)),
  CONSTRAINT job_shape CHECK (type != 'job' OR (turn_key IS NOT NULL AND attempt IS NOT NULL AND deadline IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL))
);

-- 同一件事只能有一列：名稱照 NFKC 正規化後寫入，英文不分大小寫
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_name ON knowledge (subject COLLATE NOCASE, aspect COLLATE NOCASE) WHERE type IN ('fact', 'decision', 'preference');
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_uses ON knowledge (item_id, target_id) WHERE type = 'uses';
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_file ON knowledge (item_id, path) WHERE type = 'file';
-- 同一輪的同一次只有一支搶得到（SQL_Design：唯一限制放在「那件事、第幾次」上）
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_job ON knowledge (turn_key, attempt) WHERE type = 'job';
CREATE INDEX IF NOT EXISTS knowledge_path ON knowledge (path) WHERE type = 'file';
CREATE INDEX IF NOT EXISTS knowledge_trail ON knowledge (session_key, item_id) WHERE type IN ('given', 'context');
CREATE INDEX IF NOT EXISTS knowledge_target ON knowledge (target_id) WHERE type = 'uses';
CREATE INDEX IF NOT EXISTS knowledge_item ON knowledge (item_id) WHERE type IN ('uses', 'file', 'given');

-- item_id、target_id 只能指向知識（fact、decision、preference）
CREATE TRIGGER IF NOT EXISTS knowledge_points_to_item BEFORE INSERT ON knowledge
WHEN (NEW.item_id IS NOT NULL AND (SELECT type FROM knowledge WHERE id = NEW.item_id) NOT IN ('fact', 'decision', 'preference'))
  OR (NEW.target_id IS NOT NULL AND (SELECT type FROM knowledge WHERE id = NEW.target_id) NOT IN ('fact', 'decision', 'preference'))
BEGIN SELECT RAISE(ABORT, 'not_knowledge'); END;

-- uses 不能繞成環：要加的這一條，被用到的那一條（往下追）已經用到這一條，就擋
CREATE TRIGGER IF NOT EXISTS knowledge_no_cycle BEFORE INSERT ON knowledge
WHEN NEW.type = 'uses' AND EXISTS (SELECT 1 FROM vw_knowledge v, json_each(v.reach) r WHERE v.id = NEW.target_id AND json_extract(r.value, '$.id') = NEW.item_id)
BEGIN SELECT RAISE(ABORT, 'uses_cycle'); END;

-- uses、file 有增減，那條知識的版本加 1
CREATE TRIGGER IF NOT EXISTS knowledge_link_added AFTER INSERT ON knowledge WHEN NEW.type IN ('uses', 'file')
BEGIN UPDATE knowledge SET version = version + 1, updated_at = NEW.created_at WHERE id = NEW.item_id; END;
CREATE TRIGGER IF NOT EXISTS knowledge_link_removed AFTER DELETE ON knowledge WHEN OLD.type IN ('uses', 'file')
BEGIN UPDATE knowledge SET version = version + 1, updated_at = CAST(strftime('%s', 'now') AS INTEGER) * 1000 WHERE id = OLD.item_id; END;
-- 知識主題唯一的一支 view：每一列都在，加上算出來的欄；讀的人照 type 取自己要的
CREATE VIEW IF NOT EXISTS vw_knowledge AS
SELECT k.*,
  -- 這條用到的編號（JSON 清單，照編號排）
  (SELECT coalesce(json_group_array(u.target_id), '[]') FROM (SELECT target_id FROM knowledge WHERE type = 'uses' AND item_id = k.id ORDER BY target_id) u) AS uses_ids,
  -- 綁的檔案（JSON 清單）
  (SELECT coalesce(json_group_array(f.path), '[]') FROM (SELECT path FROM knowledge WHERE type = 'file' AND item_id = k.id ORDER BY path) f) AS paths,
  -- 往下追 uses 追得到的每一條和最少幾層（JSON 清單 [{"id", "depth"}]）；不會成環（knowledge_no_cycle），層數上限只是保險
  (SELECT coalesce(json_group_array(json_object('id', r.id, 'depth', r.depth)), '[]') FROM (
     WITH RECURSIVE reach(id, depth) AS (
       SELECT target_id, 1 FROM knowledge WHERE type = 'uses' AND item_id = k.id
       UNION SELECT u.target_id, reach.depth + 1 FROM reach JOIN knowledge u ON u.type = 'uses' AND u.item_id = reach.id WHERE reach.depth < 64)
     SELECT id, min(depth) AS depth FROM reach GROUP BY id ORDER BY depth, id) r) AS reach,
  -- 已經拿到目前這一版的對話（JSON 清單）：given 在那段對話最後一列 context 之後（用 id 比，不用時間），版本和現在一樣
  (SELECT coalesce(json_group_array(DISTINCT g.session_key), '[]') FROM knowledge g
     WHERE g.type = 'given' AND g.item_id = k.id AND g.version = k.version
       AND g.id > coalesce((SELECT max(c.id) FROM knowledge c WHERE c.type = 'context' AND c.session_key = g.session_key), 0)) AS given_keys,
  -- 這個對象底下最近一次改動（目錄照它排，新的在前）
  (SELECT max(s.updated_at) FROM knowledge s WHERE s.type IN ('fact', 'decision', 'preference') AND s.subject = k.subject COLLATE NOCASE) AS subject_updated_at,
  -- job 過了時限還沒有結果，而且是這一輪最新的一次
  (k.type = 'job' AND k.outcome IS NULL AND k.deadline < CAST(strftime('%s', 'now') AS INTEGER) * 1000
     AND k.attempt = (SELECT max(j.attempt) FROM knowledge j WHERE j.type = 'job' AND j.turn_key = k.turn_key)) AS stuck
FROM knowledge k;
-- 找知識用的全文索引：每條知識（fact、decision、preference）的對象、面向、內容切成段（kn_grams：中文每兩個字一段、英文數字一個字一段，見 hooks/kn/db.py），由觸發器和 knowledge 同步；rowid 就是知識的編號
-- kn_grams 是程式在每條連線註冊的函式；沒有註冊的連線（例：自己用 sqlite3 開）新增、改寫知識會失敗，刪除不受影響
CREATE VIRTUAL TABLE IF NOT EXISTS knowledge_fts USING fts5(grams, tokenize = 'unicode61 remove_diacritics 0');
-- 每一段出現在幾條知識裡（BM25 的 IDF 用）
CREATE VIRTUAL TABLE IF NOT EXISTS knowledge_fts_vocab USING fts5vocab(knowledge_fts, 'row');

CREATE TRIGGER IF NOT EXISTS knowledge_fts_added AFTER INSERT ON knowledge WHEN NEW.type IN ('fact', 'decision', 'preference')
BEGIN INSERT INTO knowledge_fts (rowid, grams) VALUES (NEW.id, kn_grams(NEW.subject || ' ' || NEW.aspect || ' ' || NEW.content)); END;
CREATE TRIGGER IF NOT EXISTS knowledge_fts_changed AFTER UPDATE OF subject, aspect, content ON knowledge WHEN NEW.type IN ('fact', 'decision', 'preference')
BEGIN UPDATE knowledge_fts SET grams = kn_grams(NEW.subject || ' ' || NEW.aspect || ' ' || NEW.content) WHERE rowid = NEW.id; END;
CREATE TRIGGER IF NOT EXISTS knowledge_fts_removed AFTER DELETE ON knowledge WHEN OLD.type IN ('fact', 'decision', 'preference')
BEGIN DELETE FROM knowledge_fts WHERE rowid = OLD.id; END;

-- 升級到有索引的版本時，補上已經存在的知識（已經有的不重複補）
INSERT INTO knowledge_fts (rowid, grams) SELECT id, kn_grams(subject || ' ' || aspect || ' ' || content) FROM knowledge
WHERE type IN ('fact', 'decision', 'preference') AND id NOT IN (SELECT rowid FROM knowledge_fts);
