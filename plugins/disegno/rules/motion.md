動態：畫面上的動畫只用來告訴看的人發生了什麼、東西從哪裡來，夠快、不搶戲，不是裝飾

* 出處裡的「影片」都是 designmotionhq 的影片，網址是 `designmotionhq.com/patterns/<名稱>`

觀念：回應要比手快，畫面在手勢做完之前就回答；越常發生的動作越快
* 出處：影片 animation-timing、reverse-engineered-linear（「Hover feedback in 80 milliseconds. Transitions under 150」）
* hover 80ms，只換顏色或底色深淺，不放大
* 按下、切換這類回饋 100ms 以內（影片 animation-timing）
* 進場 200ms 減速（ease-out）；頁面、對話框、面板進場在 200 到 300ms 之間（影片 animation-timing）
* 退場比進場快，150 到 200ms（影片 animation-timing）
* 清單一項一項進來時，每一項間隔 50ms（影片 animation-timing）

觀念：動畫只說明，不表演：留下有說明作用的，其他的拿掉
* 出處：影片 reverse-engineered-linear（「No bounce, no overshoot」）
* 留下的：hover 換色、選單從打開的地方淡入、數字變化（按下要不要微縮還沒定，見「元件」）
* 不彈跳、不超過頭；不是即時的東西不閃、不呼吸
* 載入最多一次短短的淡入，不從不同方向飛進來
* 不做視差、漂浮、跟著捲動移動的背景
* 寫法照「前端寫法」：只動 transform、opacity，系統設了減少動態時每個動畫都有不動的版本

觀念：等待要說實話：短的不顯示，知道形狀的畫形狀，知道多久的給進度
* 出處：影片 loading-states-system、skeleton-loading
* 300ms 以內完成就不顯示任何載入狀態，因為一閃而過的載入看起來像壞掉
* 超過 300ms、知道內容長什麼樣（清單、卡片、文章）就放骨架，骨架照實際內容的形狀畫（頭像畫圓、名字畫短線）
* 不知道要多久、3 秒內會好的，用轉圈，放在發生的那個地方（例：按鈕裡）；不用在整頁
* 超過 3 秒、知道進度的（上傳、安裝），用進度條，寫百分比
