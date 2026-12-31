CREATE OR REPLACE FUNCTION dbo.rule_say(asked text, given jsonb DEFAULT '{}') RETURNS text LANGUAGE sql STABLE AS $$
SELECT string_agg(p.part[1] || coalesce(given ->> p.part[2], ''), '' ORDER BY p.at)
FROM dbo.rule r
CROSS JOIN LATERAL regexp_matches(r.content, '([^{]*(?:\{(?!\{)[^{]*)*)(?:\{\{([a-z]+)\}\})?', 'g') WITH ORDINALITY p (part, at)
WHERE r.type = 'text' AND r.name = asked
$$;
COMMENT ON FUNCTION dbo.rule_say(text, jsonb) IS '回給 Claude 的一段字：{{名稱}} 換成這次的值，值裡面的 {{ }} 照原樣';
GRANT EXECUTE ON FUNCTION dbo.rule_say(text, jsonb) TO wei_app;
