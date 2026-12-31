DROP VIEW IF EXISTS dbo.vw_talk, dbo.vw_plan;
CREATE VIEW dbo.vw_plan WITH (security_invoker = true) AS
SELECT
    p.id,
    p.type,
    p.project,
    p.feature,
    p.item,
    p.content,
    coalesce(p.folder, f.folder) AS folder,
    p.request,
    p.feature || ' ' || p.item || '：' || p.content AS body,
    '#' || p.id || '｜' || p.project || '｜' || p.feature || '｜' || p.item || '｜' || p.content || '｜' || coalesce(to_char(p.confirmed_at, 'YYYY-MM-DD HH24:MI'), '還沒定') || '｜' || to_char(p.updated_at, 'YYYY-MM-DD HH24:MI') AS line,
    s.purpose,
    s.settled,
    p.type = 'plan' AND p.vector IS NULL AS waiting,
    p.confirmed_at,
    p.created_at,
    p.updated_at
FROM dbo.plan p
LEFT JOIN dbo.plan f ON p.type = 'plan' AND f.type = 'project' AND lower(f.project) = lower(p.project)
CROSS JOIN LATERAL (
    SELECT max(n.content) FILTER (WHERE n.item = '目的') AS purpose, count(*) FILTER (WHERE n.confirmed_at IS NULL) = 0 AS settled
    FROM dbo.plan n WHERE n.type = 'plan' AND lower(n.project) = lower(p.project) AND lower(n.feature) = lower(p.feature)
) s;

COMMENT ON VIEW dbo.vw_plan IS 'PLAN：每一筆帶著它的專案資料夾、功能的目的、整個功能同意了沒';
COMMENT ON COLUMN dbo.vw_plan.body IS '拿去比的字：功能、項目名稱、內容';
COMMENT ON COLUMN dbo.vw_plan.line IS '給 Claude 看的一行：#編號｜專案｜功能｜項目名稱｜內容｜使用者什麼時候定的｜更新時間';
COMMENT ON COLUMN dbo.vw_plan.purpose IS '這一筆的功能的目的';
COMMENT ON COLUMN dbo.vw_plan.settled IS '這個功能的每一筆使用者都同意了';
COMMENT ON COLUMN dbo.vw_plan.waiting IS '還沒有向量，等程式算';

GRANT SELECT ON dbo.vw_plan TO wei_app;
