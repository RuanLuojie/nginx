資料庫設計：判斷和規則放在資料庫，每支程式拿到的答案都一樣；之後多一種東西、多一種讀法，只加一個 `type` 值或在 `vw_` 加一欄，不改表

* 照 Postgres 寫；`vw_` 是 view（存在資料庫裡的查詢），schema 是一庫裡照主題分開的區，Row-Level Security 是資料庫照每一列決定誰看得到
* 判斷和加工資料寫在 `vw_`，因為多一支程式也要用同一個判斷；程式讀資料只查 `vw_`，寫資料才寫表；程式只做資料庫做不到的事（例：寄信、畫面），做完寫一筆紀錄回資料庫
* 一個產品一個庫（例：一個站台），一個主題一個 schema；兩個以上的產品共用的資料（例：帳號、寄信、事件紀錄）自己一個庫，用到的產品從自己的庫連過去讀；主題是使用者叫得出名字的功能（例：報修、mail）；一個功能常常用到兩個主題，所以主題放同一庫，不分庫
* 一個主題一張表、一支 `vw_`，因為之後一定會多一種東西：表名就是主題名，view 是 `vw_<主題>`，都放在那個主題的 schema
* `type` 是文字欄，不加 CHECK、不用 enum（那樣多一種就要改表）；每一欄的 `COMMENT` 開頭寫 `[type 值]`，說哪幾種在用這一欄，別種留空；多一種東西時加一個 `type` 值，要用的欄已經有就不加欄
* 只存發生過的事，一件事走到哪裡由 `vw_` 算，不另存狀態欄，因為另存的會和紀錄對不上
* 每張表、每一欄都寫 `COMMENT`；結構檔裡最後兩欄是 `created_at`、`updated_at`（`timestamptz`，預設 `now()`），改一列時寫入的程式把 `updated_at` 設成現在；寫了就不改的紀錄表，兩欄的值一樣；已上線的庫加欄會排到這兩欄後面，不為了順序重建表
* 程式要做外面的事（例：叫寄信服務寄信）時，兩支程式可能同時跑，程式也可能做到一半當掉，照下面做才不會做兩次：
  * 外面的事只交給認得編號的對方：對方收到同一個編號，只做一次，再收到就回「做過了」（這個編號叫冪等鍵），而且對方記得編號的時間比重做全部加起來還長；因為事情可能已經做成、只是結果還沒寫回資料庫，這時只有對方知道做過了；不認得編號的對方不拿來做會重做的事，選對方（例：寄信服務）時就照這條選
  * 每件事一開始就有自己的編號，存在表裡；送給對方時一定帶這個編號，每一次重做都送同一個
  * 開始做之前，在表裡寫一列 `type` 是 `start` 的紀錄，帶那件事的編號、第幾次（第一次是 1）、時限（到期的時間點）；做完寫一列 `type` 是 `result` 的紀錄，帶同一個編號和第幾次，寫做成或被對方拒絕，被拒絕的寫原因
  * 「同一件事、同一次」只能有一列 `start`、一列 `result`：用只管 `start` 那幾列和只管 `result` 那幾列的兩個唯一限制（`CREATE UNIQUE INDEX … ON <表> (<編號欄>, <次數欄>) WHERE type = 'start'`，`result` 一樣再建一個）；寫不進 `start` 的那支就不做
  * 時限比程式呼叫對方的等待上限還長：程式等對方超過等待上限就放棄、不寫結果，所以過了時限還沒有結果的，就不會還有程式在做
  * 過了時限還沒有 `result` 的，由 `vw_` 算成卡住；程式定時查 `vw_` 裡卡住的，寫第幾次加一的 `start` 重做，靠唯一限制只讓一支搶到；送的是同一個編號，上一次其實做成了的，對方回「做過了」，就寫一列做成的 `result`
  * 有 `result` 的就不再重做；這件事算不算做完，由 `vw_` 看有沒有做成的 `result` 算
