DROP VIEW IF EXISTS dbo.vw_talk;
CREATE VIEW dbo.vw_talk WITH (security_invoker = true) AS
SELECT
    'talk' AS type,
    s.session,
    NULL::text AS call,
    u.id,
    NULL::text AS project,
    NULL::text AS feature,
    NULL::text AS purpose,
    NULL::boolean AS settled,
    NULL::text AS lines,
    NULL::text AS missing,
    NULL::bigint AS shown_id,
    NULL::boolean AS answered,
    NULL::text AS denied,
    NULL::text AS told,
    NULL::text AS instead,
    u.turn,
    u.transcript_from,
    (SELECT jsonb_agg(f.fact) FROM jsonb_array_elements(r.facts) f (fact) WHERE f.fact ->> 'action' = '擋') AS facts,
    dbo.rule_say('撞的材料', jsonb_build_object('reply', d.content, 'prompt', p.content, 'roles', d.places[2],
        'plans', coalesce((SELECT string_agg(DISTINCT '- ' || v.feature || '：' || v.purpose, E'\n') FROM dbo.talk t CROSS JOIN LATERAL dbo.plan_pick(t.projects[1], t.features) k JOIN dbo.vw_plan v ON v.id = k.id
            WHERE t.session = s.session AND t.type IN ('search', 'save', 'edit', 'agree') AND t.done), '（這段對話還沒拿過、存過功能；目的從使用者打的每一句找）'),
        'sentences', (SELECT string_agg(t.content, E'\n\n---\n\n' ORDER BY t.id) FROM dbo.talk t WHERE t.session = s.session AND t.type = 'said' AND t.content <> '' AND t.origin IS DISTINCT FROM 'system'),
        'files', coalesce((SELECT string_agg(DISTINCT '- ' || t.item, E'\n') FROM dbo.talk t WHERE t.session = s.session AND t.type = 'write' AND t.done AND t.item IS NOT NULL AND t.id > p.id), '（沒有）'),
        'rules', (SELECT string_agg('- ' || left(r.content, strpos(r.content, E'\n') - 1), E'\n' ORDER BY r.id) FROM (SELECT b.id, b.body || E'\n' AS content FROM dbo.vw_rule b WHERE b.body IS NOT NULL) r))) AS material
FROM (SELECT DISTINCT t.session FROM dbo.talk t WHERE t.session IS NOT NULL) s
LEFT JOIN LATERAL (SELECT t.id, t.content FROM dbo.talk t WHERE t.session = s.session AND t.type = 'said' AND t.content <> '' AND t.origin IS DISTINCT FROM 'system' ORDER BY t.id DESC LIMIT 1) p ON true
LEFT JOIN LATERAL (SELECT t.content, t.places FROM dbo.talk t WHERE t.session = s.session AND t.type = 'draft' ORDER BY t.id DESC LIMIT 1) d ON true
LEFT JOIN LATERAL (SELECT t.id, t.turn, t.transcript_from FROM dbo.talk t WHERE t.session = s.session AND t.type = 'said' AND t.origin IS NULL ORDER BY t.id DESC LIMIT 1) u ON true
LEFT JOIN LATERAL (SELECT t.facts FROM dbo.talk t WHERE t.session = s.session AND t.type = 'reply' AND t.denied IS NULL ORDER BY t.id DESC LIMIT 1) r ON true
UNION ALL
SELECT 'call', t.session, t.call, t.id, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, t.denied, t.told, t.instead, NULL, NULL, NULL, NULL
FROM dbo.talk t WHERE t.call IS NOT NULL
UNION ALL
SELECT
    'feature',
    m.session,
    NULL,
    NULL,
    coalesce(v.project, m.project),
    coalesce(v.feature, m.feature),
    v.purpose,
    v.settled,
    l.lines,
    l.missing,
    l.shown_id,
    l.missing IS NULL AND coalesce(l.shown_id, 0) < p.id AND NOT EXISTS (SELECT FROM dbo.talk t WHERE t.session = m.session AND t.type = 'said' AND t.id > p.id AND t.begins),
    NULL, NULL, NULL, NULL, NULL, NULL, NULL
