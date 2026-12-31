CREATE OR REPLACE FUNCTION dbo.plan_move(old jsonb) RETURNS TABLE (moved integer) LANGUAGE plpgsql AS $$
DECLARE
    reasons text[];
BEGIN
    SELECT array_agg(format('%s > %s：%s', f.feature ->> 'project', coalesce(nullif(btrim(f.feature ->> 'name'), ''), '第 ' || f.at || ' 個功能'), w.why) ORDER BY f.at)
    INTO reasons
    FROM jsonb_array_elements(old -> 'plans') WITH ORDINALITY f (feature, at)
    CROSS JOIN LATERAL (
        SELECT '沒有名稱' AS why WHERE coalesce(btrim(f.feature ->> 'name'), '') = ''
        UNION ALL
        SELECT '時間寫錯：' || t.at FROM unnest(ARRAY[f.feature ->> 'confirmed', f.feature ->> 'created', f.feature ->> 'updated']) t (at) WHERE t.at <> '' AND NOT pg_input_is_valid(t.at, 'timestamptz')
    ) w;
    IF reasons IS NOT NULL THEN
        RAISE EXCEPTION '%', array_to_string(reasons, E'\n');
    END IF;

    CREATE TEMP TABLE projects ON COMMIT DROP AS
    WITH paths AS (
        SELECT DISTINCT ON (lower(p.path)) p.path, regexp_split_to_array(p.path, '[\\/]') AS parts, p.at
        FROM jsonb_array_elements(old -> 'plans') WITH ORDINALITY f (feature, at)
        CROSS JOIN LATERAL (SELECT rtrim(btrim(f.feature ->> 'project'), '\/') AS path, f.at) p
        ORDER BY lower(p.path), p.at
    )
    SELECT p.path,
        CASE WHEN p.path IN ('', 'all') THEN '共用'
             WHEN row_number() OVER (PARTITION BY lower(p.parts[cardinality(p.parts)]) ORDER BY p.at) > 1 AND cardinality(p.parts) > 1
                 THEN p.parts[cardinality(p.parts) - 1] || '/' || p.parts[cardinality(p.parts)]
             ELSE p.parts[cardinality(p.parts)] END AS project
    FROM paths p;

    CREATE TEMP TABLE lines ON COMMIT DROP AS
    WITH RECURSIVE features AS (
        SELECT f.at AS feature_at, j.project, f.feature ->> 'name' AS feature, f.feature ->> 'purpose' AS purpose, f.feature -> 'lines' AS lines,
            nullif(f.feature ->> 'confirmed', '')::timestamptz AS confirmed_at,
            coalesce(nullif(f.feature ->> 'updated', ''), nullif(f.feature ->> 'created', ''))::timestamptz AS updated_at,
            coalesce(nullif(f.feature ->> 'created', ''), nullif(f.feature ->> 'updated', ''))::timestamptz AS created_at
        FROM jsonb_array_elements(old -> 'plans') WITH ORDINALITY f (feature, at)
        JOIN projects j ON lower(j.path) = lower(rtrim(btrim(f.feature ->> 'project'), '\/'))
    ), bare AS (
        SELECT f.feature_at, l.at, length(l.line) - length(ltrim(l.line, E' \t')) AS indent, btrim(ltrim(btrim(l.line, E' \t\r\n'), '-'), E' \t\r\n') AS line
        FROM features f
        CROSS JOIN LATERAL jsonb_array_elements_text(f.lines) WITH ORDINALITY l (line, at)
    ), parts AS (
        SELECT b.feature_at, b.at, coalesce(m.part[1], b.line) AS item, coalesce(m.part[2], '') AS content,
            (SELECT max(u.at) FROM bare u WHERE u.feature_at = b.feature_at AND u.at < b.at AND u.indent < b.indent) AS above
        FROM bare b
        LEFT JOIN LATERAL regexp_match(b.line, '^((?:（[^）]*）|「[^」]*」|『[^』]*』|《[^》]*》|[^：（「『《])+)：(.*)$') m (part) ON true
        WHERE b.line <> ''
    ), named AS (
        SELECT p.feature_at, p.at, p.item, p.content FROM parts p WHERE p.above IS NULL
        UNION ALL
        SELECT p.feature_at, p.at, n.item || '／' || p.item, p.content FROM parts p JOIN named n ON n.feature_at = p.feature_at AND n.at = p.above
    ), every AS (
        SELECT n.feature_at, n.at, n.item, n.content FROM named n
        UNION ALL
        SELECT f.feature_at, 0, '目的', f.purpose FROM features f
    )
    SELECT f.feature_at, e.at, f.project,
        btrim(regexp_replace(f.feature, '\s+', ' ', 'g')) AS feature,
        btrim(regexp_replace(e.item, '\s+', ' ', 'g')) AS item,
        coalesce(nullif(btrim(regexp_replace(e.content, '\s*\n\s*', ' ', 'g')), ''), btrim(regexp_replace(e.item, '\s+', ' ', 'g'))) AS content,
        f.confirmed_at, f.created_at, f.updated_at
    FROM features f
    JOIN every e ON e.feature_at = f.feature_at;

    INSERT INTO dbo.plan (type, project, folder)
    SELECT 'project', p.project, p.path FROM projects p WHERE p.project <> '共用' AND p.path ~ '[\\/]';

    INSERT INTO dbo.plan (type, project, feature, item, content, confirmed_at, created_at, updated_at)
    SELECT 'plan', min(l.project), (array_agg(l.feature ORDER BY l.feature_at, l.at))[1], (array_agg(l.item ORDER BY l.feature_at, l.at))[1],
        string_agg(l.content, '；' ORDER BY l.feature_at, l.at), CASE WHEN bool_and(l.confirmed_at IS NOT NULL) THEN max(l.confirmed_at) END, min(l.created_at), max(l.updated_at)
    FROM (SELECT DISTINCT ON (lower(l.project), lower(l.feature), lower(l.item), l.content) l.* FROM lines l ORDER BY lower(l.project), lower(l.feature), lower(l.item), l.content, l.feature_at, l.at) l
    GROUP BY lower(l.project), lower(l.feature), lower(l.item)
    ORDER BY min(l.feature_at), min(l.at);

    SELECT array_agg(format('%s > %s > %s', coalesce(l.project, s.project), coalesce(l.feature, s.feature), coalesce(l.item, s.item)) ORDER BY l.feature_at, l.at)
    INTO reasons
    FROM lines l
    FULL JOIN (SELECT p.* FROM dbo.plan p WHERE p.type = 'plan') s ON (lower(s.project), lower(s.feature), lower(s.item)) = (lower(l.project), lower(l.feature), lower(l.item))
    WHERE l.item IS NULL OR s.id IS NULL OR strpos(s.content, l.content) = 0 OR (l.confirmed_at IS NULL AND s.confirmed_at IS NOT NULL);
    IF reasons IS NOT NULL THEN
        RAISE EXCEPTION '%', array_to_string(reasons, E'\n');
    END IF;

    SELECT count(*) INTO moved FROM dbo.plan WHERE type = 'plan';
    RETURN NEXT;
END;
$$;
COMMENT ON FUNCTION dbo.plan_move(jsonb) IS '把 0.10.0 的 PLAN 搬進來：給它 data.json 的內容，每一筆都搬到、內容和同意都一樣才算，有一筆不對就全部不算、講是哪幾筆；交回搬了幾筆';
