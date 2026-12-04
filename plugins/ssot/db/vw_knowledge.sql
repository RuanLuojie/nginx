-- 知識主題唯一的一支 view：從發生過的事算出現在的樣子；讀的人照 type 取自己要的
--   知識只給現在那一版（編號是那一條的編號，version 是第幾版），刪掉的不給；掛在它上面的（uses、file、keyword、say、terms）只給現在那一版的，item_id 換成那一條的編號
--   一條知識的專案：寫它現在那一版的那段對話的資料夾；舊版寫的（沒記是哪段對話）歸到第一段記下資料夾的對話的資料夾
--   只給這條連線的專案（ssot_project()，程式開連線時設好）的知識、叫法、給過的紀錄，別的專案的看不到；對話和整理的紀錄不分專案
CREATE VIEW IF NOT EXISTS vw_knowledge AS
WITH
  head AS (SELECT coalesce(item_id, id) AS item, max(version) AS top FROM knowledge WHERE type IN ('fact', 'decision', 'preference', 'removed') GROUP BY coalesce(item_id, id)),
  origin AS (SELECT path FROM knowledge WHERE type = 'session' ORDER BY id LIMIT 1),
  live AS (
    SELECT k.id AS row_id, h.item, k.type, k.subject, k.aspect, k.content, k.reason, k.version, k.session_key, k.created_at,
      coalesce((SELECT s.path FROM knowledge s WHERE s.type = 'session' AND s.session_key = k.session_key), (SELECT path FROM origin)) AS project
    FROM head h JOIN knowledge k ON coalesce(k.item_id, k.id) = h.item AND k.version = h.top AND k.type IN ('fact', 'decision', 'preference')),
  mine AS (SELECT * FROM live WHERE project = ssot_project()),
  now_rows AS (
    -- 知識：每條現在那一版
    SELECT m.item AS id, m.type, m.subject, m.aspect, m.content, m.reason, m.version, NULL AS item_id, NULL AS target_id, NULL AS path, m.session_key,
      NULL AS start_line, NULL AS end_line, NULL AS prompt_id, NULL AS attempt, NULL AS deadline, NULL AS outcome,
      (SELECT f.created_at FROM knowledge f WHERE f.id = m.item) AS created_at, m.created_at AS updated_at, m.row_id, m.project
    FROM mine m
    UNION ALL
    -- 掛在現在那一版上的
    SELECT c.id, c.type, c.subject, c.aspect, c.content, c.reason, c.version, m.item, c.target_id, c.path, c.session_key,
      NULL, NULL, NULL, NULL, NULL, NULL, c.created_at, c.updated_at, c.id, m.project
    FROM mine m JOIN knowledge c ON c.item_id = m.row_id AND c.type IN ('uses', 'file', 'keyword', 'say', 'terms')
    UNION ALL
    -- 給過的紀錄
    SELECT g.id, g.type, NULL, NULL, NULL, NULL, g.version, g.item_id, NULL, NULL, g.session_key,
      NULL, NULL, NULL, NULL, NULL, NULL, g.created_at, g.updated_at, g.id, m.project
    FROM mine m JOIN knowledge g ON g.item_id = m.item AND g.type = 'given'
    UNION ALL
    -- 東西的叫法：專案照寫它的那段對話算
    SELECT n.id, n.type, n.subject, NULL, n.content, NULL, NULL, NULL, NULL, NULL, n.session_key,
      NULL, NULL, NULL, NULL, NULL, NULL, n.created_at, n.updated_at, n.id, ssot_project()
    FROM knowledge n WHERE n.type = 'name'
      AND coalesce((SELECT s.path FROM knowledge s WHERE s.type = 'session' AND s.session_key = n.session_key), (SELECT path FROM origin)) = ssot_project()
    UNION ALL
    -- 對話和整理的紀錄
    SELECT o.id, o.type, NULL, NULL, NULL, o.reason, NULL, NULL, NULL, o.path, o.session_key,
      o.start_line, o.end_line, o.prompt_id, o.attempt, o.deadline, o.outcome, o.created_at, o.updated_at, o.id, NULL
    FROM knowledge o WHERE o.type IN ('session', 'context', 'start', 'renew', 'piece', 'end'))
