-- 第 6 版的結構，只給第 1～6 版的升級步驟用（db/upgrade.sql、db/upgrade-6.sql）；新的資料庫照 db/init.sql 建
-- 知識主題唯一的一支 view：每一列都在，加上算出來的欄；讀的人照 type 取自己要的
CREATE VIEW IF NOT EXISTS vw_knowledge AS
SELECT k.*,
  -- 這條用到的編號（JSON 清單，照編號排）
  (SELECT coalesce(json_group_array(u.target_id), '[]') FROM (SELECT target_id FROM knowledge WHERE type = 'uses' AND item_id = k.id ORDER BY target_id) u) AS uses_ids,
  -- 綁的檔案（JSON 清單）
  (SELECT coalesce(json_group_array(f.path), '[]') FROM (SELECT path FROM knowledge WHERE type = 'file' AND item_id = k.id ORDER BY path) f) AS paths,
  -- 往下追 uses 追得到的每一條和最少幾層（JSON 清單 [{"id", "depth"}]），追到底；不會成環由觸發器 knowledge_no_cycle 擋
  (SELECT coalesce(json_group_array(json_object('id', r.id, 'depth', r.depth)), '[]') FROM (
     WITH RECURSIVE reach(id, depth) AS (
       SELECT target_id, 1 FROM knowledge WHERE type = 'uses' AND item_id = k.id
       UNION SELECT u.target_id, reach.depth + 1 FROM reach JOIN knowledge u ON u.type = 'uses' AND u.item_id = reach.id)
     SELECT id, min(depth) AS depth FROM reach GROUP BY id ORDER BY depth, id) r) AS reach,
  -- 已經拿到目前這一版的對話（JSON 清單）：given 在那段對話最後一列 context 之後（用 id 比，不用時間），版本和現在一樣
  (SELECT coalesce(json_group_array(DISTINCT g.session_key), '[]') FROM knowledge g
     WHERE g.type = 'given' AND g.item_id = k.id AND g.version = k.version
       AND g.id > coalesce((SELECT max(c.id) FROM knowledge c WHERE c.type = 'context' AND c.session_key = g.session_key), 0)) AS given_keys,
  -- job 過了時限還沒有結果（一段對話同時只有一列沒有結果，別支寫下一次重搶）
  (k.type = 'job' AND k.outcome IS NULL AND k.deadline < CAST(strftime('%s', 'now') AS INTEGER) * 1000) AS stuck,
  -- job：這一塊寫成了沒有（完成或用了備援）；「整理到哪裡」就是寫成的那幾塊蓋到的列，沒寫成的留空，下次只整理空著的地方
  (k.type = 'job' AND k.outcome IN ('done', 'fallback') AND k.start_line IS NOT NULL) AS covered
FROM knowledge k;
