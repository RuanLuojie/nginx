-- 建 wei 的資料庫：在這個資料夾用建表的帳號 wei_owner（initdb 建的那一個）跑 psql -v wei_app=密碼 -f init.sql；已經有的不動，可以重跑
\i roles/wei_app.sql
\i databases/wei/wei.sql
\c wei
SET check_function_bodies = false;
\i databases/wei/schemas/dbo/dbo.sql
\i databases/wei/extensions/vector.sql
\i databases/wei/schemas/dbo/functions/plan_fill.sql
\i databases/wei/schemas/dbo/functions/plan_block.sql
\i databases/wei/schemas/dbo/functions/plan_rank.sql
\i databases/wei/schemas/dbo/functions/plan_reopen.sql
\i databases/wei/schemas/dbo/functions/plan_move.sql
\i databases/wei/schemas/dbo/functions/plan_agree.sql
\i databases/wei/schemas/dbo/functions/plan_pick.sql
\i databases/wei/schemas/dbo/functions/rule_block.sql
\i databases/wei/schemas/dbo/functions/rule_flat.sql
\i databases/wei/schemas/dbo/functions/rule_say.sql
\i databases/wei/schemas/dbo/functions/talk_bare.sql
\i databases/wei/schemas/dbo/functions/talk_hits.sql
\i databases/wei/schemas/dbo/functions/talk_fill.sql
\i databases/wei/schemas/dbo/tables/plan.sql
\i databases/wei/schemas/dbo/tables/rule.sql
\i databases/wei/schemas/dbo/tables/talk.sql
\i databases/wei/schemas/dbo/views/vw_plan.sql
\i databases/wei/schemas/dbo/views/vw_rule.sql
\i databases/wei/schemas/dbo/views/vw_talk.sql
\i databases/wei/schemas/dbo/seed/rule.sql
