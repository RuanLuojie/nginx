CREATE OR REPLACE FUNCTION dbo.talk_bare(written text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
SELECT regexp_replace(written, '[\s`*\\/]', '', 'g')
$$;
COMMENT ON FUNCTION dbo.talk_bare(text) IS '只留字：空白、強調和程式碼的符號、斜線拿掉，換了排版也對得上';
GRANT EXECUTE ON FUNCTION dbo.talk_bare(text) TO wei_app;
