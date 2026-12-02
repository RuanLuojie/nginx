# hardskill：設計與計畫

| 項目 | 內容 |
|---|---|
| 狀態 | `ssot` 0.3.0（以前叫 `knowledge`，Q33）、`stress` 0.1.5（Q34、Q36、Q38）在 `main`，`stress` 還在實驗；`egm` 已拿掉（Q37） |
| fork 的外部專案 | google/elephant-goldfish-model（EGM），commit `63e239d8d4c3ddc6774faf533b4997405f78c549`，Apache-2.0，<https://github.com/google/elephant-goldfish-model> |
| 讀者 | 接手的工程師或 AI。不認識這個程式也要能照著做 |
| 用法 | 每一步動手前先讀這份和要動的外掛自己的 PLAN。有新決定時，先寫進來，再動手 |
| 怎麼讀 | 一是 hardskill 是什麼；二是使用者的原話；三是規則；四是市集；五是 `ssot`（以前叫 `knowledge`，設計在 `plugins/ssot/PLAN.md`）；六是 `egm`；七到九是取捨、風險、未決 |

---

## 一、hardskill 是什麼

hardskill 是一個 Claude Code 的 plugin 市集（marketplace）。一個功能一個 plugin，使用者只裝要的；不要的用 `claude plugin disable` 或 `uninstall` 關（Q27）。

* **`ssot`**（Single Source of Truth，以前叫 `knowledge`，Q33）：每一輪對話結束時，背景 AI 把對話中得出的事實、決定、偏好整理成一件事一條；知識變了就改寫原本那一條。使用者送出一句話時，程式找出相關的知識交給主 AI；讀改檔案前給綁在那個檔上的知識（Q31）。
* **`egm`**：已從 `main` 拿掉，由 `stress` 取代（Q37）。下面「六、egm」留著當紀錄。

* **`stress`**（Collision Stress Test，Q34）：壓力測試。照使用者的 thinking 思考過程，開一群沒有對話記憶、工具被鎖住的金魚（`claude -p --restricted`），把要看的東西從多個方向推到極端、互相撞，找唯一的問題點和根本。取代 `egm`（Q37 已拿掉）。

這幾個外掛互不依賴。

不在 hardskill 裡的：
* claude-mem 的翻版（`memory`）：使用者判斷它只記「做過什麼」、不管知識和費用，由 `knowledge`（現在的 `ssot`）取代後刪除（Q31、Q32）；程式在 git 歷史裡（刪除前最後一版是 `0c7ad45`）。
* 自己做的審核框（主 AI 存草稿、新開的審稿 AI 審）：由 `egm` 取代（Q26）。

## 二、你的原話

這裡的「你」是使用者對 AI 說話。這節以外的文字不用「你」，一律寫「使用者」。原話一字不改。「……」是節錄時省略的字。

