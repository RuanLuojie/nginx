CREATE OR REPLACE FUNCTION plan.plan_block() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    reasons text[] := '{}';
BEGIN
    IF NEW.type NOT IN ('plan', 'project') THEN
        reasons := array_append(reasons, 'type 只有 plan、project');
    END IF;
    IF NEW.project = '' THEN
        reasons := array_append(reasons, '要有專案名稱');
    END IF;
    IF NEW.type = 'project' AND coalesce(NEW.folder, '') = '' THEN
        reasons := array_append(reasons, '要有專案資料夾');
    END IF;
    IF NEW.type = 'plan' AND coalesce(NEW.feature, '') = '' THEN
        reasons := array_append(reasons, '要有功能名稱');
    END IF;
    IF NEW.type = 'plan' AND coalesce(NEW.item, '') = '' THEN
        reasons := array_append(reasons, '每一筆都要有項目名稱');
    END IF;
    IF NEW.type = 'plan' AND coalesce(NEW.content, '') = '' THEN
        reasons := array_append(reasons, format('「%s」要有內容', NEW.item));
    END IF;
    IF NEW.type = 'plan' AND EXISTS (SELECT FROM plan.plan p WHERE p.type = 'plan' AND p.id <> NEW.id
        AND (lower(p.project), lower(p.feature), lower(p.item)) = (lower(NEW.project), lower(NEW.feature), lower(NEW.item))) THEN
        reasons := array_append(reasons, format('「%s」：%s', NEW.item, obj_description('plan.plan_item'::regclass, 'pg_class')));
    END IF;
    IF NEW.type = 'project' AND EXISTS (SELECT FROM plan.plan p WHERE p.type = 'project' AND p.id <> NEW.id AND lower(p.project) = lower(NEW.project)) THEN
        reasons := array_append(reasons, format('「%s」：%s', NEW.project, obj_description('plan.plan_project'::regclass, 'pg_class')));
    END IF;
    IF cardinality(reasons) > 0 THEN
        RAISE EXCEPTION '%', array_to_string(reasons, E'\n');
    END IF;
    RETURN NEW;
END;
$$;
COMMENT ON FUNCTION plan.plan_block() IS '不能寫進去的擋下，一次講完每個原因';
