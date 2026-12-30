CREATE OR REPLACE FUNCTION plan.plan_rank(asked_project text, sentence text, asked_vector vector, most integer)
RETURNS TABLE (id integer, score real) LANGUAGE sql STABLE AS $$
WITH rows AS MATERIALIZED (
    SELECT v.id, lower(v.body) AS body, coalesce(-(p.vector <#> asked_vector), 0) AS meaning
    FROM plan.vw_plan v
    JOIN plan.plan p ON p.id = v.id
    WHERE v.type = 'plan' AND (asked_project IS NULL OR lower(v.project) = lower(asked_project))
), words AS (
    SELECT DISTINCT g.gram, r.part[1] ~ '^[a-z0-9.#]' AS latin
    FROM regexp_matches(lower(sentence), '[a-z0-9.#]+|[一-鿿]+', 'g') r (part)
    CROSS JOIN LATERAL (
        SELECT r.part[1] AS gram WHERE r.part[1] ~ '^[a-z0-9.#]'
        UNION ALL
        SELECT substr(r.part[1], at, 2) FROM generate_series(1, length(r.part[1]) - 1) at WHERE r.part[1] !~ '^[a-z0-9.#]'
    ) g
), found AS MATERIALIZED (
    SELECT r.id, w.gram
    FROM rows r
    JOIN words w ON strpos(r.body, w.gram) > 0 AND (NOT w.latin OR r.body ~ ('(^|[^a-z0-9.#])' || replace(w.gram, '.', '\.') || '($|[^a-z0-9.#])'))
), weights AS (
    SELECT f.gram, ln(1 + ((SELECT count(*) FROM rows) - count(*) + 0.5) / (count(*) + 0.5)) AS weight
    FROM found f
    GROUP BY f.gram
), worded AS (
    SELECT f.id, sum(w.weight) / (SELECT sum(weight) FROM weights) AS words
    FROM found f
    JOIN weights w ON w.gram = f.gram
    GROUP BY f.id
)
SELECT r.id, (0.6 * r.meaning + 0.4 * coalesce(w.words, 0))::real AS score
FROM rows r
LEFT JOIN worded w ON w.id = r.id
ORDER BY score DESC, r.id
LIMIT most
$$;
COMMENT ON FUNCTION plan.plan_rank(text, text, vector, integer) IS '找最像的：拿一句話跟每一筆比，意思佔六成、字佔四成（英文數字照字，中文兩個字一組，越少見的字越算數）；專案不給就全部一起比';
GRANT EXECUTE ON FUNCTION plan.plan_rank(text, text, vector, integer) TO wei_app;
