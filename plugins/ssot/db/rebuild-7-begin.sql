-- 第 6 版升到第 7 版的第一段：搶寫入鎖、確認還沒升過，拿掉 view、觸發器、索引；舊表改名（接著 knowledge.sql 建新表）
PRAGMA foreign_keys=OFF;
-- 兩支程式同時開舊的資料庫時，只有先搶到寫入鎖的那支升級；後搶到的看到已經是第 7 版，被 CHECK 擋下、退回，不會再重建一次
BEGIN IMMEDIATE;
CREATE TEMP TABLE upgrade_guard (version INTEGER NOT NULL CONSTRAINT already_upgraded CHECK (version < 7));
INSERT INTO upgrade_guard SELECT user_version FROM pragma_user_version;
DROP TABLE upgrade_guard;
DROP VIEW IF EXISTS vw_knowledge;
DROP TRIGGER IF EXISTS knowledge_points_to_item;
DROP TRIGGER IF EXISTS knowledge_no_cycle;
DROP TRIGGER IF EXISTS knowledge_link_added;
DROP TRIGGER IF EXISTS knowledge_link_removed;
DROP INDEX IF EXISTS knowledge_name;
DROP INDEX IF EXISTS knowledge_uses;
DROP INDEX IF EXISTS knowledge_file;
DROP INDEX IF EXISTS knowledge_job;
DROP INDEX IF EXISTS knowledge_running;
DROP INDEX IF EXISTS knowledge_path;
DROP INDEX IF EXISTS knowledge_trail;
DROP INDEX IF EXISTS knowledge_target;
DROP INDEX IF EXISTS knowledge_item;
DROP INDEX IF EXISTS knowledge_alias;
DROP INDEX IF EXISTS knowledge_cue;
DROP INDEX IF EXISTS knowledge_words;
DROP INDEX IF EXISTS knowledge_word;
ALTER TABLE knowledge RENAME TO knowledge_old;
