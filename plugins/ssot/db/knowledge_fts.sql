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
