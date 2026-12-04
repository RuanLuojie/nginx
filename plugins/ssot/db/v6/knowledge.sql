-- 第 6 版的結構，只給第 1～6 版的升級步驟用（db/upgrade.sql、db/upgrade-6.sql）；新的資料庫照 db/init.sql 建
-- 知識主題的表：一件事一列（fact、decision、preference），加上知識之間的連結（uses）、知識和檔案的綁定（file）、自動給過的紀錄（given、context）、整理紀錄（job：一段對話整理一次）、
-- 找知識用的：東西的叫法（name）、一條知識的關鍵詞和使用者可能的說法（keyword、say）、程式切好的詞（terms，由程式從內容、關鍵詞、說法算出來，不是背景 AI 寫的）
-- 欄位只擋空的和前後空白，不設字數上限；檔案路徑照作業系統本身的上限
CREATE TABLE IF NOT EXISTS knowledge (
  id INTEGER PRIMARY KEY AUTOINCREMENT,                              -- 固定編號：改寫、改名都不變，刪掉後不重用
  type TEXT NOT NULL CONSTRAINT bad_type CHECK (type IN ('fact', 'decision', 'preference', 'uses', 'file', 'given', 'context', 'job', 'name', 'keyword', 'say', 'terms')),  -- 種類
  subject TEXT CONSTRAINT subject_filled CHECK (subject IS NULL OR (subject = trim(subject) AND length(subject) >= 1)),            -- 對象，例：天空
  aspect TEXT CONSTRAINT aspect_filled CHECK (aspect IS NULL OR (aspect = trim(aspect) AND length(aspect) >= 1)),                -- 面向，例：顏色
  content TEXT CONSTRAINT content_filled CHECK (content IS NULL OR (content = trim(content) AND (type = 'terms' OR length(content) >= 1))),  -- 內容；name 是叫法、keyword 是關鍵詞、say 是一句說法、terms 是切好的一個詞（一個詞一列；一個詞都切不出來的知識存一列空的，表示切過了）
  reason TEXT,                                                       -- 知識：為什麼；job：沒寫進去的項目和原因；terms：切的時候用的知識庫詞表的指紋（詞表變了就要重切）
  version INTEGER CONSTRAINT bad_version CHECK (version IS NULL OR version >= 1),           -- 知識的版本：內容、名稱、uses、file 任何一項改動就加 1；given 記的是給出去的那一版；terms 記的是從哪一版算出來的
  item_id INTEGER REFERENCES knowledge(id) ON DELETE CASCADE,        -- uses、file、given、keyword、say、terms 屬於哪一條知識
  target_id INTEGER REFERENCES knowledge(id),                        -- uses 用到哪一條；還被用到的知識刪不掉
  path TEXT CONSTRAINT path_filled CHECK (path IS NULL OR length(path) >= 1), -- file 綁的檔案（正規化後的絕對路徑）；context、job 是那段對話的對話檔
  session_key TEXT,                                                  -- given、context、job 是哪段對話：session_id，given、context 的子代理再加 /agent_id
  start_line INTEGER CONSTRAINT bad_start CHECK (start_line IS NULL OR start_line >= 0),    -- job 從對話檔的第幾列開始整理（從 0 算，含這一列）
  end_line INTEGER,                                                  -- job 整理到對話檔的第幾列（不含這一列）
  prompt_id TEXT,                                                    -- 從舊版搬來、還沒對上對話檔列數的 job：舊版整理完的那一輪的編號（promptId）；第一次整理那段對話時換成列數
  attempt INTEGER CONSTRAINT bad_attempt CHECK (attempt IS NULL OR attempt >= 1),           -- job 第幾次
  deadline INTEGER,                                                  -- job 的時限（毫秒）
  outcome TEXT CONSTRAINT bad_outcome CHECK (outcome IS NULL OR outcome IN ('done', 'refused', 'fallback', 'failed')),  -- job 的結果：完成、被擋、用了備援、失敗；還沒結束是 NULL
  created_at INTEGER NOT NULL,                                       -- 毫秒
  updated_at INTEGER NOT NULL,                                       -- 毫秒；寫了就不改的列和 created_at 一樣
  CONSTRAINT item_shape CHECK (type NOT IN ('fact', 'decision', 'preference') OR (subject IS NOT NULL AND aspect IS NOT NULL AND content IS NOT NULL AND version IS NOT NULL
    AND item_id IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT decision_reason CHECK (type != 'decision' OR length(trim(coalesce(reason, ''))) > 0),
  CONSTRAINT uses_shape CHECK (type != 'uses' OR (item_id IS NOT NULL AND target_id IS NOT NULL AND item_id != target_id
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND path IS NULL AND session_key IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT file_shape CHECK (type != 'file' OR (item_id IS NOT NULL AND path IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND target_id IS NULL AND session_key IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT given_shape CHECK (type != 'given' OR (item_id IS NOT NULL AND session_key IS NOT NULL AND version IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND target_id IS NULL AND path IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT context_shape CHECK (type != 'context' OR (session_key IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT job_shape CHECK (type != 'job' OR (session_key IS NOT NULL AND attempt IS NOT NULL AND deadline IS NOT NULL
    AND ((path IS NOT NULL AND start_line IS NOT NULL AND end_line > start_line AND prompt_id IS NULL)
      OR (prompt_id IS NOT NULL AND start_line IS NULL AND end_line IS NULL AND outcome = 'done'))
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL)),
  CONSTRAINT name_shape CHECK (type != 'name' OR (subject IS NOT NULL AND content IS NOT NULL
    AND aspect IS NULL AND reason IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT cue_shape CHECK (type NOT IN ('keyword', 'say') OR (item_id IS NOT NULL AND content IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND reason IS NULL AND version IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT terms_shape CHECK (type != 'terms' OR (item_id IS NOT NULL AND content IS NOT NULL AND version IS NOT NULL AND reason IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL))
);

-- 同一件事只能有一列：名稱照 NFKC 正規化後寫入，英文不分大小寫
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_name ON knowledge (subject COLLATE NOCASE, aspect COLLATE NOCASE) WHERE type IN ('fact', 'decision', 'preference');
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_uses ON knowledge (item_id, target_id) WHERE type = 'uses';
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_file ON knowledge (item_id, path) WHERE type = 'file';
-- 同一段的同一次只有一支搶得到（SQL_Design：唯一限制放在「那件事、第幾次」上）
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_job ON knowledge (session_key, start_line, attempt) WHERE type = 'job';
-- 同一段對話同時只跑一個整理：還沒有結果的整理紀錄，一段對話只能有一列
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_running ON knowledge (session_key) WHERE type = 'job' AND outcome IS NULL;
CREATE INDEX IF NOT EXISTS knowledge_path ON knowledge (path) WHERE type = 'file';
CREATE INDEX IF NOT EXISTS knowledge_trail ON knowledge (session_key, item_id) WHERE type IN ('given', 'context', 'job');
CREATE INDEX IF NOT EXISTS knowledge_target ON knowledge (target_id) WHERE type = 'uses';
CREATE INDEX IF NOT EXISTS knowledge_item ON knowledge (item_id) WHERE type IN ('uses', 'file', 'given', 'keyword', 'say', 'terms');
-- 一個東西的同一個叫法只有一列；一條知識的同一個關鍵詞、同一句說法只有一列；切好的詞一條知識的同一個詞只有一列
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_alias ON knowledge (subject COLLATE NOCASE, content COLLATE NOCASE) WHERE type = 'name';
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_cue ON knowledge (item_id, type, content) WHERE type IN ('keyword', 'say');
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_words ON knowledge (item_id, content) WHERE type = 'terms';
-- 照詞找知識：查一句話時，只看含有這句話裡那幾個詞的知識，不用把全部知識看一遍（知識變多，查一句的時間不跟著變長）
CREATE INDEX IF NOT EXISTS knowledge_word ON knowledge (content, item_id) WHERE type = 'terms';