| ID | 類別 | 主題 | 原話 | 用在 |
|---|---|---|---|---|
| Q1 | 需求 | 審核 AI 的用意（原設計；現由 `egm` 承接，Q26） | 「我發現我們做的就是skill只是因為skill在訓練中已經有規則和相關的動作，那麼我們這邊只是讓審核AI可以直接閱讀知識因為審核AI在開啟時一定會載入且遵守所以我們透過這特性來達到我們要的效果，並非是使用條件是的判斷或是當作分數」 | 1.2、R127 |
| Q2 | 限制 | 公開 | 「我這邊是後續打算公開」 | 規則 8、九 |
| Q3 | 限制 | 乾淨 | 「首先根本就不存在私人知識……所以這次我先確定都是乾淨正確」 | 規則 8、知識標準檔資料夾空 |
| Q5 | 限制 | 語言 | 「我剛剛有說過不要简体中文」 | 規則 2 |
| Q10 | 限制 | 不要的東西：自動更新、雲端 | 「確實這不需要且可能會違反隱私……例如你看到的雲端服務」 | 規則 4、七 |
| Q17 | 限制 | 作業系統 | 「他不應該分Windows版本這個要能給任何作業系統」 | 規則 5 |
| Q19 | 限制 | 額度 | 「主要額度因為我有其他工作要做」 | 規則 7 |
| Q22 | 需求 | 帶著知識的審查（原叫審核框，Q26 移除；意思由 `egm` 承接） | 「帶著知識的另一雙眼睛」 | 1.1、R127 |
| Q25 | 做法 | 驗證的順序 | 「我可沒有那麼多資源讓你可以一個問題ㄧ個問題的測你要的話是把問題都找到並修正確定好後你才能測試驗證」 | 3.5 規則 6、T22 |
| Q26 | 範圍 | 移除審核 AI；只微調 EGM | 「所以審核AI也要刪掉因為現在整個方向已經跳脫審核AI了，原本的審核AI可能是套件或是skill現在已經是做 plugin 且我們不用使用舊版因為剛剛已經講過我們只需要微調EGM就好」 | 1.1、5.1（R1–R10 移除、R126–R130）、七、A18 |
| Q27 | 需求 | 市集：一功能一 plugin、用 plugin 的方式開關 | 「我的想法是做好plugin就可以然後當使用者要使用的時候他就會搭載這些功能像是 mem 和 EGN.... *這些都是復刻的* ，那麼我目前想到的是結構有問題再來是使用者如果不需要用功能的時候要怎麼調整」 | 1.1、1.5、5.1（R122–R124）、規則 10、A17、T19 |
| Q28 | 需求 | 進來有說明：清單和項目說明 | 「那麼剛進來的時候應該會有說明你就在裡面寫提供一個清單和項目說明應該就可以了吧」 | 5.1（R124、R125）、T21 |
| Q29 | 流程 | 新版要改正使用者遇到的問題；市集的 tree 結構沒問題但要確認商店有教學、剛進來看得懂；EGM 微調、語言 | 「我講的都是我遇到的問題所以新版要改正包含剛剛的tree結構，那個tree我看過後覺得沒有問題只要你確定我商店有教學且是剛進來可以看懂到就好，然後還有微調EGM，EGM你可以不用翻譯因為當我講中文他應該也是中文除非我講中文結果他一直回復英文那麼就有問題」 | 5.1（R122、R125、R130）、T21、T22、十二 14 |
| Q30 | 需求 | EGM 的微調要把使用者的品質要求寫進 EGM 本身，所有使用者都照它做；先放「畫線」，專案結構先不放 | 「我的線是避免一個東西被分成兩個方向我應該有講過」；「是阿本來就是要按照這個要求去做因為就像我說的這個是能夠提高品質的，至於結構我覺得應該就要重新思考因為我也不確定這個結構是否正確所以我建議是先確定EGM正確」；選項「1」（讓 EGM 抓程式和設計裡的畫線；EGM 自己下結論的方式不改） | R127a |
| Q31 | 範圍 | 用自己的取代 claude-mem | 「好那麼我覺得可以改成我們自己的了因為他已經沒有甚麼價值了，他既沒有考慮到知識和費用完全就是一個陷阱越用越糟」 | 一、五 |
| Q32 | 範圍 | 刪掉 memory | 「對要刪掉因為這害我誤裝了」 | 一 |
| Q33 | 範圍 | `knowledge` 改名成 SSOT：完整名稱照 EGM 的取法寫本質，不用中文；用的時候是 `/ssot` | 「我不想用中文」；「好那麼就這樣 SSOT 使用的時候是 /ssot 那麼寫好他的文件，寫完後就把用小AI看，行為和金魚一樣這樣其他人才看得懂」 | 1、`plugins/ssot/README.md`、`plugins/ssot/PLAN.md` |
| Q34 | 範圍 | 新外掛 `stress`（Collision Stress Test）取代 `egm`：照 thinking 的思考過程跑金魚；名稱用使用者本來就用的 stress（`stress_gate.py`、`.stress.md`）；先推上 main 讓使用者自己試，也順便看市集的更新會不會亮 | 「因為他是替換掉egm所以你有想好名稱?」；「可以，那麼先放上去我自己先實驗看看，然後順便也可以測試你推到main上以後我這邊的商店上的 更新 是否會亮起」 | 一、`plugins/stress/README.md` |
| Q35 | 規則 | 每一次升版不論大小，都要確定使用者的資料會跟著過來（規則 11） | 「你要pluge的更新問題，因為你每次更新都是大型，但我不管大中小，你一定要確定好患的時候是次的資料會移動或是繼承，因為上次就有一次因為更新導致資料整份不能用」 | 三、`tools/check_update.py`、`plugins/ssot/tests/fixtures/released/` |
| Q36 | 速度 | stress 一輪要 1 小時：量過，時間卡在兩個排隊——推極端一次只開 6 隻（二三十個方向要排 4、5 批），檢查偏離一隻讀完全部報告（6、7 分鐘）。改成金魚全部同時開、每份報告各一隻檢查；記憶體不夠才用 `--workers` 限制（每隻約 250MB，實測） | 「有點太久了」 | 一、`plugins/stress/README.md` |
| Q37 | 範圍 | 把 `egm` 從 `main` 拿掉（`plugins/egm`、市集項目、README）。實測：市集拿掉後，已裝的人資料資料夾 `egm-hardskill/packs` 還在；`claude plugin uninstall egm@hardskill --keep-data` 移得掉、資料留著。README 寫裝過的人怎麼移除 | 「因為他是替換掉egm」；「main 的 egm 有刪掉?」；「我發現我之前叫你要做的事情你都沒有做連egm刪除都沒有，所以先停止你的工作先把這版推上main」 | 一、`README.md` |
| Q38 | 用法 | stress 不用自己打 `/stress:run`：每則回覆照舊交給使用者的 `stress_gate`；計畫定下來（plan 模式核准後，PostToolUse ExitPlanMode）和推上去之前（PreToolUse Bash `git push`，同一對話同一 commit 第一次擋下）由 hook 提醒 Claude 先問、說花費，使用者說好才跑。技能拿掉 `disable-model-invocation`。hook 不用選項（`python3`，找不到用 `python`），因為實測沒設的選項會讓 hook 每次都失敗。實測：0.1.4 升到 0.1.5 不用設定；第一次推被擋、Claude 去問；回答後再推就過 | 「難道我每次都是需要在開頭打/stress:run然後繼續對話嗎?」；「我這邊收到通知是說他是使用/stress:run呼叫這和我之前跟你講的不對應」 | 一、`plugins/stress/README.md` |

## 三、規則

