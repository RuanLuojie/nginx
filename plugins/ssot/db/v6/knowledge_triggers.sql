-- 第 6 版的結構，只給第 1～6 版的升級步驟用（db/upgrade.sql、db/upgrade-6.sql）；新的資料庫照 db/init.sql 建
-- knowledge 表的觸發器（要在 vw_knowledge 之後建：防止 uses 繞成環要查它）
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
