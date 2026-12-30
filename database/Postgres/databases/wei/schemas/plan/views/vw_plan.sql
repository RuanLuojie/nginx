DROP VIEW IF EXISTS plan.vw_plan;
CREATE VIEW plan.vw_plan WITH (security_invoker = true) AS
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
    max(p.content) FILTER (WHERE p.item = '目的') OVER same AS purpose,
    count(*) FILTER (WHERE p.type = 'plan' AND p.confirmed_at IS NULL) OVER same = 0 AS settled,
    p.type = 'plan' AND p.vector IS NULL AS waiting,
    p.confirmed_at,
    p.created_at,
    p.updated_at
FROM plan.plan p
LEFT JOIN plan.plan f ON p.type = 'plan' AND f.type = 'project' AND lower(f.project) = lower(p.project)
WINDOW same AS (PARTITION BY p.type, lower(p.project), lower(p.feature));

COMMENT ON VIEW plan.vw_plan IS 'PLAN：每一筆帶著它的專案資料夾、功能的目的、整個功能同意了沒';
COMMENT ON COLUMN plan.vw_plan.body IS '拿去比的字：功能、項目名稱、內容';
COMMENT ON COLUMN plan.vw_plan.purpose IS '這一筆的功能的目的';
COMMENT ON COLUMN plan.vw_plan.settled IS '這個功能的每一筆使用者都同意了';
COMMENT ON COLUMN plan.vw_plan.waiting IS '還沒有向量，等程式算';

GRANT SELECT ON plan.vw_plan TO wei_app;