1. **工程憲法**（只管 hardskill 自己寫的程式；`egm` 照上游）：不能有 `if`、三元、`switch`、`try`、`and`／`or`。一個真判斷寫成一張表，表的數量 = 判斷的數量。外部依賴只在邊界（`edge.py`）處理一次並標明。`ssot` 的 `tests/` 用 AST 檢查。
2. **全部繁體中文**（台灣用語），不能有簡體（Q5）。例外：`egm` 的上游英文原文，保留不翻；但使用者用中文時它的回覆和報告要是中文（R130）。
3. **人或 AI 會看的字放 `text/`；上限、門檻放 `text/config.json`**，不寫在程式裡。
4. **不往外送任何資料**（Q10）：使用者的資料不送到這台電腦以外的任何地方。沒有使用統計、雲端、自動更新、廣告。背景 AI 用 `claude -p`、`egm` 的 Goldfish 是 Claude Code 的子代理，資料送給使用者自己的 Claude 帳號，這是使用者已經在用的服務，不是新增的外送。
5. **一份程式給所有作業系統**（Q17）。作業系統的差異只在外部邊界處理一次；啟動 Python 的指令名稱由使用者選項 `python` 決定（A20）。
6. **先想再做，先找齊再驗證**（Q25）：改的過程中只跑被改到的檔案的測試；全部測試在推上去前跑一次。
7. **額度**（Q19）：開發時的背景子代理用 Sonnet。
8. **公開、乾淨**（Q2、Q3）：repo 裡沒有私人資料，也沒有 `packs/`。
9. **有新決定時先寫進 PLAN，再動手。**
10. **功能開關用 plugin 的方式**（Q27）：我們的程式不做整個功能的開關。
11. **更新不能弄壞資料**（Q35）：每一次升版，不論大小，推上 `main` 前都要確定使用者的資料會跟著過來：
    * 外掛的 `name` 不改。真的要改，要有搬資料的程式，搬完照下面「舊版清理」刪掉舊的。
    * 每一個發布過的版本，都用它自己的程式建一份真的資料，放在那個外掛的 `tests/fixtures/released/`。測試要從每一份升上來，資料一條都不能少，而且升完還能寫。
    * 收不回來的改動（例：改資料庫結構）做之前先自動備份。
    * 跑 `python tools/check_update.py <上一版的外掛名字> <上一版的 commit>`：在隔離的 HOME 裝上一版、更新到現在的 repo，確定新版讀的資料資料夾裡有舊資料。
    * `stress` 每次跑的資料放在 `~/.stress-runs/`，格式記在 `state.json` 的 `format`。格式改了要能接舊的；接不了就停下來明說，不能讀錯。

舊版清理：每次安裝新版，把電腦上任何舊版留下的東西轉成新版能用的，再清掉舊的，讓使用者環境保持乾淨

* 每個外掛照版本順序列出「這一版改了存放方式」的步驟；沒改存放方式的版本沒有步驟
* 新版第一次跑（對話開始時），從電腦上找到的最舊狀態開始，依序做到最新版的每一步，跨好幾版也一樣
* 每一步先把舊資料併進新的，確認新的讀得到、筆數對得上，才刪掉舊的
* 每一步可以重做：做到一半被中斷，下次開始時再做一次，不會重複合併
* 被取代的外掛留下的資料由取代它的外掛收（memory → ssot、egm → stress）
* 升級前的備份照每天備份的保留期限刪，不永久留

## 四、市集

* **R122** repo 是一個市集：根目錄 `.claude-plugin/marketplace.json` 列 `plugins/` 底下的每一個外掛（現在是 `ssot`、`stress`）。使用者先把市集加進 Claude Code，再用 `claude plugin install <名稱>@hardskill` 裝要的。
* **R123** 不要的功能：`claude plugin disable <名稱>@hardskill`（暫時關）或 `claude plugin uninstall <名稱>@hardskill`（移除）。這是 Claude Code 本來的做法，我們的程式沒有功能開關（規則 10）。
* **R124** 每個 plugin 在 `marketplace.json` 有繁體中文 `description`，說明它做什麼、會不會花額度。這段字會不會顯示在 `/plugin`，T21 在真的 Claude Code 上確認。
* **R125** README 開頭有一張清單：每個 plugin 一列，寫它做什麼、會不會花額度；再寫安裝、關閉、更新的指令。〔Q28〕

## 五、ssot

設計、資料表、流程、實測都在 `plugins/ssot/PLAN.md`。

## 六、egm（已拿掉，Q37；以下是紀錄）

**egm 外掛：新開的 AI 帶著使用者的知識去看**〔Q1、Q26〕

