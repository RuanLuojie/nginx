CREATE SCHEMA IF NOT EXISTS dbo AUTHORIZATION wei_owner;
DROP SCHEMA IF EXISTS public;
ALTER DATABASE wei SET search_path = dbo;
SET search_path = dbo;
COMMENT ON SCHEMA dbo IS 'wei 的表、檢視表、函式';
GRANT USAGE ON SCHEMA dbo TO wei_app;
