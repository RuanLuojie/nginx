CREATE OR REPLACE FUNCTION dbo.plan_pick(asked_project text, asked_features text[]) RETURNS TABLE (id integer, at bigint) LANGUAGE sql STABLE AS $$
SELECT p.id, f.at
FROM unnest(asked_features) WITH ORDINALITY f (feature, at)
JOIN dbo.plan p ON p.type = 'plan' AND lower(p.feature) = lower(btrim(f.feature))
WHERE lower(p.project) = lower(asked_project) OR (p.project = '共用' AND NOT EXISTS (
    SELECT FROM dbo.plan o WHERE o.type = 'plan' AND lower(o.project) = lower(asked_project) AND lower(o.feature) = lower(p.feature)))
$$;
COMMENT ON FUNCTION dbo.plan_pick(text, text[]) IS '照名稱拿幾個功能的每一筆：這個專案沒有的，從每個專案都要照做的（共用）拿；at 是第幾個名稱';
GRANT EXECUTE ON FUNCTION dbo.plan_pick(text, text[]) TO wei_app;
