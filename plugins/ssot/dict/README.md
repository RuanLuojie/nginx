# 斷詞用的資料

只是資料檔，由 `hooks/kn/words.py` 讀，不執行任何別人的程式（K5）。

| 檔案 | 是什麼 | 來源 | 授權 |
|---|---|---|---|
| `words.txt` | 詞典：每行「詞 次數 詞性」，34.9 萬詞，簡體 | jieba 0.42.1 的 `jieba/dict.txt`（PyPI 上的原始碼包） | MIT，`LICENSE-jieba.txt` |
| `TWPhrasesRev.txt` | 台灣用語 → 大陸用語（例：資料庫 → 數據庫） | OpenCC `data/dictionary/` | Apache-2.0，`LICENSE-opencc.txt` |
| `TSPhrases.txt` | 繁體詞 → 簡體詞 | 同上 | 同上 |
| `TSCharacters.txt` | 繁體字 → 簡體字 | 同上 | 同上 |

為什麼要轉簡體：`words.txt` 的次數是用簡體文章統計的，繁體字直接查會查不到或次數不準（例：「裡」只有 4 次），先轉成簡體再查（RAGFlow 也是這樣做）。
