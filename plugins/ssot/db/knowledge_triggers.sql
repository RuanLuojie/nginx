-- knowledge 表的觸發器（要在 vw_knowledge 之後建：有幾個要查它）：寫進去之前擋下不該發生的事

-- 掛在一版上的（uses、file、keyword、say、terms）要掛在知識的一版上；第二版起、刪除、給過、用到的，要指向一條知識（它第一版那一列）
CREATE TRIGGER IF NOT EXISTS knowledge_points_to_item BEFORE INSERT ON knowledge
WHEN (NEW.type IN ('uses', 'file', 'keyword', 'say', 'terms')
      AND coalesce((SELECT type FROM knowledge WHERE id = NEW.item_id), '') NOT IN ('fact', 'decision', 'preference'))
  OR (NEW.type IN ('fact', 'decision', 'preference', 'removed', 'given') AND NEW.item_id IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM knowledge WHERE id = NEW.item_id AND type IN ('fact', 'decision', 'preference') AND item_id IS NULL))
  OR (NEW.type = 'uses' AND NOT EXISTS (SELECT 1 FROM knowledge WHERE id = NEW.target_id AND type IN ('fact', 'decision', 'preference') AND item_id IS NULL))
BEGIN SELECT RAISE(ABORT, 'not_knowledge'); END;

-- 新的一版、刪除，要接在現在那一版後面（第幾版是現在的加 1），刪掉的不能再寫：看過的版本不是現在的（別的對話先改了）就擋
CREATE TRIGGER IF NOT EXISTS knowledge_next_version BEFORE INSERT ON knowledge
WHEN NEW.type IN ('fact', 'decision', 'preference', 'removed') AND NEW.item_id IS NOT NULL
  AND coalesce((SELECT type || ':' || version FROM knowledge WHERE type IN ('fact', 'decision', 'preference', 'removed') AND coalesce(item_id, id) = NEW.item_id
                ORDER BY version DESC LIMIT 1), '') NOT IN ('fact:' || (NEW.version - 1), 'decision:' || (NEW.version - 1), 'preference:' || (NEW.version - 1))
BEGIN SELECT RAISE(ABORT, 'version'); END;

-- 同一個專案裡，現在的知識名稱、面向不能重複（名稱照 NFKC 正規化後寫入，英文不分大小寫）；改寫同一條不算
CREATE TRIGGER IF NOT EXISTS knowledge_same_name BEFORE INSERT ON knowledge
WHEN NEW.type IN ('fact', 'decision', 'preference')
  AND EXISTS (SELECT 1 FROM vw_knowledge v WHERE v.type IN ('fact', 'decision', 'preference') AND v.subject = NEW.subject COLLATE NOCASE
              AND v.aspect = NEW.aspect COLLATE NOCASE AND v.id != coalesce(NEW.item_id, 0))
BEGIN SELECT RAISE(ABORT, 'UNIQUE constraint failed: knowledge.subject, knowledge.aspect'); END;

-- 還被別條現在那一版用到的，不能刪
CREATE TRIGGER IF NOT EXISTS knowledge_still_used BEFORE INSERT ON knowledge
WHEN NEW.type = 'removed' AND EXISTS (SELECT 1 FROM vw_knowledge v WHERE v.type = 'uses' AND v.target_id = NEW.item_id)
BEGIN SELECT RAISE(ABORT, 'still_used'); END;

-- uses 不能繞成環：用到自己，或被用到的那一條（往下追）已經用到這一條，就擋
CREATE TRIGGER IF NOT EXISTS knowledge_no_cycle BEFORE INSERT ON knowledge
WHEN NEW.type = 'uses' AND (NEW.target_id = (SELECT coalesce(item_id, id) FROM knowledge WHERE id = NEW.item_id)
  OR EXISTS (SELECT 1 FROM vw_knowledge v, json_each(v.reach) r WHERE v.id = NEW.target_id
             AND json_extract(r.value, '$.id') = (SELECT coalesce(item_id, id) FROM knowledge WHERE id = NEW.item_id)))
BEGIN SELECT RAISE(ABORT, 'uses_cycle'); END;

-- 同一段對話同時只跑一個整理：還沒結束、時限還沒過的整理，有一個就不能再開始
CREATE TRIGGER IF NOT EXISTS knowledge_busy BEFORE INSERT ON knowledge
WHEN NEW.type = 'start' AND EXISTS (SELECT 1 FROM knowledge s WHERE s.type = 'start' AND s.session_key = NEW.session_key
  AND NOT EXISTS (SELECT 1 FROM knowledge e WHERE e.type = 'end' AND e.session_key = s.session_key AND e.attempt = s.attempt)
  AND (SELECT max(w.deadline) FROM knowledge w WHERE w.type IN ('start', 'renew') AND w.session_key = s.session_key AND w.attempt = s.attempt) >= NEW.created_at)
BEGIN SELECT RAISE(ABORT, 'busy'); END;

-- 被接手的整理（同一段對話已經有比它新的一次）不能再延長、寫結果、結束：原本那支看到被擋就停下
CREATE TRIGGER IF NOT EXISTS knowledge_taken_over BEFORE INSERT ON knowledge
WHEN NEW.type IN ('renew', 'piece', 'end') AND NEW.attempt IS NOT NULL
  AND EXISTS (SELECT 1 FROM knowledge s WHERE s.type = 'start' AND s.session_key = NEW.session_key AND s.attempt > NEW.attempt)
BEGIN SELECT RAISE(ABORT, 'job_taken_over'); END;