FROM (
    SELECT DISTINCT ON (t.session, lower(j.project), lower(f.feature)) t.session, j.project, f.feature
    FROM dbo.talk t
    CROSS JOIN LATERAL unnest(t.projects) j (project)
    CROSS JOIN LATERAL unnest(t.features) f (feature)
    WHERE t.type IN ('search', 'save', 'edit', 'remove', 'agree')
    ORDER BY t.session, lower(j.project), lower(f.feature), t.id DESC
) m
LEFT JOIN LATERAL (SELECT a.project, a.feature, a.purpose, a.settled FROM dbo.vw_plan a WHERE a.type = 'plan' AND lower(a.project) = lower(m.project) AND lower(a.feature) = lower(m.feature) LIMIT 1) v ON true
LEFT JOIN LATERAL (SELECT max(t.id) AS id FROM dbo.talk t WHERE t.session = m.session AND t.type = 'said' AND t.origin = 'user') p ON true
LEFT JOIN LATERAL (SELECT coalesce(max(t.id), 0) AS id FROM dbo.talk t WHERE t.type = 'agree' AND t.done AND lower(t.projects[1]) = lower(m.project)
    AND EXISTS (SELECT FROM unnest(t.features) f (feature) WHERE lower(f.feature) = lower(m.feature))) g ON true
LEFT JOIN LATERAL (
    SELECT string_agg(w.block, E'\n\n' ORDER BY w.at) AS lines, string_agg(w.left, E'\n\n' ORDER BY w.at) AS missing, max(w.shown_id) AS shown_id
    FROM (
        SELECT min(k.at) AS at, k.title || E'\n' || string_agg(k.line, E'\n' ORDER BY k.at) AS block,
            k.title || E'\n' || string_agg(k.line, E'\n' ORDER BY k.at) FILTER (WHERE k.shown_id IS NULL) AS left, max(k.shown_id) AS shown_id
        FROM (
            SELECT n.*, (SELECT min(t.id) FROM dbo.talk t WHERE t.session = m.session AND t.type = 'reply' AND t.id > n.since
                AND NOT EXISTS (SELECT FROM unnest(n.needs) e (need) WHERE strpos(t.content, dbo.talk_bare(e.need)) = 0)) AS shown_id
            FROM (
                SELECT a.id AS at,
                    CASE WHEN w.id IS NULL THEN format('%s > %s（新的，還沒定）', a.project, a.feature) ELSE format('%s > %s > %s（還沒定）', a.project, a.feature, a.item) END AS title,
                    CASE WHEN w.id IS NULL THEN format('- %s：%s', a.item, a.content) ELSE format(E'原本：%s\n改成：%s', w.content, a.content) END AS line,
                    CASE WHEN w.id IS NOT NULL THEN ARRAY[w.content, a.content] WHEN a.item = '目的' THEN ARRAY[a.content] ELSE ARRAY[a.item || '：' || a.content] END AS needs,
                    0::bigint AS since
                FROM dbo.vw_plan a
                LEFT JOIN LATERAL (
                    SELECT c.id, c.content FROM dbo.talk c
                    WHERE c.type = 'change' AND c.id > g.id AND lower(c.projects[1]) = lower(m.project) AND (c.plan_id = a.id OR (lower(c.features[1]), lower(c.item)) = (lower(a.feature), lower(a.item)))
                    ORDER BY c.id DESC LIMIT 1
                ) w ON true
                WHERE a.type = 'plan' AND lower(a.project) = lower(m.project) AND lower(a.feature) = lower(m.feature) AND a.confirmed_at IS NULL
                    AND w.content IS DISTINCT FROM a.content
                    AND NOT (a.item = '目的' AND w.id IS NULL AND EXISTS (SELECT FROM dbo.talk c WHERE c.type = 'change' AND c.id > g.id AND lower(c.projects[1]) = lower(m.project) AND lower(c.features[1]) = lower(m.feature)))
                UNION ALL
                SELECT 0, format('%s > %s（還沒定）', v.project, v.feature), format(E'原本叫：%s\n改成叫：%s', min(c.features[1]), v.feature), ARRAY[min(c.features[1]), v.feature], min(c.id)
                FROM dbo.talk c
                JOIN dbo.vw_plan a ON a.id = c.plan_id AND a.confirmed_at IS NULL AND lower(a.project) = lower(m.project) AND lower(a.feature) = lower(m.feature)
                WHERE c.type = 'change' AND c.id > g.id AND c.features[1] <> a.feature
                HAVING count(*) > 0
                UNION ALL
                SELECT * FROM (
                    SELECT DISTINCT ON (lower(c.item)) 1000000000 + c.id, format('%s > %s > %s（還沒定）', v.project, v.feature, c.item), format(E'原本：%s\n改成：拿掉', c.content), ARRAY[c.content], c.id
                    FROM dbo.talk c
                    WHERE v.feature IS NOT NULL AND c.type = 'change' AND c.id > g.id AND lower(c.projects[1]) = lower(m.project) AND lower(c.features[1]) = lower(m.feature)
                        AND NOT EXISTS (SELECT FROM dbo.vw_plan a WHERE a.type = 'plan' AND (a.id = c.plan_id OR (lower(a.project), lower(a.feature), lower(a.item)) = (lower(m.project), lower(m.feature), lower(c.item))))
                    ORDER BY lower(c.item), c.id DESC
                ) gone
                UNION ALL
                SELECT 0, format('%s > %s（拿掉了）', m.project, m.feature), format(E'原本：%s\n改成：拿掉', coalesce(max(c.content) FILTER (WHERE c.item = '目的'), string_agg(DISTINCT c.item || '：' || c.content, '；'))), ARRAY[m.feature], max(c.id)
                FROM dbo.talk c
                WHERE v.feature IS NULL AND c.type = 'change' AND c.id > g.id AND lower(c.projects[1]) = lower(m.project) AND lower(c.features[1]) = lower(m.feature)
                    AND NOT EXISTS (SELECT FROM dbo.vw_plan a WHERE a.id = c.plan_id)
                HAVING count(*) > 0
            ) n
        ) k
        GROUP BY k.title
    ) w
) l ON true;

