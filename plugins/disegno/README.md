# disegno

disegno 讓 Claude 做畫面、修畫面時照同一套規則和範本做，做出來不像 AI 做的。名字是義大利文的 design，文藝復興時這個字同時指「畫出來的樣子」和「背後的觀念」：`rules/` 寫觀念，`library.html` 是照觀念畫出來的範本。

## 它做什麼

* 每次開對話（含對話壓縮後），只交給 Claude 一段很短的指路：做畫面、修畫面之前，先讀 `rules/` 的每一份規則和 `library.html`。不做畫面的對話只多讀這一段。
* Claude 碰到範本沒有的東西，照規則寫的觀念推出來做。
* 規則和範本對不上時以規則為準。

## 看範本

用瀏覽器打開外掛資料夾裡的 `library.html`（不用連網）。每一格是一樣東西，下面寫它照哪一個觀念、出處是哪裡。最上面可以切換內文字級，看整組一起變大變小。

最後兩區是還沒定的：左右並排兩種樣子，跟 Claude 說每一項要哪一邊，它會把選好的寫進規則，範本只留選好的那一種。

## 規則

| 檔案 | 管什麼 |
|---|---|
| `rules/values.md` | 數值：字級、行高、控制項高度、間距、圓角、顏色 |
| `rules/components.md` | 元件：按鈕、輸入框、清單、對話框等的樣子和狀態 |
| `rules/motion.md` | 動態：動畫的時間、載入怎麼顯示 |
| `rules/tool-screens.md` | 工具畫面：清單、表單、後台、設定這類天天在用的畫面 |
| `rules/landing-pages.md` | 宣傳網頁，和修已經做好的畫面 |
| `rules/frontend.md` | 前端寫法：畫面那一層的程式怎麼寫 |
| `rules/ai-look.md` | 不像 AI：怎麼判斷一樣東西是不是 AI 樣子 |

每個觀念都寫了出處：你自己講的原因、designmotionhq 的哪一支影片（網址是 `designmotionhq.com/patterns/<名稱>`）、hallmark，或「只在舊檔」。

## 會花額度嗎

不會。它只在開對話時交一段字，不開子 AI。

## 安裝

照市集首頁的 [README](../../README.md) 裝，裝的時候要帶 Python 的指令：

```
claude plugin install disegno@nginx --config python=python3
```

Windows 把 `python3` 換成 `python` 或 `py`。
