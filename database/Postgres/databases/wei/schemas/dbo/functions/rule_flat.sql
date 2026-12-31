CREATE OR REPLACE FUNCTION dbo.rule_flat(written text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
SELECT regexp_replace(regexp_replace(btrim(rtrim(btrim(written, E' \t\r\n'), ';')), '\s+', ' ', 'g'), '\s*([(),=:])\s*', '\1', 'g')
$$;
COMMENT ON FUNCTION dbo.rule_flat(text) IS '一段寫法拿去比之前：空白統一，排版不同的同一段比得上';
GRANT EXECUTE ON FUNCTION dbo.rule_flat(text) TO wei_app;
