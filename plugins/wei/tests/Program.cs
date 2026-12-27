using static Wei.Tests.Desk;

namespace Wei.Tests;

/// <summary>
/// wei 的測試：一項一個方法，全部跑完印出結果，有一項不過結束碼就是 1。給參數就只跑名稱裡有那段字的。
/// 對話那幾項跑的是編好的程式（bin/ 裡的，或 WEI_EXE 指的那一支）；對向量的那幾項沒有 model/model.safetensors 就跳過
/// </summary>
internal static class Program
{
    static int Main(string[] args)
    {
        var tests = new (string Name, bool NeedsModel, Action Run)[]
        {
            ("PLAN 確定了才動工：沒定過的先講給使用者看，他本人回了才動工", false, Planning.NewOneWaitsForTheUser),
            ("PLAN 確定了才動工：他回了、Claude 記下他同意了，兩樣都有才算", false, Planning.AnsweredAndRecorded),
            ("PLAN 確定了才動工：他沒回，Claude 不能自己記", false, Planning.OnlyHisAnswerIsRecorded),
            ("PLAN 確定了才動工：他在問就先回他，他自己講的改動直接做", false, Planning.AskingBackIsAnsweredFirst),
            ("PLAN 確定了才動工：定過的要改，直接做，做完講改了哪一行", false, Planning.SettledChangeIsDoneRightAway),
            ("PLAN 確定了才動工：修成跟 PLAN 一樣，直接做", false, Planning.FixingToMatchIsFree),
            ("PLAN 確定了才動工：這一輪動過程式就不能再改 PLAN", false, Planning.NoPlanChangeAfterCode),
            ("PLAN 確定了才動工：不是使用者本人開始的一輪，確定過的不能改", false, Planning.OnlyTheUserChangesSettled),
            ("PLAN 確定了才動工：排程送進來的話不是使用者講的", false, Planning.ScheduledIsNotTheUser),
            ("PLAN 確定了才動工：一句話兩件事，已經確定的先做完", false, Planning.SettledGoesOnWhileNewWaits),
            ("PLAN 確定了才動工：先談好才存的，存了、記下來就定", false, Planning.AgreedInTalkIsSettledOnSave),
            ("PLAN 確定了才動工：別段對話存的、還沒定的", false, Planning.UnsettledFromAnotherTalk),
            ("PLAN 確定了才動工：在別的專案的對話談定的", false, Planning.SettledInAnotherProjectsTalk),
            ("PLAN 確定了才動工：只有 private 的專案", false, Planning.OnlyPrivateIsTheOuterProject),
            ("PLAN 確定了才動工：他回的時候內容已經不一樣", false, Planning.ChangedMeanwhileIsNotConfirmed),
            ("PLAN 確定了才動工：改回原樣、改名、整個拿掉", false, Planning.PutBackAsBefore),
            ("PLAN 確定了才動工：關掉再開、對話被壓縮", false, Planning.SayingLastsAcrossResume),
            ("PLAN 確定了才動工：試技術、不改檔的指令不擋", false, Planning.TryingAndElsewhereAreFree),
            ("查 PLAN：不寫 PLAN.md、機密不進 public", false, Planning.PlanFilesAndSecretsStayOut),
            ("查 PLAN：專案資料夾搬了家，照樣查得到、做得下去", false, Planning.MovedProject),
            ("查 PLAN：每個專案各自算", false, Planning.EachProjectOnItsOwn),
            ("資料庫：工具", false, Planning.Tools),
            ("資料庫：同時寫", false, Planning.WrittenAtOnce),
            ("資料庫：寫到一半被停掉、檔壞了", false, Planning.StoppedWhileWriting),
            ("資料庫：移除前寫回各專案的 PLAN.md", false, Planning.RemoveWritesBack),
            ("規則：每一條整條交一次", false, Living.EveryRuleOnce),
            ("規則：開著的對話換上這一版", false, Living.LoadedIntoAnOpenTalk),
            ("舊版留下的清掉，別人的不碰", false, Living.CleansOldVersions),
            ("草稿：先存才能結束回覆", false, Living.DraftFirst),
            ("草稿：材料有使用者打的每一句、改過的檔", false, Living.ListensToTheWholeTalk),
            ("wei 自己的檔和工具不跳詢問", false, Living.OwnFilesNeedNoAsking),
            ("風格：只有使用者下指令才能存、刪", false, Living.Styles),
            ("檢查沒做完就停了：講一次", false, Living.StoppedCheck),
            ("同市集的外掛沒啟動：講一次", false, Living.SilentSibling),
            ("移除後，還開著的對話不留東西", false, Living.QuietAfterRemoval),
            ("整理知識在背景做，沒整理成的下次補", true, Living.OrganizesInTheBackground),
            ("宣告、規則檔", false, Living.Declarations),
            ("知識：讀檔前給最像的 5 格、給過不再給、改過再給、壓縮後重新給", true, Knowledge.GiveBeforeFile),
            ("知識：只比這個專案的、共用的、講到名字的；名稱打錯也認得", false, Knowledge.ByProject),
            ("切字跟 Hugging Face 一樣", true, Knowledge.TokensMatch),
            ("向量跟 Hugging Face 一樣", true, Knowledge.VectorsMatch),
            ("關鍵字：兩個字一組、英文數字一段", false, Knowledge.Grams),
            ("使用者自己打的字：拿掉標籤、註解、引用", false, Knowledge.OwnWords),
            ("關鍵字分：照這句話的詞有多少在那一格裡、口頭語不算", false, Knowledge.KeywordScore),
            ("整理：開一格、改口換掉、兩個專案一樣就合成一格", true, Knowledge.PutCells),
            ("整理：不對的、同名的、很像的、PLAN 寫過的都擋下", true, Knowledge.RejectCells),
            ("整理：讀對話、切塊、記住整理到哪", true, Knowledge.OrganizeTranscript),
            ("整理：給背景 AI 看的是相近的格", true, Knowledge.OrganizeNearby),
            ("整理：失敗下次再來、三次就跳過、太長就切小", true, Knowledge.OrganizeFailures),
            ("整理：外掛在整理途中被移除就什麼都不寫", true, Knowledge.OrganizeAfterRemoved),
            ("背景 AI 的輸出", false, Knowledge.WriterOutput),
            ("動作照規則檢查：每一筆規則資料連得到剛好一句，那一句沒改過", false, Checking.EveryRowMeetsOneSentence),
            ("動作照規則檢查：照規則寫的不抓，每一種寫錯都抓到", false, Checking.EveryWrongIsCaught),
            ("動作照規則檢查：收不回來的指令，跑之前交一次，再跑就放行", false, Checking.CommandsAskOnce),
            ("動作照規則檢查：寫錯就退回，改好才能結束", false, Checking.WrongGoesBack),
            ("動作照規則檢查：退回 5 次還沒改好，在回覆裡講", false, Checking.LeftOverIsTold),
            ("動作照規則檢查：git 換的、別的專案的、搬家的不算", false, Checking.OnlyWhatItWrote),
            ("動作照規則檢查：使用者說話、指令沒做成、要問使用者時交那幾句", false, Checking.SentencesAtTheMoment),
            ("程式裡沒有 if、三元、switch、try、and／or", false, Knowledge.NoBranches),
        };
        var chosen = tests.Where(test => args.All(test.Name.Contains)).ToList();
        var lines = new string[chosen.Count];
        var failed = 0;
        Directory.CreateDirectory(Scratch);
        Parallel.For(0, chosen.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, at =>
        {
            var (name, needsModel, run) = chosen[at];
            if (needsModel && !Knowledge.HasModel)
            {
                lines[at] = $"跳過 {name}（沒有 model/model.safetensors）";
                return;
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                run();
                lines[at] = $"過   {name}（{watch.Elapsed.TotalSeconds:0.0} 秒）";
            }
            catch (Exception error)
            {
                Interlocked.Increment(ref failed);
                lines[at] = $"沒過 {name}：{error.Message}\n{error.StackTrace}";
            }
        });
        Console.WriteLine(string.Join("\n", lines));
        for (var at = 0; at < 20 && Directory.Exists(Scratch); at++)
        {
            try { Directory.Delete(Scratch, true); } catch (IOException) { Thread.Sleep(200); } catch (UnauthorizedAccessException) { Unlock(); Thread.Sleep(200); }
        }
        Console.WriteLine(failed == 0 ? $"全部通過（{chosen.Count} 項）" : $"{failed} 項沒過");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>git 的物件檔是唯讀的，Windows 上要先拿掉才刪得掉</summary>
    static void Unlock()
    {
        foreach (var file in Directory.GetFiles(Scratch, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
    }
}
