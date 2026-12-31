CREATE OR REPLACE FUNCTION dbo.plan_reopen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.confirmed_at IS NOT NULL AND (TG_OP = 'DELETE' OR (NEW.confirmed_at IS NULL AND (NEW.feature, NEW.item, NEW.content) IS DISTINCT FROM (OLD.feature, OLD.item, OLD.content))) THEN
        INSERT INTO dbo.talk (type, projects, features, item, content, plan_id, confirmed_at)
        VALUES ('change', ARRAY[OLD.project], ARRAY[OLD.feature], OLD.item, OLD.content, OLD.id, OLD.confirmed_at);
        IF TG_OP = 'DELETE' THEN
            UPDATE dbo.plan SET confirmed_at = NULL, updated_at = now()
            WHERE type = 'plan' AND item = '目的' AND lower(project) = lower(OLD.project) AND lower(feature) = lower(OLD.feature);
        END IF;
    END IF;
    RETURN NULL;
END;
$$;
COMMENT ON FUNCTION dbo.plan_reopen() IS '定過的一筆改了字、拿掉之後：記下原本的樣子；拿掉的，那個功能的目的清掉同意時間，要使用者重新同意';