* 誰看得到哪幾列用 Row-Level Security，不靠每支查詢自己比對，因為總會有一支查詢忘了比對：
  * 表上有 `account_id` 欄（整數，排在 `created_at` 前面），存看得到這一列的帳號編號；空的是每個人都看得到的列（例：分類選單）
  * 表檔寫 `ALTER TABLE <表> ENABLE ROW LEVEL SECURITY;` 和 `CREATE POLICY see ON <表> USING (account_id IS NULL OR account_id = NULLIF(current_setting('app.account_id', true), '')::int);`；政策不寫 `FOR`，讀、寫、改、刪都照同一個條件
  * 程式每次開連線都執行 `SELECT set_config('app.account_id', <登入的人的編號>, false)`，連線池會重用連線，所以每次開都重寫；沒登入的（例：背景工作）寫空字串，只看得到 `account_id` 是空的列
  * 某種角色（例：店長）要讀寫整張表的：角色存在帳號那一列；程式每次開連線，也執行 `SELECT set_config('app.role', <登入的人的角色>, false)`，沒登入的寫空字串；那張表多一條政策 `CREATE POLICY role ON <表> USING (current_setting('app.role', true) = '<角色>');`，那個角色讀、寫、改、刪整張表都照它，其他人照上一條；每個人都讀得到、只有那個角色寫得到的表（例：商品），see 那條改成 `CREATE POLICY see ON <表> FOR SELECT USING (true);`，寫、改、刪只照 role 那條
* 程式連線的帳號不能是表的擁有者或 superuser，因為它們會略過 Row-Level Security；表的擁有者另開一個帳號；備份、還原整個庫（pg_dump、pg_restore）要讀寫每一列，用擁有者帳號
* view 建成 `security_invoker`（`CREATE VIEW vw_<主題> WITH (security_invoker = true) AS …`），不然 view 照建立者的權限讀，限制一樣被略過；所以程式帳號要有底層表的讀取權限，列由 Row-Level Security 擋；寫入權限只給程式要寫的表，連同它呼叫的函式會寫到的表
* 用別的主題的資料，讀它的 `vw_`，程式和函式都不直接查、寫它的表，因為它的表之後會改；要別的主題做事，呼叫它開出來的資料庫函式（例：資安呼叫 mail 的函式排一封信，mail 負責寄）；函式照呼叫的人的權限跑（不加 `SECURITY DEFINER`），Row-Level Security 一樣擋
* 用別的產品（另一庫）的資料：在 `databases/<庫>/servers/` 建連到那一庫的入口，在 `databases/<庫>/schemas/<主題>/foreign_tables/` 建外部表
* 資料庫結構那一格裡，一樣東西一個檔，檔名就是它的名字，照下面的層放：
  * `init.sql`：唯一的入口，只寫執行順序；在這個資料夾用 superuser 跑 `psql -f init.sql`；第一行寫 `SET check_function_bodies = false;`，函式用到的表、view 還沒建也建得起來；每個檔用 `\i <相對路徑>` 帶進來，建好庫之後用 `\c <庫>` 切過去；順序是帳號 → 庫 → 擴充 → schema → 連到別庫的入口 → 函式 → 表 → 外部表 → view → 建好就要有的資料（`seed/`）；一支 view 用到另一支 view，被用到的排前面
  * `roles/<帳號>.sql`：登入帳號，整台伺服器共用，不屬於任何一庫；密碼不寫在檔裡，跑的時候用 psql 變數帶入（`psql -v 名稱=值`，檔裡寫 `:'名稱'`）
  * `databases/<庫>/<庫>.sql`：這一庫本身（例：建庫、擁有者）
  * `databases/<庫>/extensions/<擴充>.sql`：這一庫裝的擴充
  * `databases/<庫>/servers/<另一庫>.sql`：連到另一庫的入口；密碼一樣用 psql 變數帶入
  * `databases/<庫>/schemas/<主題>/<主題>.sql`：這個主題的 schema 本身
  * `databases/<庫>/schemas/<主題>/tables/<表>.sql`：表，連同它的索引、唯一限制、觸發器、`COMMENT`、Row-Level Security、開給程式帳號的權限
  * `databases/<庫>/schemas/<主題>/views/vw_<主題>.sql`：view，連同它的 `COMMENT`、開給程式帳號的權限
  * `databases/<庫>/schemas/<主題>/functions/<函式>.sql`：開給別的主題呼叫的函式，或這個主題自己的觸發器函式
  * `databases/<庫>/schemas/<主題>/foreign_tables/<表>.sql`：外部表，檔裡寫本體在哪一庫
  * `databases/<庫>/schemas/<主題>/seed/<表>.sql`：建好就要有的資料列，檔名對到它寫進的那一張表
* 改結構：先改資料庫，再改檔、重新產生模型（程式裡對應表和 view 的類別，例：C# 的 EF Core 模型；由工具從資料庫產生，不手改）
* 刪欄、改型別、刪表這類收不回來的改動，改之前先用 `pg_dump` 備份那一庫，因為改完常忘了改檔，而且結構檔救不回資料