* **R126** `plugins/egm/` 是 `google/elephant-goldfish-model` 的 fork，固定在 commit `63e239d8d4c3ddc6774faf533b4997405f78c549`（2026-11-24，「Move omp resource path note out of core skills into harness docs (#565)」）。上游版本 0.1.1，授權 Apache-2.0。保留上游的 `LICENSE`，另加 `NOTICE`：寫明來源、commit、改了哪一處。上游其他檔案原樣放進來。
* **R127** 唯一的改動：EGM 開的每一個 Goldfish，除了 persona 檔和 document standard，還拿到使用者的知識標準檔：egm 外掛的資料夾 `CLAUDE_PLUGIN_DATA/packs/` 底下每一份 `.md` 的**內容**（不是路徑，T22 後改，見下面「T22 後改成注入內容」），並被要求照著看。原本改的地方是 `resources/execution_instructions.md` 的「Subagent Delegation (Goldfish Isolation)」一節（上游在這裡寫「pass spawned subagents the resolved absolute paths of their persona file and standard」；`egm-bootstrap`、`egm-brainstorm`、`egm-review`、`egm-review-loop` 都讀這一節）。`packs/` 不存在或沒有 `.md` 時，只傳內建的畫線標準（R127a），其他和上游一樣。
  * **T22 後改成注入內容（F2）**：T22 實測（`claude -p`，haiku）：主 AI 列 `${CLAUDE_PLUGIN_DATA}/packs/` 被擋，`ls in '…/packs' was blocked. For security, Claude Code may only list files in the allowed working directories for this session`；Goldfish 自己的 Bash 也被拒，所以「把路徑傳給 Goldfish 讓它自己讀」做不到（子代理和主 AI 同樣的工作目錄限制：<https://code.claude.com/docs/en/sub-agents>「A subagent starts in the main conversation's current working directory」「Each inherits the parent conversation's permission rules」）。文件依據：<https://code.claude.com/docs/en/skills>「Dynamic context injection」：「The `` !`<command>` `` syntax runs shell commands before the skill content is sent to Claude. The command output replaces the placeholder, so Claude receives actual data」；失敗：「A failed command aborts the entire skill invocation… With the default `bash` shell, any non-zero exit code counts as a failure… append `|| true` to any other command you expect to exit non-zero」；權限：「Injected commands never prompt for permission while the skill renders. Claude Code checks each one against your permission rules first… Outside auto mode, when a command's permission check returns anything other than allow, Claude Code aborts the invocation. To keep an unmatched command from aborting, pre-approve it with `allowed-tools`」；`${CLAUDE_PLUGIN_DATA}` 在「skill's markdown content, and Bash rules in the `allowed-tools` frontmatter」會被換掉；shell：「`shell: bash`（預設）… the commands run through the Bash tool when bash is available. When it isn't, they run through the PowerShell tool」（Windows 沒有 Git Bash 時才是 PowerShell）；<https://code.claude.com/docs/en/permissions>「Working directories」：「By default, Claude has access to files in the directory where you launched it. You can extend this access: `--add-dir`、`/add-dir`、`additionalDirectories`」「Input redirects… A target outside the working directories needs your approval unless an allow rule covers it」。**探測實測**（`claude -p --plugin-dir`，haiku，暫時的外掛，已刪）：只寫 `allowed-tools: Bash(cat *)`：注入的 `cat` 仍被擋（`may only concatenate files from the allowed working directories`），整個技能中止；加 `Read` 全開也只是擋，不能用；`allowed-tools: Bash(cat *) Read(/${CLAUDE_PLUGIN_DATA}/**)`（`//` 開頭是絕對路徑，`${CLAUDE_PLUGIN_DATA}` 以 `/` 開頭所以前面再補一個 `/`）通過：資料夾不存在時只有一行 `cat: …: No such file or directory`（因 `|| true` 不中止，技能照載入）；有兩份 `.md` 時兩份的內容都在技能文字裡。所以做法：5 個 `SKILL.md` 各加 frontmatter 一行 `allowed-tools: Bash(cat *) Read(/${CLAUDE_PLUGIN_DATA}/**)`（R127a 後加 `Read(/${CLAUDE_PLUGIN_ROOT}/**)`）和一段「Knowledge standards (hardskill addition)」，內有兩行標記夾著注入（R127a 後改成 `` !`cat "${CLAUDE_PLUGIN_ROOT}/resources/document_standards/drawn-line-standard.md" "${CLAUDE_PLUGIN_DATA}/packs/"*.md || true` ``，`allowed-tools` 多一條 `Read(/${CLAUDE_PLUGIN_ROOT}/**)`）；主 AI 把標記之間的內容原文貼進每個 Goldfish 的提示（不傳路徑）；內容永遠有內建的畫線標準，使用者的知識檔接在後面；沒有知識檔時多一行 `cat:` 錯誤，只表示使用者沒有知識檔，只傳內建標準。`execution_instructions.md` 那一節同步改成同樣的說法。不用使用者每次授權、不用 `additionalDirectories`。**限制**：（1）`|| true` 是 bash 語法；Windows 有 Git Bash 時（Claude Code 在 Windows 的預設）可用，只有 PowerShell 的電腦要看 PowerShell 版本（7 以上才有 `||`，而且沒有 `true` 指令），沒驗證；（2）`Read(/${CLAUDE_PLUGIN_DATA}/**)` 在 Windows 路徑（`C:/Users/…`）的寫法沒驗證，留給 Windows 驗證（T22 第 6 步）；（3）每個 Goldfish 的提示都帶全部內容（成本照舊，見九）。
  * **T20 查到的事實（改了上面「只改一個檔案」的做法）**：Claude Code 文件（<https://code.claude.com/docs/en/plugins-reference>「Where each variable resolves」；<https://code.claude.com/docs/en/skills> 的變數表）：`${CLAUDE_PLUGIN_DATA}` 和 `${CLAUDE_PLUGIN_ROOT}` 在「Skill, command, and agent content：Anywhere in the Markdown body」會被換成路徑（技能頁：「Substituted only in plugin skills」，也換在 `allowed-tools` 的 Bash 規則）；同一頁寫「The variables aren't present in the environment of commands Claude runs through the Bash tool, in the main session or in a subagent」，所以 Bash 的 `echo $CLAUDE_PLUGIN_DATA` 不行。`${CLAUDE_PLUGIN_DATA}` 解成 `~/.claude/plugins/data/<id>/`，「created on first reference」，`<id>` 是外掛識別碼 `egm@hardskill` 把「字母、數字、`_`、`-` 以外的字元換成 `-`」，即 `egm-hardskill`（<https://code.claude.com/docs/en/plugins/components.md>「Path variables and persistent data」）。`execution_instructions.md` 是 Claude 用 Read 讀的檔案，不是技能內容，裡面的變數不會被換。所以路徑寫在 `SKILL.md`（會被換）、規則寫在 `execution_instructions.md`。而且 `egm-brainstorm`、`egm-review-loop` 的 `SKILL.md` 沒有讀 `execution_instructions.md`（上游各自內嵌 Delegation 文字），上面「都讀這一節」不正確。**實際改的檔案共 6 個**：`resources/execution_instructions.md`（加一小節「Knowledge Standard Files (hardskill addition)」）、`skills/egm-bootstrap`、`egm-brainstorm`、`egm-lite`、`egm-review`、`egm-review-loop` 的 `SKILL.md`（各在開頭「In Claude Code or Cowork, read … first.」後加同一段，內含 `${CLAUDE_PLUGIN_DATA}/packs/` 和完整做法）。`egm-lite` 也加：它的 Goldfish 審程式改動（第 4 節），使用者的做法規定（例：只從 `vw_` 讀）正是審程式時要用的知識（Q26：每個新開的 AI 都帶知識）；它沒有 persona 檔和 document standard，段落裡「together with its persona file and document standard」對它沒有作用。路徑沒被換成（文字裡還看到 `${CLAUDE_PLUGIN_DATA}`）時當作沒有檔案。
* **R127a** 第二個改動（Q30）：審查時抓「畫線」，用人定的線（大小或次數的門檻、重試上限、是否開關、照門檻分類）把同一件事切成兩條處理路徑，而不是照它本身的樣子、來源、和其他東西的關係決定（`Vaeron_Assets` 的 `thinking.md` 第 26 行）；兩條路只差一個值時，要求一條路、值當參數。照 EGM 原文的寫法（英文、「**名稱**：句子」）加在：`skills/egm-lite/SKILL.md` 三處，讓 `egm-lite` 從計畫、寫程式到審查都照做（使用者：「按照剛剛講的畫線應該被放進去所以我使用 egm-lite 應該會做」）——第 2B 節 Spec Review Rubric「Drawn Lines (hardskill addition)」（審清單）、第 3 節「Drawn Lines & Knowledge Standards (hardskill addition)」（寫程式時就照畫線和 `packs/` 的知識標準做，不只審查時）、第 4 節 Diff Review Rubric 第 6 項「Drawn-Line Audit (hardskill addition)」（審程式改動）；另有一份出貨檔 `resources/document_standards/drawn-line-standard.md`（EGM 標準檔格式：標題、`Core Principle`「A change or design passes if…」、編號章節、「**名稱**：句子」），**畫線規則的唯一來源**：5 個 `SKILL.md` 的注入先讀它再讀 `packs/`（R127），所以 EGM 開的每一個 Goldfish，不論選了哪些審查者，都有這條規則，和知識標準檔一樣送到每個 Goldfish（送的方式 R127b 改成放進 Goldfish 自己的定義，不再靠主 AI 貼）。原因（真實執行的證據）：規則原本另放在 `zoom-out-standard.md`，`/egm:egm-review-loop` 選了 egm-design、egm-inventive-catalyst、egm-comprehension，三個都不讀 zoom-out-standard，沒有任何 Goldfish 拿到規則；使用者決定「每個 Goldfish 都要拿到，不論選哪些審查者」。`zoom-out-standard.md` 因此還原成上游原檔。`egm-lite` 那三處保留（主 AI 自己照規則做計畫和寫程式，不靠 Goldfish）。EGM 自己下結論的方式（零問題才 LGTM、嚴重度 P0–P3、小事不算）不改。所有使用者都適用，不放 `packs/`。和上游不同的檔 6 個（R127 的那 6 個，只加字，0 行刪除），另外多 1 個新增檔 `drawn-line-standard.md`（出貨共 70 個 = 上游 69 + 1；R127b 再加 1 個，共 71）；`plugins/egm/tests/unit/test_knowledge_standards.py` 檢查其餘 63 個和上游逐位元組相同，且「除了這一個新增檔，出貨的檔案正好是上游的」。
* **R127b** 第三個改動（和使用者決定的，兩次真實執行 `/egm:egm-review-loop`，審 Vaeron 的 `Project_Structure.md`）：Goldfish 看什麼、查什麼，不能靠被審的主 AI 每次在提示裡寫什麼，所以必做的步驟和標準放進 Goldfish 自己的定義。證據：第 1 次，主 AI 在每個 Goldfish 的提示寫「讀參照的檔案」→ 各讀了一次 `SQL_Design.md`，發現正確；第 2 次，先派 `egm-synthesizer`，它的 Agent 呼叫全部失敗（`No such tool available: Agent`），主 AI 自己改派 4 個 Goldfish，提示變短、沒寫要讀參照的檔案 → 0 次讀 `SQL_Design.md` → 誤報 Blocker「SQL_Design 找不到」；主 AI 還把畫線標準摘要、翻譯，沒有原文貼。做了三件事：
  * **Core Mandates**：8 個審查者的 persona（`agents/{codebase_details,comprehension,design_critic,implementation_readiness,inventive_catalyst,structural,style,zoom_out}.md`）各加一節「Core Mandates (hardskill addition)」：回報前讀完目標和它參照的、工作區裡有的每個檔案；說「找不到／沒定義」前先用 Glob、Grep 找；每個發現寫 `file:line`、報告最後列讀過的檔案；把預載的 `egm-standards` 當額外標準。persona 由 `.claude-plugin/agents/` 的代理要求「Read … before reviewing」，所以每個 Goldfish 都會讀到；代理的 `tools: [Read, Grep, Glob]` 本來就有 Glob、Grep。`synthesizer`、`bootstrap_orchestrator` 不是審查者，不加。
  * **標準送進 Goldfish 自己的定義**：新增 `skills/egm-standards/SKILL.md`（只有一行注入，先 `drawn-line-standard.md`、再 `${CLAUDE_PLUGIN_DATA}/packs/*.md`；標準文字仍只有 `drawn-line-standard.md` 一份），8 個審查者代理（`.claude-plugin/agents/*.md`）的 frontmatter 在 `tools` 後加 `skills: [egm-standards]`。文件依據：<https://code.claude.com/docs/en/sub-agents> 的 frontmatter 表「`skills` … Skills to preload into the subagent's context at startup. The full skill content is injected, not only the description」；「The full content of each listed skill is injected into the subagent's context at startup」；「You can't preload skills that set `disable-model-invocation: true`」（所以這個技能不設它，只設 `user-invocable: false`）；「Each subagent starts with a fresh, isolated context window. It doesn't see your conversation history, the skills you've already invoked, or the files Claude has already read」；<https://code.claude.com/docs/en/plugins-reference> 「Where each variable resolves」：`${CLAUDE_PLUGIN_ROOT}`、`${CLAUDE_PLUGIN_DATA}` 在 skill 和 agent 本文會被換掉。**三種做法的探測**（`claude 2.1.332 -p --plugin-dir`，haiku，暫時外掛和暫時的 `CLAUDE_CONFIG_DIR`，已刪；`/tmp/…/scratchpad/probe3/`）：（A）代理本文只放 `${CLAUDE_PLUGIN_ROOT}`／`${CLAUDE_PLUGIN_DATA}`：路徑有換成絕對路徑，但內容不會進 context，代理自己 `Read` 工作目錄外的檔案被擋（`Permission to use Read has been denied`／`haven't granted it yet`）；（B）代理本文放 `` !`cat …` ``：**不執行**，原樣留在文字裡，內容沒進 context；（C）代理 `skills:` 預載一個有 `` !`cat …` `` 的技能：**可行**，標準檔和 `packs/x.md` 的全文都在代理 context 裡（代理逐字引用 `STDTEXT-7731`、`PACKTEXT-5521` 兩行），不必讀工作目錄外的檔案。用（C）。主 AI 貼內容的第二條路：改成只給「不是登記過的 `egm:egm-*` 代理」的 Goldfish（例如 general-purpose 子代理）用；對登記過的代理，主 AI 不貼、不准摘要或翻譯。原因：兩邊都送會讓每個 Goldfish 的提示多一份同樣的字（`packs/` 可能很大，成本翻倍），而且主 AI 貼的那份正是會被摘要、翻譯的那份。五個 `SKILL.md` 的注入保留（主 AI 自己要看，`egm-lite` 用它）。
  * **巢狀派工**：文件（sub-agents 頁，「Let subagents spawn their own subagents」）寫「By default, a subagent can spawn subagents of its own, up to three layers below the main conversation. At the depth limit, Claude Code withholds the `Agent` tool from every subagent」「set `CLAUDE_CODE_MAX_SUBAGENT_SPAWN_DEPTH` … Set `1` to turn nesting off」。所以 Claude Code **可以**巢狀，但失敗那次的原因查到了：這台機器的環境變數是 `CLAUDE_CODE_MAX_SUBAGENT_SPAWN_DEPTH=1`（巢狀關掉），`egm-synthesizer` 因此沒有 `Agent` 工具；使用者那邊設不設，外掛不知道。因為主 AI 一定有 `Agent`，也因為 Goldfish 的必做步驟現在在自己的定義裡、不靠派工的提示，改成：在 Claude Code，主 AI 自己用 `Agent` 派每個 Goldfish，`egm-synthesizer` 只拿來合併報告；派失敗用同一個提示重派，不縮短。寫在五個 `SKILL.md` 的那一段（「Claude Code dispatch (hardskill addition)」）和 `resources/execution_instructions.md` 那一小節；`docs/claude.md`（上游寫「`egm:egm-synthesizer` may spawn reviewers」）不動，技能的新句子寫明「even where the steps below say to spawn through `egm-synthesizer`」。
  * 和上游的差異：8 個 persona、8 個代理、5 個 `SKILL.md`、`execution_instructions.md` 只加字（0 行刪除對上游）；新增 2 個檔（`drawn-line-standard.md`、`skills/egm-standards/SKILL.md`），出貨共 71 個 = 上游 69 + 2。`tests/unit/test_knowledge_standards.py` 新增 `GoldfishOwnDefinitionTests`（persona 的 Core Mandates、代理的 `skills:`、`egm-standards` 技能的注入和單一來源、派工說法），並更新出貨集合（71）和「差異只有加的區塊」的檢查（變動檔共 5 + 1 + 8 + 8 = 22 個）。實跑驗證（claude 2.1.332，sonnet，同一份 `Project_Structure.md`）：主 AI 直接派 4 個 Goldfish（沒有 `No such tool: Agent`，也沒派 synthesizer）；4 個 Goldfish 的第二則訊息（預載的 `egm-standards`）都含畫線標準全文；4 個都用 Glob／Grep 找、並讀了 `SQL_Design.md`；沒有「檔案找不到」的誤報（0 個 Blocker）。
* **R127c** 第四個改動（使用者在 Windows 桌面應用程式的回報，T24 第 9 項）：`egm-lite` 在對話裡原地打轉、回覆太長。使用者輸入「審核」，審完後 egm-lite 又問要不要「審核」，再輸入就重審同樣的內容，沒完沒了。上游文字的原因：第 5 節 Completion Gate（Spec Review 那一支）寫「`goldfish` / `review` to update and re-review」，沒有修訂也照樣提供；對沒變的清單或 diff 重審，結果一樣；而中文的「審核」也可以是「核准」，使用者想往下走卻觸發重審。做法（只加字、0 行刪除）：`skills/egm-lite/SKILL.md` 在「General Formatting Invariants (All Phases)」最後加一項「Re-Review Guard, Next Step & Brevity (hardskill addition)」，說明它覆蓋第 2B、4、5 節完成關口的說法：（1）再審擋：第二次開 Goldfish（2B 或 4）之前，比對清單或變更內容和上一次審查看到的，沒變就不開 Goldfish，用使用者的語言一句話說沒變，給唯一的下一步（`exec` 或 `checklist`）；（2）每個完成關口只給一個建議的指令和一行理由，其他選項一行，沒變時不提供 `review`／`goldfish`；（3）「審核／審查」有新東西才當 `review`，剛審完沒變時當作要往下走（用建議的指令，或問一次 `exec`／`checklist`）；（4）簡短：聊天先一句話講結論，只列發現或決定和下一步，不重述使用者的話或過程，不跨輪重複說明，協定要求的 BLUF 和標籤照留。`NOTICE` 加「改動四」；`test_knowledge_standards.py` 加 `GUARD_BLOCK`（對上游的差異測試把它當 egm-lite 多出來的一塊）和 `LiteLoopAndBrevityTests`。沒有改第 5 節上游那一行（「goldfish／review to update and re-review」仍在，由新加的一項覆蓋）。
* **R128** 知識標準檔的格式照 EGM 的 document standard（`resources/document_standards/*.md`）：標題；`Core Principle` 一段，寫成「通過的條件是……（passes if…）」；編號的章節；每一條寫成「**名稱**：句子」。檔案語言由使用者決定。
* **R129** 外掛不放任何知識標準檔（Q2、Q3）。把使用者的 Vaeron 規則轉成這個格式是使用者的內容（九 2）；外掛只提供資料夾和做法。
* **R130** EGM 文字的語言：保留上游英文，不翻（九 1，Q29）。判準：使用者用中文說話時，EGM 的聊天回覆和它寫出來的報告都要是中文；英文回覆是 bug，用最小的改動修（例：只在 `execution_instructions.md` 加一句「用使用者說話的語言回覆和寫報告」；T22 先實測再決定要不要加）。

## 七、考慮過的做法

| # | 選的 | 沒選的 | 為什麼 | 依據 |
|---|---|---|---|---|
| A17 | 一個功能一個 plugin，放在同一個市集（R122）；不要的功能用 `claude plugin disable`／`uninstall` 關（R123） | 一個 plugin 加一堆功能開關（設定檔、環境變數） | 使用者要的是用 Claude Code 本來的 plugin 方式開關（Q27）；自己做開關，等於在 plugin 裡再做一套 plugin 管理，也要寫、測、維護 | Q27 |
| A18 | 審核功能改用 Google 的 elephant-goldfish-model 微調（R126、R127），不自己做審核框 | 保留自己寫的審核框（`PreToolUse` 擋存檔、審稿 AI） | 使用者決定整個方向已經跳出審核 AI，不用舊版，只需要微調 EGM（Q26）；EGM 已經有 Goldfish、標準檔格式和測試 | Q26 |
| A19 | 知識標準檔放 egm 外掛的 DATA（`CLAUDE_PLUGIN_DATA/packs/`） | 放 repo；放 memory 的 DATA；放外掛資料夾 | repo 不放使用者的知識（Q2、Q3）；memory 和 egm 要能分開裝；外掛資料夾在更新時整個換掉（規則 8） | Q2、Q3、Q26 |
| A20 | 啟動 Python：exec 形式（`command` ＝ `${user_config.python}`、`args` ＝ `-B` 加腳本）；選項 `python` 標 `required`（`default` `python3` 留著當建議值），每個系統安裝時都要設（macOS、Linux `python3`，Windows `python` 或 `py`）。MCP 和 hook 同一個做法 | ① 直接執行 `run.sh`（舊做法）；② hook 用 shell 形式跑 `run.sh`（Git Bash）；③ `${PYTHON:-python3}` 之類的環境變數預設值；④ 自己做 node 或 .exe 啟動器；⑤ 每個系統一份設定 | ① 使用者實測失敗；② MCP 沒有 shell，做不到同一個做法，而且沒有 Git Bash 時 hook 退到 PowerShell，`run.sh` 也不能跑；③ 文件只在 `.mcp.json` 說明 `${VAR:-default}`，hook 沒有，而且預設值是固定字串，不能依系統；④ 多一個依賴，違反只用 Python 內建；⑤ 文件沒有依系統選設定的寫法，違反規則 5。Python 沒有各系統共通的指令名稱，所以只能讓使用者選一次 | 文件（2026-11-26 讀，`claude --version` 2.1.332）。<https://code.claude.com/docs/en/hooks>「Exec form and shell form」：「**Exec form** runs when `args` is present. Claude Code resolves `command` as an executable on `PATH` and spawns it directly with `args` as the argument vector. There is no shell…」「**Shell form** runs when `args` is absent. The `command` string is passed to a shell: `sh -c` on macOS and Linux, Git Bash on Windows, or PowerShell when Git Bash isn't installed.」「On Windows, exec form requires `command` to resolve to a real executable such as a `.exe`.」；同頁：「Plugin hooks additionally substitute `${user_config.*}` values, in exec form only: the value is substituted into `command` and into each `args` element as a plain string」。<https://code.claude.com/docs/en/plugins-reference>「User configuration」：`userConfig` 欄位有 `type`、`title`、`description`、`default`（「Value used when the user provides nothing」）；「`${user_config.KEY}`: substituted in MCP server config, LSP server config, exec-form hook `args`…」；非敏感值存在 `settings.json` 的 `pluginConfigs`。<https://code.claude.com/docs/en/mcp>：「You can reference an environment variable in a server's `command`, `args`, `env`, `url`, or `headers` value… `${VAR:-default}`」；「Substitution applies to: `stdio` servers: `command`, `args`, `env`」。文件沒寫「依系統選 command」、MCP 的 stdio 在 Windows 怎麼開；`claude plugin validate` 對市集和 `plugins/memory` 通過。Windows 實測（使用者）：直接執行 `.sh` 得到 `%1 is not a valid Win32 application`。**T22 實測（Linux，claude 2.1.332）**：選項沒設時 `userConfig.default` 不會被套用，hook 全部回 `Plugin option "python" isn't set`，所以不能靠 `default`；改標 `required: true`（文件如上）並要求每個系統安裝時帶 `--config`。Windows 新做法還沒在使用者的電腦驗證（T22、十二 1） |
| A21 | 知識標準檔給 Goldfish 的方式：技能載入時用 `!`cat …`` 把內容注入，主 AI 原文貼進每個 Goldfish 的提示；`allowed-tools` 放行 `Read(/${CLAUDE_PLUGIN_DATA}/**)` 和 `Bash(cat *)`（R127） | ① 傳絕對路徑給 Goldfish 讓它自己讀（原做法）；② 主 AI 先 `ls`、`Read` 再貼；③ 叫使用者用 `--add-dir`／`additionalDirectories` 授權資料夾；④ 把知識標準檔放專案資料夾；⑤ 注入用 Python 或 node 腳本讀檔 | ① 實測做不到：資料夾在工作目錄外，主 AI 的 `ls` 被擋，Goldfish 的 Bash 也被拒（子代理繼承主 AI 的工作目錄和權限規則）；② 同樣的限制，Read 也被擋；③ 要使用者設定或每次授權，使用者不要（Q25 的精神：不要一關一關問）；④ 改變設計（知識標準檔是使用者全域的，A19），而且每個專案各放一份；⑤ 要 Python 或 node（egm 沒有依賴，違反規則 5）；Windows 沒有 `cat` 的問題：技能注入在有 Git Bash 時走 bash（有 `cat`），只有 PowerShell 時 `cat` 是 `Get-Content` 的別名，路徑和萬用字元都能用 | 文件和探測實測見 R127（<https://code.claude.com/docs/en/skills>、<https://code.claude.com/docs/en/permissions>、<https://code.claude.com/docs/en/sub-agents>）。Windows 沒驗證（十二 1、T22 第 6 步） |

## 八、風險

| 風險 | 說明 | 處理 |
|---|---|---|
| egm 的成本 | 每個 Goldfish 多讀 `packs/` 底下全部的知識標準檔（R127）；一次審查會開多個 Goldfish，每個都讀一遍，花的是使用者主要額度。實際數字 T22 量 | 使用者的設計：整份讀，不設大小上限、不挑段落（Q1）。成本風險明說，不設上限。知識標準檔太大超過模型視窗時，那個 Goldfish 會失敗，由 EGM 照上游的方式回報 |
| 不往外送 vs 使用 Claude | 背景 AI 用 `claude -p`、egm 的 Goldfish 是 Claude Code 的子代理，內容和知識標準檔會送到使用者自己的 Claude 帳號 | 規則 4 的定義：不送到使用者已用的 Claude 以外的任何地方 | 使用者要知道 |
| 上游 egm 更新不會自動跟 | 固定在一個 commit（R126）；上游修了東西，這裡沒有 | 要跟就手動換 commit、重做 R127 的那一處改動、重跑 T20 的測試 |

## 九、未決

| # | 項目 | 狀態 | 怎麼驗或誰決定 | 決定前的預設 | 擋合併 |
|---|---|---|---|---|---|
| 1 | `egm` 的文字語言：保留上游英文，或翻成繁體中文（規則 2） | **已決定：保留英文，不翻**。使用者：「EGM你可以不用翻譯因為當我講中文他應該也是中文除非我講中文結果他一直回復英文那麼就有問題」（Q29）。判準：使用者用中文說話時，EGM 的聊天回覆和它寫出來的報告都要是中文；不是的話就是 bug，用最小的改動修（T22 檢查） | 使用者（已決定） | 保留英文 | 不擋 |
| 2 | 把使用者的 Vaeron 規則（`RuanLuojie/Vaeron_Assets` 的 `Claude/.claude/roles/vaeron/engineering/*.md`）轉成 EGM 格式的知識標準檔（R128）。這是使用者的內容；外掛只提供 `packs/` 資料夾和做法 | 未決 | 使用者 | 外掛不放任何知識標準檔（R129） | 不擋（T22 用樣本檔驗） |
