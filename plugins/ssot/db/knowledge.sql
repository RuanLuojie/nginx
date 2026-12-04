-- 知識主題的表：只存發生過的事，一件事一列，寫了就不改；一件事現在怎麼樣（第幾版、屬於哪個專案、刪了沒、整理到哪裡）由 vw_knowledge 算
--   session：一段對話開了（資料夾）；context：對話重新開始（對話檔在哪）
--   fact、decision、preference：寫了一條知識的一版（哪段對話寫的）；removed：刪掉一條
--   uses、file、keyword、say：掛在某一版上（那一版用到哪一條、綁哪個檔、關鍵詞、說法）；terms：程式從某一版切好的詞（程式算的，不是發生過的事）
--   name：一個東西多了一個叫法；given：一段對話拿到了哪一條的第幾版
--   start、renew、piece、end：整理一段對話（開始、延長時限、整理完一塊、結束）
-- 欄位只擋空的和前後空白，不設字數上限；檔案路徑照作業系統本身的上限
CREATE TABLE IF NOT EXISTS knowledge (
  id INTEGER PRIMARY KEY AUTOINCREMENT,                              -- 固定編號，刪掉後不重用；一條知識的編號是它第一版那一列的編號
  type TEXT NOT NULL CONSTRAINT bad_type CHECK (type IN ('fact', 'decision', 'preference', 'removed', 'uses', 'file', 'keyword', 'say', 'terms', 'name', 'given',
    'session', 'context', 'start', 'renew', 'piece', 'end')),        -- 種類
  subject TEXT CONSTRAINT subject_filled CHECK (subject IS NULL OR (subject = trim(subject) AND length(subject) >= 1)),            -- [fact decision preference name] 對象，例：天空
  aspect TEXT CONSTRAINT aspect_filled CHECK (aspect IS NULL OR (aspect = trim(aspect) AND length(aspect) >= 1)),                -- [fact decision preference] 面向，例：顏色
  content TEXT CONSTRAINT content_filled CHECK (content IS NULL OR (content = trim(content) AND (type = 'terms' OR length(content) >= 1))),  -- [fact decision preference] 內容；[name] 叫法；[keyword] 關鍵詞；[say] 一句說法；[terms] 切好的一個詞（一個詞都切不出來的那一版存一列空的，表示切過了）
  reason TEXT,                                                       -- [fact decision preference] 為什麼；[piece] 沒寫進去的項目和原因；[terms] 切的時候用的詞表的指紋（詞表變了就要重切）
  version INTEGER CONSTRAINT bad_version CHECK (version IS NULL OR version >= 1),           -- [fact decision preference removed] 第幾版；[given] 拿到的那一版；[terms] 從第幾版切的
  item_id INTEGER REFERENCES knowledge(id) ON DELETE CASCADE,        -- [fact decision preference removed] 是哪一條（一條的第一列是空的：新寫的第 1 版，或從舊版搬來時那一條當時的版本）；[uses file keyword say terms] 掛在哪一版那一列；[given] 哪一條
  target_id INTEGER REFERENCES knowledge(id),                        -- [uses] 用到哪一條
  path TEXT CONSTRAINT path_filled CHECK (path IS NULL OR length(path) >= 1), -- [file] 綁的檔案；[session] 資料夾；[context start piece] 對話檔（都是正規化後的絕對路徑）
  session_key TEXT,                                                  -- 哪段對話：session_id；[given context] 的子代理再加 /agent_id；[fact decision preference removed name] 寫它的那段對話（舊版寫的是空的）
  start_line INTEGER CONSTRAINT bad_start CHECK (start_line IS NULL OR start_line >= 0),    -- [start piece] 從對話檔的第幾列開始（從 0 算，含這一列）
  end_line INTEGER,                                                  -- [start piece] 到對話檔的第幾列（不含這一列）
  prompt_id TEXT,                                                    -- [piece] 從舊版搬來的整理：舊版整理完的那一輪的編號（promptId）
  attempt INTEGER CONSTRAINT bad_attempt CHECK (attempt IS NULL OR attempt >= 1),           -- [start renew piece end] 這段對話的第幾次整理
  deadline INTEGER,                                                  -- [start renew] 時限（毫秒）
  outcome TEXT CONSTRAINT bad_outcome CHECK (outcome IS NULL OR outcome IN ('done', 'refused', 'fallback', 'failed')),  -- [piece] 完成、被擋、用了備援、失敗
  created_at INTEGER NOT NULL,                                       -- 毫秒
  updated_at INTEGER NOT NULL,                                       -- 毫秒；寫了就不改，和 created_at 一樣
  CONSTRAINT item_shape CHECK (type NOT IN ('fact', 'decision', 'preference') OR (subject IS NOT NULL AND aspect IS NOT NULL AND content IS NOT NULL AND version IS NOT NULL
    AND target_id IS NULL AND path IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT decision_reason CHECK (type != 'decision' OR length(trim(coalesce(reason, ''))) > 0),
  CONSTRAINT removed_shape CHECK (type != 'removed' OR (item_id IS NOT NULL AND version >= 2
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND target_id IS NULL AND path IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT uses_shape CHECK (type != 'uses' OR (item_id IS NOT NULL AND target_id IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND path IS NULL AND session_key IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT file_shape CHECK (type != 'file' OR (item_id IS NOT NULL AND path IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND target_id IS NULL AND session_key IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT cue_shape CHECK (type NOT IN ('keyword', 'say') OR (item_id IS NOT NULL AND content IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND reason IS NULL AND version IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT terms_shape CHECK (type != 'terms' OR (item_id IS NOT NULL AND content IS NOT NULL AND version IS NOT NULL AND reason IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND target_id IS NULL AND path IS NULL AND session_key IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT name_shape CHECK (type != 'name' OR (subject IS NOT NULL AND content IS NOT NULL
    AND aspect IS NULL AND reason IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND path IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT given_shape CHECK (type != 'given' OR (item_id IS NOT NULL AND session_key IS NOT NULL AND version IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND target_id IS NULL AND path IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT session_shape CHECK (type != 'session' OR (session_key IS NOT NULL AND path IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT context_shape CHECK (type != 'context' OR (session_key IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT start_shape CHECK (type != 'start' OR (session_key IS NOT NULL AND path IS NOT NULL AND start_line IS NOT NULL AND end_line > start_line AND attempt IS NOT NULL AND deadline IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT renew_shape CHECK (type != 'renew' OR (session_key IS NOT NULL AND attempt IS NOT NULL AND deadline IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND path IS NULL AND start_line IS NULL AND end_line IS NULL AND outcome IS NULL AND prompt_id IS NULL)),
  CONSTRAINT piece_shape CHECK (type != 'piece' OR (session_key IS NOT NULL AND outcome IS NOT NULL
    AND ((path IS NOT NULL AND start_line IS NOT NULL AND end_line > start_line AND (attempt IS NOT NULL OR prompt_id IS NOT NULL))
      OR (prompt_id IS NOT NULL AND path IS NULL AND start_line IS NULL AND end_line IS NULL AND attempt IS NULL AND outcome = 'done'))
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND deadline IS NULL)),
  CONSTRAINT end_shape CHECK (type != 'end' OR (session_key IS NOT NULL AND attempt IS NOT NULL
    AND subject IS NULL AND aspect IS NULL AND content IS NULL AND reason IS NULL AND version IS NULL AND item_id IS NULL AND target_id IS NULL AND path IS NULL AND start_line IS NULL AND end_line IS NULL AND deadline IS NULL AND outcome IS NULL AND prompt_id IS NULL))
);

-- 同一條、同一版只能有一列：兩段對話同時改同一條，後寫的那段寫不進去（第一版的編號本身就是那一條，不會重複）
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_version ON knowledge (item_id, version) WHERE type IN ('fact', 'decision', 'preference', 'removed') AND item_id IS NOT NULL;
-- 一段對話只記一次資料夾（第一次記的）
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_session ON knowledge (session_key) WHERE type = 'session';
-- 同一段對話的同一次整理只有一個開始、一個結束（SQL_Design：唯一限制放在「那件事、第幾次」上）
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_start ON knowledge (session_key, attempt) WHERE type = 'start';
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_end ON knowledge (session_key, attempt) WHERE type = 'end';
-- 一版用到的同一條、綁的同一個檔、同一個關鍵詞、同一句說法、切好的同一個詞都只有一列；同一段對話寫的同一個叫法只有一列
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_uses ON knowledge (item_id, target_id) WHERE type = 'uses';
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_file ON knowledge (item_id, path) WHERE type = 'file';
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_cue ON knowledge (item_id, type, content) WHERE type IN ('keyword', 'say');
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_words ON knowledge (item_id, content) WHERE type = 'terms';
CREATE UNIQUE INDEX IF NOT EXISTS knowledge_alias ON knowledge (subject COLLATE NOCASE, content COLLATE NOCASE, session_key) WHERE type = 'name';
CREATE INDEX IF NOT EXISTS knowledge_kind ON knowledge (type, item_id);
CREATE INDEX IF NOT EXISTS knowledge_path ON knowledge (path) WHERE type = 'file';
CREATE INDEX IF NOT EXISTS knowledge_trail ON knowledge (session_key, type);
CREATE INDEX IF NOT EXISTS knowledge_target ON knowledge (target_id) WHERE type = 'uses';
CREATE INDEX IF NOT EXISTS knowledge_item ON knowledge (item_id);
-- 照詞找知識：查一句話時，只看含有這句話裡那幾個詞的知識，不用把全部知識看一遍（知識變多，查一句的時間不跟著變長）
CREATE INDEX IF NOT EXISTS knowledge_word ON knowledge (content, item_id) WHERE type = 'terms';
