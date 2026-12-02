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
