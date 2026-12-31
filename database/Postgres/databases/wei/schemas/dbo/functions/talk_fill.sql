CREATE OR REPLACE FUNCTION dbo.talk_fill() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    last dbo.talk;
    person_id bigint;
    round_id bigint;
    kept_id bigint;
    outside boolean;
    denials bigint;
    lefts text[];
    one record;
    doing text[];
    parts text[];
    room integer;
    lines text;
    names text;
    moment text;
    held text[];
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended('talk:' || NEW.session, 0));
    IF TG_OP = 'UPDATE' THEN
        NEW.created_at := OLD.created_at;
        NEW.updated_at := now();
        IF NEW.done IS NOT DISTINCT FROM OLD.done THEN
            RETURN NEW;
        END IF;
        NEW.told := NULL;
    END IF;

    SELECT t.* INTO last FROM dbo.talk t WHERE t.session = NEW.session AND t.type = 'said' ORDER BY t.id DESC LIMIT 1;
    SELECT max(t.id) FILTER (WHERE t.origin = 'user'), max(t.id) FILTER (WHERE t.origin = 'user' OR (t.origin = 'peer' AND t.begins)) INTO person_id, round_id
    FROM dbo.talk t WHERE t.session = NEW.session AND t.type = 'said';
    SELECT coalesce(max(t.id), 0) INTO kept_id FROM dbo.talk t WHERE t.session = NEW.session AND t.type = 'open' AND t.content IN ('compact', 'clear');
    outside := EXISTS (SELECT FROM dbo.talk t WHERE t.session = NEW.session AND t.type = 'said' AND t.id > coalesce(person_id, 0) AND (t.origin = 'peer' OR t.begins));
    IF NEW.type = 'said' THEN
        NEW.begins := NEW.turn = '' OR NEW.turn IS DISTINCT FROM last.turn;
        IF NEW.origin = 'user' AND NEW.begins AND NEW.turn <> '' THEN
            NEW.origin := NULL;
        END IF;
        IF TG_OP = 'INSERT' THEN
            NEW.item := concat_ws(E'\n', CASE WHEN last.item IS NOT NULL AND NOT EXISTS (SELECT FROM dbo.talk t WHERE t.session = NEW.session AND t.type = 'reply' AND t.id > last.id AND strpos(t.content, dbo.talk_bare(last.item)) > 0) THEN last.item END, nullif(NEW.item, ''));
            NEW.item := nullif(NEW.item, '');
        END IF;
    ELSE
        NEW.turn := coalesce(nullif(NEW.turn, ''), last.turn, '');
    END IF;

    IF TG_OP = 'INSERT' THEN
        SELECT array_agg((f.fact ->> 'project') || '｜' || (f.fact ->> 'kind') || '｜' || (f.fact ->> 'look') || '｜' || (f.fact ->> 'name')) INTO lefts
        FROM dbo.vw_talk v CROSS JOIN LATERAL jsonb_array_elements(v.facts) f (fact)
        WHERE v.type = 'talk' AND v.session = NEW.session;
        SELECT jsonb_agg(h.fact ORDER BY h.at, h.id) INTO NEW.facts
        FROM (
            SELECT DISTINCT ON (f.fact ->> 'project', f.fact ->> 'file', r.id, f.fact ->> 'name') f.at, r.id, r.action,
                (f.fact - 'touched' - 'fresh') || jsonb_build_object('mark', r.mark, 'action', r.action) AS fact
            FROM jsonb_array_elements(coalesce(NEW.facts, '[]') || CASE
                WHEN NEW.type = 'said' THEN jsonb_build_array(jsonb_build_object('kind', '這一輪', 'look', '使用者送出一句話', 'value', NEW.content))
                WHEN NEW.type = 'ask' THEN jsonb_build_array(jsonb_build_object('kind', '提問', 'look', '問使用者的話', 'value', '有'))
                WHEN NEW.type = 'failed' THEN jsonb_build_array(jsonb_build_object('kind', '這一輪', 'look', '第一次失敗', 'value', '是'))
                WHEN NEW.type = 'draft' THEN jsonb_build_array(jsonb_build_object('kind', '回覆', 'look', '交給使用者的字', 'value', NEW.content),
                    jsonb_build_object('kind', '回覆', 'look', '在問使用者', 'value', CASE WHEN NEW.content ~ '[？?][ *_）)]*\s*$' THEN '是' ELSE '' END))
                ELSE '[]' END) WITH ORDINALITY f (fact, at)
            JOIN dbo.vw_rule r ON r.type = 'check' AND (r.kind, r.look) = (f.fact ->> 'kind', f.fact ->> 'look')
            WHERE CASE r.wrong
                    WHEN '是空的' THEN f.fact ->> 'value' = ''
                    WHEN '不是空的' THEN f.fact ->> 'value' <> ''
                    WHEN '是' THEN f.fact ->> 'value' = r.than
                    WHEN '不是' THEN f.fact ->> 'value' <> r.than
                    WHEN '大於' THEN (f.fact ->> 'value')::integer > r.than::integer
                    ELSE NOT EXISTS (SELECT FROM unnest(r.shapes) s (shape) WHERE dbo.rule_flat(f.fact ->> 'value') ~* s.shape)
                END
                AND (r.moment IN ('當下', '直接寫檔')
                    OR ((f.fact ->> 'touched')::boolean AND (r.moment = '每輪做完' OR (f.fact ->> 'fresh')::boolean))
                    OR (r.action = '擋' AND (f.fact ->> 'project') || '｜' || r.kind || '｜' || r.look || '｜' || (f.fact ->> 'name') = ANY(lefts)))
            ORDER BY f.fact ->> 'project', f.fact ->> 'file', r.id, f.fact ->> 'name', f.at
        ) h
        WHERE h.action = '擋' OR NOT EXISTS (
            SELECT FROM dbo.talk t CROSS JOIN LATERAL jsonb_array_elements(t.facts) g (fact)
            WHERE t.session = NEW.session AND t.turn = NEW.turn AND (NEW.turn <> '' OR t.id > coalesce(round_id, 0)) AND NOT (t.type = 'said' AND NEW.type = 'said' AND NEW.begins)
                AND g.fact -> 'mark' = h.fact -> 'mark' AND g.fact -> 'kind' = h.fact -> 'kind' AND g.fact -> 'look' = h.fact -> 'look'
                AND g.fact ->> 'file' IS NOT DISTINCT FROM h.fact ->> 'file' AND g.fact ->> 'name' IS NOT DISTINCT FROM h.fact ->> 'name'
        );
        SELECT string_agg(DISTINCT '- ' || r.says, E'\n') INTO moment
        FROM jsonb_array_elements(NEW.facts) f (fact)
        JOIN dbo.vw_rule r ON r.type = 'check' AND (r.kind, r.look, r.mark) = (f.fact ->> 'kind', f.fact ->> 'look', f.fact ->> 'mark')
        WHERE r.moment = '當下';
        moment := dbo.rule_say('現在用得到的規則', jsonb_build_object('lines', moment)) WHERE moment IS NOT NULL;
    END IF;

    CASE
        WHEN NEW.type = 'open' THEN
            IF NEW.part = 0 THEN
                DELETE FROM dbo.talk t WHERE t.type NOT IN ('change', 'agree') AND NOT EXISTS (SELECT FROM dbo.talk n WHERE n.session = t.session AND n.created_at > now() - interval '30 days');
            END IF;
            parts := ARRAY[dbo.rule_say('開頭', jsonb_build_object('draft', NEW.places[1], 'roles', NEW.places[2]))];
            FOR one IN SELECT E'\n\n---\n\n' || r.body AS body FROM dbo.vw_rule r WHERE r.body IS NOT NULL ORDER BY r.id LOOP
                SELECT min(p.at) INTO room FROM unnest(parts) WITH ORDINALITY p (part, at) WHERE length(p.part) + length(one.body) <= 9000;
                IF room IS NULL THEN
                    parts := array_append(parts, dbo.rule_say('接著的規則') || one.body);
                ELSE
                    parts[room] := parts[room] || one.body;
                END IF;
            END LOOP;
            IF NEW.content <> 'said' OR NOT EXISTS (SELECT FROM dbo.talk t WHERE t.session = NEW.session AND t.type = 'open' AND (t.version, t.part) = (NEW.version, NEW.part)) THEN
                NEW.told := parts[NEW.part + 1];
            END IF;

        WHEN NEW.type = 'said' AND TG_OP = 'INSERT' AND NEW.content <> '' THEN
            SELECT string_agg(v.line, E'\n' ORDER BY k.score DESC, k.id) INTO lines
            FROM dbo.plan_rank(NEW.projects[1], NEW.content, NEW.vector, 3) k
            JOIN dbo.vw_plan v ON v.id = k.id
            WHERE NEW.projects[1] IS NOT NULL;
            NEW.told := dbo.rule_say('最像的幾筆', jsonb_build_object('lines', lines)) WHERE lines IS NOT NULL;
            SELECT dbo.talk_hits(t.facts, '交給它對', true) INTO lines FROM dbo.talk t WHERE t.session = NEW.session AND t.type = 'reply' AND t.id > coalesce(last.id, 0) ORDER BY t.id DESC LIMIT 1;
            NEW.told := concat_ws(E'\n\n', NEW.told, CASE WHEN lines IS NOT NULL THEN dbo.rule_say('程式看不出對不對', jsonb_build_object('lines', lines)) END);
            SELECT string_agg(v.missing, E'\n\n') INTO lines
            FROM dbo.vw_talk v
            WHERE v.type = 'feature' AND v.session = NEW.session AND v.missing IS NOT NULL AND EXISTS (
                SELECT FROM dbo.talk t JOIN dbo.talk r ON r.session = t.session AND r.type = 'reply' AND r.id > t.id
                WHERE t.session = NEW.session AND t.type IN ('save', 'edit', 'remove') AND t.done AND lower(t.projects[1]) = lower(v.project) AND lower(v.feature) = ANY(SELECT lower(f.feature) FROM unnest(t.features) f (feature)));
            NEW.told := concat_ws(E'\n\n', NEW.told, CASE WHEN lines IS NOT NULL THEN dbo.rule_say('改了還沒講', jsonb_build_object('lines', lines)) END);
            SELECT string_agg(DISTINCT w.line, E'\n') INTO lines
            FROM dbo.vw_talk v
            CROSS JOIN LATERAL jsonb_array_elements(v.facts) f (fact)
            CROSS JOIN LATERAL (SELECT format('沒照規則改好：%s 的%s（%s）', f.fact ->> 'name', f.fact ->> 'look', regexp_replace(f.fact ->> 'file', '^.*[\\/]', '')) AS line) w
            WHERE v.type = 'talk' AND v.session = NEW.session AND NOT EXISTS (SELECT FROM dbo.talk t WHERE t.session = NEW.session AND t.type = 'reply' AND strpos(t.content, dbo.talk_bare(w.line)) > 0);
            NEW.told := concat_ws(E'\n\n', NEW.told, CASE WHEN NEW.item IS NOT NULL THEN dbo.rule_say('告訴使用者', jsonb_build_object('lines', NEW.item)) END, CASE WHEN lines IS NOT NULL THEN dbo.rule_say('還沒改好', jsonb_build_object('lines', lines)) END,
                dbo.rule_say('先存稿', jsonb_build_object('draft', NEW.places[1])), moment);

        WHEN NEW.type = 'write' AND TG_OP = 'INSERT' AND last.id IS NOT NULL THEN
            FOR one IN SELECT j.project, j.place FROM unnest(NEW.projects, NEW.places) j (project, place) LOOP
                CONTINUE WHEN NEW.denied IS NOT NULL;
                SELECT t.features INTO doing FROM dbo.talk t
                WHERE t.session = NEW.session AND t.type IN ('search', 'save', 'edit', 'agree') AND t.done AND lower(t.projects[1]) = lower(one.project)
                    AND EXISTS (SELECT FROM dbo.vw_plan v JOIN unnest(t.features) f (feature) ON lower(f.feature) = lower(v.feature) WHERE v.type = 'plan' AND lower(v.project) = lower(one.project))
                ORDER BY t.id DESC LIMIT 1;
                SELECT string_agg(v.feature, '、'), string_agg(v.lines, E'\n\n') INTO names, lines FROM dbo.vw_talk v
                WHERE v.type = 'feature' AND v.session = NEW.session AND lower(v.project) = lower(one.project) AND NOT v.settled AND NOT v.answered AND lower(v.feature) = ANY(SELECT lower(d.feature) FROM unnest(doing) d (feature));
                IF names IS NOT NULL THEN
                    NEW.denied := dbo.rule_say('使用者還沒回', jsonb_build_object('name', names, 'project', one.place, 'lines', lines));
                    CONTINUE;
                END IF;
                SELECT string_agg(v.feature, '、') INTO names FROM dbo.vw_talk v
                WHERE v.type = 'feature' AND v.session = NEW.session AND lower(v.project) = lower(one.project) AND NOT v.settled AND lower(v.feature) = ANY(SELECT lower(d.feature) FROM unnest(doing) d (feature));
                IF names IS NOT NULL THEN
                    NEW.denied := dbo.rule_say('回了還沒記下', jsonb_build_object('name', names, 'project', one.place));
                    CONTINUE;
                END IF;
                IF NOT EXISTS (
                    SELECT FROM dbo.talk t WHERE t.session = NEW.session AND t.id > kept_id AND t.type IN ('search', 'save', 'edit') AND t.done AND lower(t.projects[1]) = lower(one.project)
                        AND EXISTS (SELECT FROM dbo.vw_plan v JOIN unnest(t.features) f (feature) ON lower(f.feature) = lower(v.feature) WHERE v.type = 'plan' AND lower(v.project) = lower(one.project)))
                THEN
                    IF NOT EXISTS (SELECT FROM dbo.talk t WHERE t.session = NEW.session AND t.id > kept_id AND t.type = 'search' AND t.done AND cardinality(t.features) = 0 AND lower(t.projects[1]) = lower(one.project)) THEN
                        NEW.denied := dbo.rule_say('先看 PLAN', jsonb_build_object('project', one.place));
                    ELSIF EXISTS (SELECT FROM dbo.vw_plan v WHERE v.type = 'plan' AND lower(v.project) = lower(one.project)) THEN
                        NEW.denied := dbo.rule_say('先看功能的內容', jsonb_build_object('project', one.place));
                    END IF;
                END IF;
            END LOOP;
            IF NEW.denied IS NULL THEN
                lines := dbo.talk_hits(NEW.facts, '擋', false);
                NEW.denied := dbo.rule_say('這個動作不照規則', jsonb_build_object('lines', lines)) WHERE lines IS NOT NULL;
            END IF;

        WHEN NEW.type = 'ask' THEN
            lines := dbo.talk_hits(NEW.facts, '交給它對', false);
            NEW.denied := dbo.rule_say('做之前先對一次', jsonb_build_object('lines', lines)) WHERE lines IS NOT NULL;

        WHEN NEW.type = 'failed' THEN
            NEW.told := moment;

        WHEN NEW.type = 'draft' THEN
            SELECT dbo.talk_hits(jsonb_agg(f.fact), '交給它對', true) INTO names FROM jsonb_array_elements(NEW.facts) f (fact) WHERE f.fact ->> 'kind' <> '回覆';
            lines := dbo.talk_hits(NEW.facts, '擋', false);
            NEW.told := concat_ws(E'\n\n', dbo.rule_say('自己撞', jsonb_build_object('material', NEW.places[1])),
                CASE WHEN lines IS NOT NULL THEN dbo.rule_say('寫的不照規則', jsonb_build_object('lines', lines)) END,
                CASE WHEN names IS NOT NULL THEN dbo.rule_say('程式看不出對不對', jsonb_build_object('lines', names)) END, moment);

        WHEN NEW.type = 'reply' THEN
            NEW.content := dbo.talk_bare(NEW.content);
            SELECT count(*) INTO denials FROM dbo.talk t WHERE t.session = NEW.session AND t.type = 'reply' AND t.denied IS NOT NULL AND t.turn = NEW.turn AND t.id > coalesce(round_id, 0);
            lines := dbo.talk_hits(NEW.facts, '擋', false);
            IF lines IS NOT NULL AND denials < (CASE WHEN EXISTS (
                SELECT FROM jsonb_array_elements(NEW.facts) f (fact) WHERE f.fact ->> 'action' = '擋'
                    AND ((f.fact ->> 'project') || '｜' || (f.fact ->> 'kind') || '｜' || (f.fact ->> 'look') || '｜' || (f.fact ->> 'name') = ANY(lefts)) IS NOT TRUE) THEN 5 ELSE 1 END)
            THEN
                names := dbo.talk_hits(NEW.facts, '交給它對', true);
                NEW.denied := concat_ws(E'\n\n', dbo.rule_say('寫的不照規則', jsonb_build_object('lines', lines)),
                    CASE WHEN names IS NOT NULL THEN dbo.rule_say('程式看不出對不對', jsonb_build_object('lines', names)) END, dbo.rule_say('改好之後'));
            END IF;

        WHEN NEW.type = 'agree' AND TG_OP = 'INSERT' THEN
            SELECT string_agg(v.feature, '、') INTO names
            FROM dbo.vw_plan v
            WHERE v.type = 'plan' AND v.item = '目的' AND NOT v.settled AND lower(v.project) = lower(NEW.projects[1]) AND lower(v.feature) = ANY(SELECT lower(f.feature) FROM unnest(NEW.features) f (feature))
                AND NOT EXISTS (SELECT FROM dbo.vw_talk k WHERE k.type = 'feature' AND k.session = NEW.session AND k.answered AND (k.project, k.feature) = (v.project, v.feature));
            NEW.denied := dbo.rule_say('還不能記成同意', jsonb_build_object('name', names)) WHERE names IS NOT NULL;

        WHEN NEW.type IN ('save', 'edit', 'remove') AND TG_OP = 'INSERT' THEN
            NEW.denied := CASE
                WHEN outside AND (EXISTS (SELECT FROM dbo.vw_plan v WHERE v.type = 'plan' AND v.settled AND lower(v.project) = lower(NEW.projects[1]) AND lower(v.feature) = lower(NEW.features[1]))
                    OR EXISTS (SELECT FROM dbo.talk t WHERE t.type = 'change' AND t.id > coalesce(person_id, 0) AND lower(t.projects[1]) = lower(NEW.projects[1]) AND lower(t.features[1]) = lower(NEW.features[1])))
                    THEN dbo.rule_say('不是使用者本人要改的', jsonb_build_object('name', NEW.features[1]))
                WHEN EXISTS (SELECT FROM dbo.talk t WHERE t.session = NEW.session AND t.type = 'write' AND t.done AND t.id > coalesce(round_id, 0) AND lower(NEW.projects[1]) = ANY(SELECT lower(j.project) FROM unnest(t.projects) j (project)))
                    THEN dbo.rule_say('動工了不改 PLAN')
                WHEN NOT EXISTS (SELECT FROM dbo.talk t WHERE t.session = NEW.session AND t.type = 'search' AND t.done AND t.id > kept_id AND cardinality(t.features) = 0 AND (lower(t.projects[1]) = lower(NEW.projects[1]) OR NEW.projects[1] = '共用'))
                    THEN dbo.rule_say('先看 PLAN', jsonb_build_object('project', NEW.places[1]))
            END;

        WHEN NEW.type = 'search' AND NEW.done AND cardinality(NEW.features) > 0 THEN
            IF NEW.inside IS NOT TRUE THEN
                SELECT array_agg(DISTINCT v.feature) INTO held
                FROM dbo.plan_pick(NEW.projects[1], NEW.features) k
                JOIN dbo.vw_plan v ON v.id = k.id
                JOIN LATERAL (
                    SELECT t.updated_at, t.given FROM dbo.talk t
                    WHERE t.session = NEW.session AND t.id > kept_id AND t.id <> NEW.id AND t.inside IS NOT TRUE AND t.done AND t.type IN ('search', 'save', 'edit')
                        AND EXISTS (SELECT FROM dbo.plan_pick(t.projects[1], t.features) o WHERE o.id = v.id)
                    ORDER BY t.id DESC LIMIT 1
                ) g ON true
                WHERE (g.given IS NULL OR v.feature <> ALL(g.given))
                    AND NOT EXISTS (SELECT FROM dbo.vw_plan n WHERE n.type = 'plan' AND n.project = v.project AND n.feature = v.feature AND n.updated_at > g.updated_at);
                IF held IS NOT NULL THEN
                    NEW.given := NEW.given || held;
                    SELECT string_agg(v.line, E'\n' ORDER BY k.at, v.id) INTO lines
                    FROM dbo.plan_pick(NEW.projects[1], NEW.features) k
                    JOIN dbo.vw_plan v ON v.id = k.id
                    WHERE v.feature <> ALL(held);
                    NEW.instead := concat_ws(E'\n\n', lines, dbo.rule_say('手上已經有', jsonb_build_object('name', array_to_string(held, '、'))));
                END IF;
            END IF;
            SELECT string_agg(v.feature, '、'), string_agg(v.lines, E'\n\n') INTO names, lines
            FROM dbo.vw_talk v
            WHERE v.type = 'feature' AND v.session = NEW.session AND lower(v.project) = lower(NEW.projects[1]) AND NOT v.settled AND NOT v.answered
                AND lower(v.feature) = ANY(SELECT lower(f.feature) FROM unnest(NEW.features) f (feature));
            NEW.told := dbo.rule_say('還沒定，先不做', jsonb_build_object('name', names, 'lines', lines)) WHERE names IS NOT NULL;

        WHEN NEW.type IN ('save', 'edit', 'remove') AND NEW.done THEN
            FOR one IN SELECT v.* FROM dbo.vw_talk v WHERE v.type = 'feature' AND v.session = NEW.session AND lower(v.project) = lower(NEW.projects[1]) AND v.settled IS NOT TRUE
                AND lower(v.feature) = ANY(SELECT lower(f.feature) FROM unnest(NEW.features) f (feature)) LOOP
                IF one.lines IS NULL THEN
                    PERFORM dbo.plan_agree(one.project, one.feature);
                ELSE
                    NEW.told := concat_ws(E'\n\n', NEW.told, dbo.rule_say(CASE WHEN one.settled IS NULL THEN '拿掉了' WHEN one.answered THEN '看過也回過' ELSE '還沒定，先不做' END,
                        jsonb_build_object('name', one.feature, 'lines', one.lines)));
                END IF;
            END LOOP;

        WHEN NEW.type = 'agree' AND NEW.done AND NEW.denied IS NULL THEN
            SELECT string_agg(v.feature, '、' ORDER BY v.id) INTO names FROM dbo.vw_plan v
            WHERE v.type = 'plan' AND v.item = '目的' AND lower(v.project) = lower(NEW.projects[1]) AND lower(v.feature) = ANY(SELECT lower(f.feature) FROM unnest(NEW.features) f (feature));
            PERFORM dbo.plan_agree(NEW.projects[1], f.feature) FROM unnest(NEW.features) f (feature);
            NEW.told := dbo.rule_say('定了', jsonb_build_object('name', names)) WHERE names IS NOT NULL;
        ELSE
            NULL;
    END CASE;

    IF TG_OP = 'INSERT' AND NEW.inside IS NOT TRUE AND (NEW.type IN ('search', 'save', 'edit', 'remove', 'write', 'ask', 'failed', 'draft') OR (NEW.type = 'reply' AND NEW.denied IS NOT NULL)) THEN
        SELECT string_agg(v.feature, '、'), array_agg(v.project || ' > ' || v.feature) INTO names, NEW.given
        FROM dbo.vw_talk v
        WHERE v.type = 'feature' AND v.session = NEW.session AND NOT v.settled AND v.answered AND NOT EXISTS (
            SELECT FROM dbo.talk t WHERE t.session = NEW.session AND t.id > coalesce(v.shown_id, 0) AND v.project || ' > ' || v.feature = ANY(t.given));
        IF names IS NOT NULL THEN
            NEW.told := concat_ws(E'\n\n', dbo.rule_say('他回了', jsonb_build_object('name', names)), NEW.told);
        END IF;
    END IF;
    NEW.told := nullif(btrim(NEW.told, E'\n'), '');
    RETURN NEW;
END;
$$;
COMMENT ON FUNCTION dbo.talk_fill() IS '對話裡發生一件事：認出是哪一輪、拿規則比過，照 PLAN 定了沒、使用者看過沒、回過沒，判斷擋不擋、回 Claude 什麼';
