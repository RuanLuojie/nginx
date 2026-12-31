DROP VIEW IF EXISTS dbo.vw_rule;
CREATE VIEW dbo.vw_rule WITH (security_invoker = true) AS
SELECT
    r.id,
    r.type,
    r.name,
    r.mark,
    r.content,
    r.kind,
    r.look,
    r.wrong,
    r.than,
    r.action,
    r.moment,
    CASE WHEN r.type = 'check' THEN btrim(s.content, ' *；') END AS says,
    CASE WHEN r.wrong IN ('對不上那一句的寫法', '不在那幾格') THEN (
        SELECT array_agg('^' || w.shape || CASE WHEN w.flat LIKE '%/' THEN '.+' ELSE '' END || '$' ORDER BY w.id, w.at)
        FROM (
            SELECT l.id, q.at, dbo.rule_flat(q.part[1]) AS flat, (
                SELECT string_agg(regexp_replace(p.part[1], '([.*+?^$(){}|\[\]\\])', '\\\1', 'g')
                    || CASE WHEN p.part[2] IS NULL THEN ''
                            WHEN p.first < p.at THEN '\' || p.nth
                            ELSE '([^/\s(),]+)' END, '' ORDER BY p.at)
                FROM (
                    SELECT o.part, o.at, o.first, count(*) FILTER (WHERE o.part[2] IS NOT NULL AND o.first = o.at) OVER (ORDER BY o.first, o.at) AS nth
                    FROM (
                        SELECT m.part, m.at, min(m.at) OVER (PARTITION BY m.part[2]) AS first
                        FROM regexp_matches(dbo.rule_flat(q.part[1]), '([^<]*)(?:<([^>]+)>)?', 'g') WITH ORDINALITY m (part, at)
                        WHERE m.part[1] <> '' OR m.part[2] IS NOT NULL
                    ) o
                ) p
            ) AS shape
            FROM dbo.rule l
            CROSS JOIN LATERAL regexp_matches(CASE WHEN r.wrong = '不在那幾格' THEN split_part(l.content, '：', 1) ELSE l.content END, '`([^`]+)`', 'g') WITH ORDINALITY q (part, at)
            WHERE l.type = 'rule' AND l.name = r.name AND CASE
                WHEN r.wrong = '對不上那一句的寫法' THEN l.mark IN (r.mark, r.than)
                ELSE l.id > s.id AND l.content ~ '^ *[*-] ' AND NOT EXISTS (
                    SELECT FROM dbo.rule n
                    WHERE n.type = 'rule' AND n.name = r.name AND n.id > s.id AND n.id <= l.id AND n.content !~ '^；'
                        AND length(n.content) - length(ltrim(n.content)) <= length(o.content) - length(ltrim(o.content))
                ) END
        ) w
    ) END AS shapes,
    CASE WHEN r.type = 'rule' AND NOT EXISTS (SELECT FROM dbo.rule b WHERE b.type = 'rule' AND b.name = r.name AND b.id < r.id) THEN (
        SELECT string_agg(CASE WHEN h.at = 1 THEN '' WHEN h.bullet AND h.above THEN E'\n' ELSE E'\n\n' END || h.line, '' ORDER BY h.at)
        FROM (
            SELECT g.at, g.line, g.line ~ '^ *[*-] ' AS bullet, lag(g.line) OVER (ORDER BY g.at) ~ '^ *[*-] ' AS above
            FROM (
                SELECT e.at, string_agg(e.content, '' ORDER BY e.id) AS line
                FROM (SELECT l.id, l.content, count(*) FILTER (WHERE l.content !~ '^；') OVER (ORDER BY l.id) AS at FROM dbo.rule l WHERE l.type = 'rule' AND l.name = r.name) e
                GROUP BY e.at
            ) g
        ) h
    ) END AS body,
    r.created_at,
    r.updated_at
FROM dbo.rule r
LEFT JOIN dbo.rule s ON r.type = 'check' AND s.type = 'rule' AND s.name = r.name AND s.mark = r.mark
LEFT JOIN LATERAL (
    SELECT l.content FROM dbo.rule l WHERE l.type = 'rule' AND l.name = r.name AND l.id <= s.id AND l.content !~ '^；' ORDER BY l.id DESC LIMIT 1
) o ON true;

COMMENT ON VIEW dbo.vw_rule IS '規則：每一句、每一項檢查帶著它照的那一句、每一段回給 Claude 的字';
COMMENT ON COLUMN dbo.vw_rule.body IS '[rule] 第一句帶著整條規則的字，其他句是空的';
COMMENT ON COLUMN dbo.vw_rule.says IS '[check] 照著檢查的那一句';
COMMENT ON COLUMN dbo.vw_rule.shapes IS '[check] 那一句裡的寫法，換成拿來比的樣子';

GRANT SELECT ON dbo.vw_rule TO wei_app;
