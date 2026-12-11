# ssot（Single Source of Truth）

知識庫：Claude 做事時查到相關的知識。

## 這一版

這一版是空殼：不收知識、不查知識。

更新到這一版後第一次開對話，ssot 刪掉舊版存的知識和資料，知識庫是空的。

## 安裝

在終端機依序輸入：

1. 加入市集（加過就跳過）：

   ```
   claude plugin marketplace add RuanLuojie/nginx
   ```

2. 安裝，帶 Python 指令：

   ```
   claude plugin install ssot@nginx --config python=python3
   ```

   Windows 把 `python3` 換成 `python`；輸入 `python --version` 看不到版本，就換成 `py`。
