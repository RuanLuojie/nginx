CREATE OR REPLACE FUNCTION plan.plan_fill() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    NEW.project := btrim(regexp_replace(NEW.project, '\s+', ' ', 'g'));
    NEW.feature := btrim(regexp_replace(NEW.feature, '\s+', ' ', 'g'));
    NEW.item := btrim(regexp_replace(NEW.item, '\s+', ' ', 'g'));
    NEW.content := btrim(regexp_replace(NEW.content, '\s*\n\s*', ' ', 'g'));
    IF TG_OP = 'UPDATE' THEN
        NEW.created_at := OLD.created_at;
        IF (NEW.feature, NEW.item, NEW.content) IS DISTINCT FROM (OLD.feature, OLD.item, OLD.content) THEN
            NEW.vector := NULL;
            IF NEW.confirmed_at IS NOT DISTINCT FROM OLD.confirmed_at THEN
                NEW.confirmed_at := NULL;
            END IF;
            NEW.updated_at := now();
        ELSE
            NEW.vector := coalesce(NEW.vector, OLD.vector);
        END IF;
    END IF;
    RETURN NEW;
END;
$$;
COMMENT ON FUNCTION plan.plan_fill() IS '寫進一筆之前：字整理成一行；字改了，向量和同意時間清空，更新時間換成現在';
