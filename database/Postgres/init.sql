-- 建 wei 的資料庫：在這個資料夾用建表的帳號 wei_owner（initdb 建的那一個）跑 psql -v wei_app=密碼 -f init.sql；已經有的不動，可以重跑
\i roles/wei_app.sql
\i databases/wei/wei.sql
\c wei
SET check_function_bodies = false;
\i databases/wei/extensions/vector.sql
\i databases/wei/schemas/plan/plan.sql
\i databases/wei/schemas/plan/functions/plan_fill.sql
\i databases/wei/schemas/plan/functions/plan_block.sql
\i databases/wei/schemas/plan/functions/plan_rank.sql
\i databases/wei/schemas/plan/tables/plan.sql
\i databases/wei/schemas/plan/views/vw_plan.sql