SELECT r.*,
  -- 知識：這條用到的編號（JSON 清單，照編號排）
  CASE WHEN r.type IN ('fact', 'decision', 'preference') THEN
    (SELECT coalesce(json_group_array(u.target_id), '[]') FROM (SELECT target_id FROM knowledge WHERE type = 'uses' AND item_id = r.row_id ORDER BY target_id) u) END AS uses_ids,
  -- 知識：綁的檔案（JSON 清單）
  CASE WHEN r.type IN ('fact', 'decision', 'preference') THEN
    (SELECT coalesce(json_group_array(f.path), '[]') FROM (SELECT path FROM knowledge WHERE type = 'file' AND item_id = r.row_id ORDER BY path) f) END AS paths,
  -- 知識：往下追 uses 追得到的每一條和最少幾層（JSON 清單 [{"id", "depth"}]），追到底；只追現在那一版的 uses；不會成環由觸發器 knowledge_no_cycle 擋
  CASE WHEN r.type IN ('fact', 'decision', 'preference') THEN
    (SELECT coalesce(json_group_array(json_object('id', x.id, 'depth', x.depth)), '[]') FROM (
       WITH RECURSIVE reach(id, depth) AS (
         SELECT target_id, 1 FROM knowledge WHERE type = 'uses' AND item_id = r.row_id
         UNION SELECT u.target_id, reach.depth + 1 FROM reach JOIN live l ON l.item = reach.id JOIN knowledge u ON u.type = 'uses' AND u.item_id = l.row_id)
       SELECT id, min(depth) AS depth FROM reach GROUP BY id ORDER BY depth, id) x) END AS reach,
  -- 知識：已經拿到目前這一版的對話（JSON 清單）：given 在那段對話最後一列 context 之後（用編號比，不用時間），版本和現在一樣
  CASE WHEN r.type IN ('fact', 'decision', 'preference') THEN
    (SELECT coalesce(json_group_array(DISTINCT g.session_key), '[]') FROM knowledge g
       WHERE g.type = 'given' AND g.item_id = r.id AND g.version = r.version
         AND g.id > coalesce((SELECT max(c.id) FROM knowledge c WHERE c.type = 'context' AND c.session_key = g.session_key), 0)) END AS given_keys,
  -- start：這次整理的時限（開始和延長裡最晚的）
  CASE WHEN r.type = 'start' THEN
    (SELECT max(w.deadline) FROM knowledge w WHERE w.type IN ('start', 'renew') AND w.session_key = r.session_key AND w.attempt = r.attempt) END AS due,
  -- start：這次整理結束了沒有
  (r.type = 'start' AND EXISTS (SELECT 1 FROM knowledge e WHERE e.type = 'end' AND e.session_key = r.session_key AND e.attempt = r.attempt)) AS ended,
  -- start：還沒結束、過了時限（別支照常寫下一次的 start 接手）
  (r.type = 'start' AND NOT EXISTS (SELECT 1 FROM knowledge e WHERE e.type = 'end' AND e.session_key = r.session_key AND e.attempt = r.attempt)
    AND (SELECT max(w.deadline) FROM knowledge w WHERE w.type IN ('start', 'renew') AND w.session_key = r.session_key AND w.attempt = r.attempt) < CAST(strftime('%s', 'now') AS INTEGER) * 1000) AS stuck,
  -- piece：這一塊寫成了沒有（完成或用了備援）；「整理到哪裡」就是寫成的那幾塊蓋到的列，沒寫成的留空，下次只整理空著的地方
  (r.type = 'piece' AND r.outcome IN ('done', 'fallback') AND r.start_line IS NOT NULL) AS covered,
  -- piece：從舊版搬來、還沒對上對話檔列數的（同一段對話、同一輪還沒有一塊有列數的）
  (r.type = 'piece' AND r.prompt_id IS NOT NULL AND r.start_line IS NULL
    AND NOT EXISTS (SELECT 1 FROM knowledge p WHERE p.type = 'piece' AND p.session_key = r.session_key AND p.prompt_id = r.prompt_id AND p.start_line IS NOT NULL)) AS unplaced
FROM now_rows r;
