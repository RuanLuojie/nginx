CREATE OR REPLACE FUNCTION dbo.talk_hits(facts jsonb, asked_action text, short boolean) RETURNS text LANGUAGE sql STABLE AS $$
WITH hits AS (
    SELECT f.at, f.fact, r.says, r.kind, r.look
    FROM jsonb_array_elements(coalesce(facts, '[]')) WITH ORDINALITY f (fact, at)
    JOIN dbo.vw_rule r ON r.type = 'check' AND (r.kind, r.look, r.mark) = (f.fact ->> 'kind', f.fact ->> 'look', f.fact ->> 'mark')
    WHERE r.action = asked_action
), lines AS (
    SELECT min(h.at) AS at, h.says, concat_ws('　', nullif(h.fact ->> 'file', ''), CASE WHEN h.fact ->> 'name' <> h.fact ->> 'file' THEN h.fact ->> 'name' END,
        h.look || CASE WHEN h.fact ->> 'value' <> '' THEN '：' || (h.fact ->> 'value') ELSE '' END) AS line
    FROM hits h WHERE NOT short
    GROUP BY 2, 3
    UNION ALL
    SELECT min(n.at), n.says, n.kind || CASE WHEN n.look = '哪一支' THEN '' ELSE '的' || n.look END || '：' || string_agg(n.name, '、' ORDER BY n.at) FILTER (WHERE n.nth <= 5)
        || CASE WHEN count(*) > 5 THEN format('，還有 %s 個', count(*) - 5) ELSE '' END
    FROM (SELECT h.*, h.fact ->> 'name' AS name, row_number() OVER (PARTITION BY h.says, h.kind, h.look ORDER BY h.at) AS nth FROM hits h WHERE short) n
    GROUP BY n.says, n.kind, n.look
)
SELECT string_agg(g.part, E'\n\n' ORDER BY g.at)
FROM (SELECT min(l.at) AS at, '規則：' || l.says || E'\n' || string_agg('- ' || l.line, E'\n' ORDER BY l.at) AS part FROM lines l GROUP BY l.says) g
$$;
COMMENT ON FUNCTION dbo.talk_hits(jsonb, text, boolean) IS '不合規則的那幾樣排成給 Claude 看的字：一句規則一段，底下一樣一行；short 是同一種的名字排在一行，最多 5 個';
GRANT EXECUTE ON FUNCTION dbo.talk_hits(jsonb, text, boolean) TO wei_app;
