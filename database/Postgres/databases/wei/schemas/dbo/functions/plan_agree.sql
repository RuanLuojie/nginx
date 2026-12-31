CREATE OR REPLACE FUNCTION dbo.plan_agree(asked_project text, asked_feature text) RETURNS void LANGUAGE sql AS $$
UPDATE dbo.plan SET confirmed_at = now()
WHERE type = 'plan' AND confirmed_at IS NULL AND lower(project) = lower(asked_project) AND lower(feature) = lower(asked_feature)
$$;
COMMENT ON FUNCTION dbo.plan_agree(text, text) IS '一個功能定了：還沒定的每一筆寫上同意時間';
GRANT EXECUTE ON FUNCTION dbo.plan_agree(text, text) TO wei_app;
