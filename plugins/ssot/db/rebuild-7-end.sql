-- 第 6 版升到第 7 版的最後：在同一個交易裡標成第 7 版；交易還沒寫進去，程式接著寫進去、把外鍵開回來（hooks/kn/db.py）
PRAGMA user_version = 7;
