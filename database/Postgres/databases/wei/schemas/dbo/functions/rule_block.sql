CREATE OR REPLACE FUNCTION dbo.rule_block() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    reasons text[] := '{}';
BEGIN
    IF TG_OP = 'UPDATE' THEN
        NEW.created_at := OLD.created_at;
        NEW.updated_at := now();
    END IF;
    IF NEW.type NOT IN ('rule', 'check', 'text') THEN
        reasons := array_append(reasons, 'type 只有 rule、check、text');
    END IF;
    IF NEW.name = '' THEN
        reasons := array_append(reasons, '要有名稱');
    END IF;
    IF NEW.type IN ('rule', 'text') AND coalesce(NEW.content, '') = '' THEN
        reasons := array_append(reasons, format('「%s」要有內容', NEW.name));
    END IF;
    IF NEW.type = 'rule' AND EXISTS (SELECT FROM dbo.rule r WHERE r.type = 'rule' AND r.id <> NEW.id AND (r.name, r.mark) = (NEW.name, NEW.mark)) THEN
        reasons := array_append(reasons, format('「%s」：%s', NEW.mark, obj_description('dbo.rule_mark'::regclass, 'pg_class')));
    END IF;
    IF NEW.type = 'text' AND EXISTS (SELECT FROM dbo.rule r WHERE r.type = 'text' AND r.id <> NEW.id AND r.name = NEW.name) THEN
        reasons := array_append(reasons, format('「%s」：%s', NEW.name, obj_description('dbo.rule_text'::regclass, 'pg_class')));
    END IF;
    IF NEW.type = 'check' AND NOT EXISTS (SELECT FROM dbo.rule r WHERE r.type = 'rule' AND r.name = NEW.name AND r.mark = NEW.mark) THEN
        reasons := array_append(reasons, format('「%s」沒有代號是 %s 的那一句', NEW.name, NEW.mark));
    END IF;
    IF NEW.type = 'check' AND NEW.wrong = '對不上那一句的寫法' AND NEW.than <> '' AND NOT EXISTS (SELECT FROM dbo.rule r WHERE r.type = 'rule' AND r.name = NEW.name AND r.mark = NEW.than) THEN
        reasons := array_append(reasons, format('「%s」沒有代號是 %s 的那一句', NEW.name, NEW.than));
    END IF;
    IF NEW.type = 'check' AND (coalesce(NEW.kind, '') = '' OR coalesce(NEW.look, '') = '') THEN
        reasons := array_append(reasons, format('「%s」的檢查要寫看哪一種東西、看它的什麼', NEW.name));
    END IF;
    IF NEW.type = 'check' AND coalesce(NEW.wrong, '') NOT IN ('是空的', '不是空的', '是', '不是', '大於', '對不上那一句的寫法', '不在那幾格') THEN
        reasons := array_append(reasons, '怎樣算不對只有：是空的、不是空的、是、不是、大於、對不上那一句的寫法、不在那幾格');
    END IF;
    IF NEW.type = 'check' AND coalesce(NEW.action, '') NOT IN ('擋', '交給它對') THEN
        reasons := array_append(reasons, '不對時只有：擋、交給它對');
    END IF;
    IF NEW.type = 'check' AND coalesce(NEW.moment, '') NOT IN ('每輪做完', '新開的', '直接寫檔', '當下') THEN
        reasons := array_append(reasons, '什麼時候比只有：每輪做完、新開的、直接寫檔、當下');
    END IF;
    IF cardinality(reasons) > 0 THEN
        RAISE EXCEPTION '%', array_to_string(reasons, E'\n');
    END IF;
    RETURN NEW;
END;
$$;
COMMENT ON FUNCTION dbo.rule_block() IS '不能寫進去的擋下，一次講完每個原因；改一筆時更新時間換成現在';
