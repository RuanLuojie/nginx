-- 知識主題的表：一件事一列（fact、decision、preference），加上知識之間的連結（uses）、知識和檔案的綁定（file）、自動給過的紀錄（given、context）、每一輪的背景工作（job）、
-- 找知識用的：東西的叫法（name）、一條知識的關鍵詞和使用者可能的說法（keyword、say）、程式切好的詞（terms，由程式從內容、關鍵詞、說法算出來，不是背景 AI 寫的）、
-- 沒寫進知識庫的那一輪已經告訴過哪段對話（told）
CREATE TABLE IF NOT EXISTS knowledge (
  id INTEGER PRIMARY KEY AUTOINCREMENT,                              -- 固定編號：改寫、改名都不變，刪掉後不重用
  type TEXT NOT NULL CONSTRAINT bad_type CHECK (type IN ('fact', 'decision', 'preference', 'uses', 'file', 'given', 'context', 'job', 'name', 'keyword', 'say', 'terms', 'told')),  -- 種類
  subject TEXT CONSTRAINT subject_length CHECK (subject IS NULL OR (subject = trim(subject) AND length(subject) BETWEEN 1 AND 40)),            -- 對象，例：天空
  aspect TEXT CONSTRAINT aspect_length CHECK (aspect IS NULL OR (aspect = trim(aspect) AND length(aspect) BETWEEN 1 AND 40)),                -- 面向，例：顏色
  content TEXT CONSTRAINT content_length CHECK (content IS NULL OR (content = trim(content) AND (type = 'terms' OR length(content) BETWEEN 1 AND 1000))),  -- 內容；name 是叫法、keyword 是關鍵詞、say 是一句說法、terms 是切好的詞（空白隔開，可以是空的）
  reason TEXT CONSTRAINT reason_length CHECK (reason IS NULL OR length(reason) <= 500),       -- 知識：為什麼；job：沒寫進去的項目和原因；terms：切的時候用的知識庫詞表的指紋（詞表變了就要重切）
  version INTEGER CONSTRAINT bad_version CHECK (version IS NULL OR version >= 1),           -- 知識的版本：內容、名稱、uses、file 任何一項改動就加 1；given 記的是給出去的那一版；terms 記的是從哪一版算出來的
  item_id INTEGER REFERENCES knowledge(id) ON DELETE CASCADE,        -- uses、file、given 屬於哪一條知識；told 是哪一列 job
  target_id INTEGER REFERENCES knowledge(id),                        -- uses 用到哪一條；還被用到的知識刪不掉
  path TEXT CONSTRAINT path_length CHECK (path IS NULL OR length(path) BETWEEN 1 AND 4096), -- file 綁的檔案（正規化後的絕對路徑）
  session_key TEXT,                                                  -- given、context、told 是哪段對話：session_id，子代理再加 /agent_id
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
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL)),
  CONSTRAINT name_shape CHECK (type != 'name' OR (subject IS NOT NULL AND content IS NOT NULL AND length(content) <= 40
    AND aspect IS NULL AND reason IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL AND turn_key IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL)),
  CONSTRAINT cue_shape CHECK (type NOT IN ('keyword', 'say') OR (item_id IS NOT NULL AND content IS NOT NULL AND length(content) <= 200
    AND subject IS NULL AND aspect IS NULL AND reason IS NULL AND version IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL AND turn_key IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL)),
  CONSTRAINT terms_shape CHECK (type != 'terms' OR (item_id IS NOT NULL AND content IS NOT NULL AND version IS NOT NULL AND reason IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL AND turn_key IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL)),
  CONSTRAINT told_shape CHECK (type != 'told' OR (item_id IS NOT NULL AND session_key IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND target_id IS NULL AND path IS NULL AND turn_key IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL))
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
CREATE INDEX IF NOT EXISTS knowledge_item ON knowledge (item_id) WHERE type IN ('uses', 'file', 'given', 'keyword', 'say', 'terms', 'told');
-- 一個東西的同一個叫法只有一列；一條知識的同一個關鍵詞、同一句說法只有一列；切好的詞一條知識只有一列
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_alias ON knowledge (subject COLLATE NOCASE, content COLLATE NOCASE) WHERE type = 'name';
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_cue ON knowledge (item_id, type, content) WHERE type IN ('keyword', 'say');
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_terms ON knowledge (item_id) WHERE type = 'terms';
-- 沒寫進知識庫的一輪，同一段對話只告訴一次
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_told ON knowledge (item_id, session_key) WHERE type = 'told';