COMMENT ON VIEW dbo.vw_talk IS '每一段對話現在怎樣：talk 是一段對話一列；feature 是那段對話碰過的每一個功能一列，看得出講給使用者看過沒、他回過沒；call 是每一次用工具一列';
COMMENT ON COLUMN dbo.vw_talk.settled IS '[feature] 每一筆使用者都同意了；功能拿掉了是空的';
COMMENT ON COLUMN dbo.vw_talk.lines IS '[feature] 要講給使用者看的字：還沒定的每一筆，原本是什麼、改成什麼';
COMMENT ON COLUMN dbo.vw_talk.missing IS '[feature] 其中回覆還沒講到的';
COMMENT ON COLUMN dbo.vw_talk.shown_id IS '[feature] 哪一則回覆把它講完的';
COMMENT ON COLUMN dbo.vw_talk.answered IS '[feature] 講完之後使用者本人回過了，這一輪也是他開始的';
COMMENT ON COLUMN dbo.vw_talk.id IS '[talk] 還沒認出是誰送的那一句；[call] 那一次用工具記在哪一筆';
COMMENT ON COLUMN dbo.vw_talk.call IS '[call] 哪一次用工具';
COMMENT ON COLUMN dbo.vw_talk.denied IS '[call] 擋下來的原因；沒擋是空的';
COMMENT ON COLUMN dbo.vw_talk.told IS '[call] 交代 Claude 的字';
COMMENT ON COLUMN dbo.vw_talk.instead IS '[call] 換掉工具交回的內容';
COMMENT ON COLUMN dbo.vw_talk.turn IS '[talk] 還沒認出來的那一句是哪一輪';
COMMENT ON COLUMN dbo.vw_talk.transcript_from IS '[talk] 還沒認出來的那一句，從對話檔的哪裡往後找';
COMMENT ON COLUMN dbo.vw_talk.facts IS '[talk] 上一則回覆結束時還沒改好的';
COMMENT ON COLUMN dbo.vw_talk.material IS '[talk] 審最後那一份草稿的材料';

GRANT SELECT ON dbo.vw_talk TO wei_app;
