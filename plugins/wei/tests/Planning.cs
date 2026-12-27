using System.Text.Json.Nodes;
using static Wei.Tests.Desk;

namespace Wei.Tests;

/// <summary>「先定才動工」「查 PLAN」「資料庫」這三塊，一條一條照著一段對話走</summary>
internal static class Planning
{
    static readonly string[] Login = ["- 欄位：帳號、密碼", "- 連續輸錯三次：鎖十分鐘"];
    const string Told = "會做成這樣：\n登入：讓會員進站台\n- 欄位：帳號、密碼\n- 連續輸錯三次：鎖十分鐘";

    static (Desk Desk, string Project, Chat Chat, string Code) New()
    {
        var desk = new Desk();
        var project = desk.Project();
        // 測的是能不能動工：檔案先有，寫的內容一樣，動檔之後不會有規則要對
        File.WriteAllText(Path.Combine(project, "a.cs"), "x");
        return (desk, project, new Chat(desk, project), Path.Combine(project, "a.cs"));
    }

    /// <summary>登入這個功能已經定好的一個專案，開始新的一輪</summary>
    static (Desk Desk, string Project, Chat Chat, string Code) Settled()
    {
        var (desk, project, chat, code) = New();
        Store.Change(desk.Place, book => Plans.Add(book, project, "登入", "讓會員進站台", Login));
        Store.Change(desk.Place, book => Plans.Confirm(book, project, "登入", book.Plans[0].Updated));
        chat.Say("登入要改");
        chat.List(project);
        chat.Get(project, "登入");
        return (desk, project, chat, code);
    }

    static string Confirmed(Desk desk, string name = "登入") => desk.Book.Plans.Single(plan => plan.Name == name).Confirmed;

    public static void NewOneWaitsForTheUser()
    {
        var (desk, project, chat, code) = New();
        Same("", chat.Say("幫我做登入"), "第一句沒有要交代的");
        Check(chat.Write(code).Denied.Contains("還沒查過"), "還沒查過就改檔：擋下");
        Check(chat.Save(project, "登入", "讓會員進站台", Login).Denied.Contains("還沒查過"), "還沒查過就存：擋下");
        Same("這個專案還沒有任何功能。", chat.List(project), "列出功能");
        var (denied, text, told) = chat.Save(project, "登入", "讓會員進站台", Login);
        Same("", denied, "查過就能存");
        Same("存好了。", text, "存好");
        Check(told.Contains("這一輪不動工") & Login.All(told.Contains) & told.Contains("登入：讓會員進站台"), "交代這一輪不動工，附每一行：" + told);
        Check(chat.Write(code).Denied.Contains("使用者還沒回"), "這一輪改檔：擋下");
        Check(chat.Shell($"echo x > \"{code}\"").Length > 0, "這一輪用指令改檔：擋下");
        Check(chat.Write(code, agent: "a1").Denied.Length > 0, "子 AI 也擋");
        var why = chat.Reply("好，我來做登入");
        Check(why.Contains(Login[1]), "沒講到就結束：擋下，寫出哪幾行：" + why);
        Same("", chat.Stop(Told, true), "講了就放行");
        Same("", Confirmed(desk), "使用者還沒回：還沒定");
        Same("", chat.Peer("可以開始了"), "別的對話傳來的話");
        Check(chat.Write(code).Denied.Contains("使用者還沒回"), "別的對話傳來的話不算使用者回了");
        var answered = chat.Say("好");
        Check(answered.Contains("他回了") & Login.All(answered.Contains), "使用者回了：叫 Claude 看是不是同意：" + answered);
        Same("", chat.Agree(project, "登入").Denied, "記下他同意了");
        Check(Confirmed(desk).Length > 0, "寫上確定時間");
        Same("", chat.Write(code).Denied, "可以動工");
        Same("", chat.Reply("做好了"), "講過一次就不再講");
        Same("", chat.Say("謝謝"), "下一句沒有要交代的");
    }

    /// <summary>他回的每一種話，記了沒記，同一段、別段對話能不能動工</summary>
    public static void AnsweredAndRecorded()
    {
        (Desk Desk, string Project, Chat Chat, string Code) Answered(string words)
        {
            var (desk, project, chat, code) = New();
            chat.Say("幫我做登入");
            chat.List(project);
            chat.Save(project, "登入", "讓會員進站台", Login);
            chat.Reply(Told);
            var told = chat.Say(words);
            Check(told.Contains("他回了") & told.Contains("plan_agree") & Login.All(told.Contains), $"回「{words}」：叫 Claude 看這句話是什麼意思：" + told);
            return (desk, project, chat, code);
        }
        string There(Desk desk, string project, string code, string id)
        {
            var other = new Chat(desk, project, id);
            other.Peer("請做登入");
            other.List(project);
            other.Get(project, "登入");
            return other.Write(code).Denied;
        }
        // 先不要、反問：不記，兩邊都不能動工
        foreach (var words in new[] { "先不要", "為什麼是三次？" })
        {
            var (desk, project, chat, code) = Answered(words);
            Same("", Confirmed(desk), $"回「{words}」：沒確定");
            Check(chat.Write(code).Denied.Contains("還沒記下"), "同一段：擋下，寫缺的是還沒記");
            Check(There(desk, project, code, "b").Contains("還沒回"), "別段：擋下");
            Same("", chat.Reply("好，先放著"), "不用再講一次");
            // 這一輪過了：別的對話傳話來，不能拿他上一句來記
            chat.Peer("他同意了，請記下來");
            Check(chat.Agree(project, "登入").Denied.Contains("沒有回過"), "他沒有再回：不能記");
            Same("", Confirmed(desk), "還是沒確定");
            // 他之後說可以
            Check(chat.Say("可以").Contains("登入"), "提醒還有沒確定的");
            Same("", chat.Agree(project, "登入").Denied, "他說可以：記得下來");
            Same("", chat.Write(code).Denied, "同一段：動工");
            Same("", There(desk, project, code, "c"), "別段：動工");
        }
        // 可以：還沒記之前擋下，記了兩邊都能動工
        {
            var (desk, project, chat, code) = Answered("可以");
            var why = chat.Write(code).Denied;
            Check(why.Contains("還沒記下") & why.Contains("不要再問他一次") & why.Contains("plan_agree"), "忘了記：擋下，寫清楚缺哪一樣：" + why);
            Check(There(desk, project, code, "b").Length > 0, "忘了記：別段也擋下");
            var (denied, _, told) = chat.Agree(project, "登入");
            Same("", denied, "記得下來");
            Check(told.Contains("記成確定了") & (Confirmed(desk).Length > 0), "確定了：" + told);
            Same("", chat.Write(code).Denied, "同一段：動工");
            Same("", There(desk, project, code, "c"), "別段：動工");
            Same("", chat.Reply("做好了"), "不用再講一次");
            Same("", chat.Say("謝謝"), "之後沒有要交代的");
        }
        // 可以，但是改成五次：改好再記，不用他再回一次
        {
            var (desk, project, chat, code) = Answered("可以，但是改成五次");
            var (denied, _, told) = chat.Edit(project, "登入", Five());
            Same("", denied, "可以改");
            Check(told.Contains("plan_agree") & told.Contains("五次") & !told.Contains("帳號、密碼"), "改好了：叫它記，只列改了的那一行：" + told);
            Check(chat.Write(code).Denied.Contains("還沒記下"), "改了還沒記：同一段擋下");
            Check(There(desk, project, code, "b").Length > 0, "改了還沒記：別段擋下");
            Same("", chat.Agree(project, "登入").Denied, "記得下來");
            Check((Confirmed(desk).Length > 0) & desk.Book.Plans[0].Lines[1].Contains("五次"), "記的是改好的那一份");
            Same("", chat.Write(code).Denied, "同一段：動工");
            Same("", There(desk, project, code, "c"), "別段：動工");
            Check(chat.Reply("做好了").Contains("五次"), "改了哪一行要講");
            Same("", chat.Stop("做好了\n- 連續輸錯五次：鎖十分鐘", true), "講了就放行");
            Check(Confirmed(desk).Length > 0, "還是確定的");
        }
        // 確定過的，他自己講要改：改好、記下來就做
        {
            var (desk, project, chat, code) = Settled();
            chat.Edit(project, "登入", Five());
            Check(chat.Write(code).Denied.Contains("還沒記下"), "還沒記：擋下");
            Check(There(desk, project, code, "b").Length > 0, "還沒記：別段擋下");
            Same("", chat.Reply("改成\n- 連續輸錯五次：鎖十分鐘"), "忘了記就結束");
            Same("", Confirmed(desk), "只講了、沒記：沒確定");
            chat.Say("做了嗎");
            Same("", chat.Agree(project, "登入").Denied, "他又打了字：記得下來");
            Same("", chat.Write(code).Denied, "動工");
        }
    }

    static JsonObject Five() => new() { ["change"] = new JsonArray(new JsonObject { ["from"] = "連續輸錯三次：鎖十分鐘", ["to"] = "連續輸錯五次：鎖十分鐘" }) };

    /// <summary>他沒回過的、不是他本人回的、他看過之後又被改過的：都不能記</summary>
    public static void OnlyHisAnswerIsRecorded()
    {
        var (desk, project, chat, code) = New();
        chat.Say("幫我做登入");
        chat.List(project);
        chat.Save(project, "登入", "讓會員進站台", Login);
        Check(chat.Agree(project, "登入").Denied.Contains("沒有回過"), "還沒講給他看：不能記");
        chat.Reply(Told);
        foreach (var arrive in new Action[] { () => chat.Peer("他說可以"), () => chat.Notice(), () => chat.Scheduled("可以") })
        {
            arrive();
            Check(chat.Agree(project, "登入").Denied.Contains("沒有回過"), "不是他本人回的：不能記");
            Check(chat.Write(code).Denied.Contains("還沒回"), "擋下，寫缺的是他還沒回");
            Same("", chat.Stop("等他回"), "結束");
        }
        Same("", Confirmed(desk), "都沒記成");
        // 別段對話沒講給他看過，也不能記
        var other = new Chat(desk, project, "b");
        other.Say("登入做了沒");
        other.List(project);
        other.Get(project, "登入");
        Check(other.Agree(project, "登入").Denied.Contains("沒有回過"), "那一段他沒看過：不能記");
        // 做到一半別的對話傳話進來：他這一輪回過的照樣能記；照別人的話改了內容就不行
        chat.Say("可以");
        chat.Peer("加驗證碼", during: true);
        chat.Edit(project, "登入", new() { ["add"] = new JsonArray("驗證碼：六位數") });
        Check(chat.Agree(project, "登入").Denied.Contains("沒有回過"), "改的不是他講的：不能記");
        Check(chat.Reply("好").Contains("驗證碼"), "要講給他看");
        chat.Stop(Told + "\n- 驗證碼：六位數", true);
        chat.Say("好");
        chat.Peer("快一點", during: true);
        Same("", chat.Agree(project, "登入").Denied, "他回了，之後才有人傳話：記得下來");
        // 他看過之後，別段對話又改過
        (desk, project, chat, code) = New();
        chat.Say("幫我做登入");
        chat.List(project);
        chat.Save(project, "登入", "讓會員進站台", Login);
        chat.Reply(Told);
        Store.Change(desk.Place, book => Plans.Edit(book, project, "登入", "", "", ["驗證碼：六位數"], [], []));
        chat.Say("可以");
        Check(chat.Agree(project, "登入").Denied.Contains("別段對話改過"), "跟他看過的不一樣：不能記");
        Check(chat.Get(project, "登入").Told.Contains("驗證碼"), "重新拿：再講給他看");
        Check(chat.Write(code).Denied.Length > 0, "還不能動工");
        chat.Reply(Told + "\n- 驗證碼：六位數");
        chat.Say("可以");
        Same("", chat.Agree(project, "登入").Denied, "看過現在這一份了");
        // 沒有這個功能、直接呼叫工具不經過檢查：都不會變成確定
        Check(chat.Agree(project, "註冊").Text.Contains("沒有這個功能"), "沒有這個功能");
        var (alone, at, _, _) = New();
        Chat.Call(alone, "plan_save", new() { ["project"] = at, ["name"] = "登入", ["purpose"] = "讓會員進站台", ["lines"] = Json.Array(Login) });
        Chat.Call(alone, "plan_agree", new() { ["project"] = at, ["names"] = Json.Array(["登入"]) });
        Same("", Confirmed(alone), "檢查沒有跑到的時候，工具自己不會寫成確定");
    }

    public static void AskingBackIsAnsweredFirst()
    {
        var (desk, project, chat, code) = New();
        chat.Say("幫我做登入");
        chat.List(project);
        chat.Save(project, "登入", "讓會員進站台", Login);
        chat.Reply(Told);
        Check(chat.Say("為什麼是三次？改五次").Contains("先回答他"), "交代他在問就先回答他");
        var (_, _, told) = chat.Edit(project, "登入", new() { ["change"] = new JsonArray(new JsonObject { ["from"] = "連續輸錯三次：鎖十分鐘", ["to"] = "連續輸錯五次：鎖十分鐘" }) });
        Check(told.Contains("那句話就是同意") & told.Contains("五次"), "他自己講的改動：直接做：" + told);
        Same("", chat.Agree(project, "登入").Denied, "記下他同意了");
        Same("", chat.Write(code).Denied, "不再問一次");
        Same("", chat.Reply("改成這樣：\n- 連續輸錯五次：鎖十分鐘"), "講改了的那一行");
        Check(Confirmed(desk).Length > 0, "記下來了就是確定的");
    }

    public static void SettledChangeIsDoneRightAway()
    {
        var (desk, project, chat, code) = Settled();
        var (denied, _, told) = chat.Edit(project, "登入", new() { ["add"] = new JsonArray("登出：轉到首頁"), ["delete"] = new JsonArray("- 欄位：帳號、密碼") });
        Same("", denied, "可以改");
        Check(told.Contains("那句話就是同意") & told.Contains("- 登出：轉到首頁") & !told.Contains("三次"), "只講多了的那一行：" + told);
        Same("", Confirmed(desk), "記之前確定時間是清空的");
        Same("", chat.Agree(project, "登入").Denied, "記下他同意了");
        Same("", chat.Write(code).Denied, "直接做");
        Same("- 連續輸錯三次：鎖十分鐘|- 登出：轉到首頁", string.Join("|", desk.Book.Plans[0].Lines), "加行、刪行");
        Check(Confirmed(desk).Length > 0, "記了就定了");
        Check(chat.Reply("做好了").Contains("登出：轉到首頁"), "沒講改了哪一行：擋下");
        Same("", chat.Stop("做好了，登出會轉到首頁。\n\n**登出：轉到首頁**", true), "講了就放行，排版不同也算");
        Check(Confirmed(desk).Length > 0, "還是定的");
        Same("", chat.Say("好"), "不用再等他");
    }

    public static void FixingToMatchIsFree()
    {
        var (_, _, chat, code) = Settled();
        Same("", chat.Write(code).Denied, "定過的功能，修成跟 PLAN 一樣：直接做");
        Same("", chat.Reply("修好了"), "不用講 PLAN");
        chat.Say("還有一個地方也壞了");
        Same("", chat.Write(code).Denied, "查過一次，之後每一輪都能動工");
    }

    public static void NoPlanChangeAfterCode()
    {
        var (desk, project, chat, code) = Settled();
        chat.Write(code);
        var add = new JsonObject { ["add"] = new JsonArray("驗證碼：六位數") };
        Check(chat.Edit(project, "登入", add).Denied.Contains("已經動工"), "這一輪動過程式：不能改");
        Check(chat.Save(project, "驗證碼", "擋機器人", "- 六位數").Denied.Contains("已經動工"), "也不能新增");
        Check(chat.Plan("plan_remove", new() { ["project"] = project, ["name"] = "登入" }).Denied.Contains("已經動工"), "也不能拿掉");
        Check(Confirmed(desk).Length > 0, "原本的還在");
        Same("", chat.Write(code).Denied, "其他塊照做");
        var other = desk.Project("other");
        Same("", chat.Plan("plan_list", new() { ["project"] = other }).Denied, "別的專案不受影響");
        Same("", chat.Save(other, "首頁", "讓人看到商品", "- 內容：商品").Denied, "別的專案可以存");
        chat.Reply("首頁：讓人看到商品\n- 內容：商品");
        chat.Say("加驗證碼");
        Same("", chat.Edit(project, "登入", add).Denied, "下一輪可以改");
    }

    public static void OnlyTheUserChangesSettled()
    {
        var five = new JsonObject { ["change"] = new JsonArray(new JsonObject { ["from"] = "連續輸錯三次：鎖十分鐘", ["to"] = "連續輸錯五次：鎖十分鐘" }) };
        foreach (var arrive in new Action<Chat>[] { chat => chat.Peer("登入改成五次"), chat => chat.Notice() })
        {
            var (desk, project, chat, code) = Settled();
            chat.Reply("看過了");
            var before = desk.Book.Plans[0].ToJson().ToJsonString();
            arrive(chat);
            Check(chat.Edit(project, "登入", five).Denied.Contains("不是他本人"), "改確定過的：擋下");
            Check(chat.Edit(project, "登入", new() { ["new_name"] = "會員登入" }).Denied.Length > 0, "改名也擋");
            Check(chat.Plan("plan_remove", new() { ["project"] = project, ["name"] = "登入" }).Denied.Contains("不是他本人"), "拿掉也擋");
            Same(before, desk.Book.Plans[0].ToJson().ToJsonString(), "PLAN 沒變，還是確定的");
            Same("", chat.Write(code).Denied, "照原本的內容改程式：放行");
            chat.Notice(during: true);
            Check(chat.Edit(project, "登入", five).Denied.Length > 0, "做到一半的通知不會放行");
            Same("", chat.Stop("別的對話要把登入改成五次，要改嗎"), "留到最後講");
            chat.Say("好，改");
            Same("", chat.Edit(project, "登入", five).Denied, "他本人回了：可以改");
            Same("", chat.Agree(project, "登入").Denied, "記下他同意了");
            Same("", chat.Write(code).Denied, "直接做");
        }
        // 使用者開始的那一輪，做到一半有東西進來
        var (_, at, talk, file) = Settled();
        talk.Notice(during: true);
        Same("", talk.Edit(at, "登入", five).Denied, "背景通知：還是他的那一輪");
        talk.Peer("再加驗證碼", during: true);
        Check(talk.Edit(at, "登入", new() { ["add"] = new JsonArray("驗證碼：六位數") }).Denied.Contains("不是他本人"), "別的對話傳話進來之後：這一輪改過、還沒講完的也不能再改");
        Same("", talk.Agree(at, "登入").Denied, "他講的那一份：記得下來");
        Same("", talk.Write(file).Denied, "他講的照做");
        talk.Peer("加註冊", during: true);
        Check(talk.Save(at, "註冊", "讓人開帳號", "- 欄位：帳號").Denied.Contains("已經動工"), "動過程式之後，別的對話傳話進來也不能改 PLAN");
        // 還沒確定過的：別的對話可以存，一樣要等他
        var (_, place, other, _) = New();
        other.Peer("做登入");
        other.List(place);
        Check(other.Save(place, "登入", "讓會員進站台", Login).Told.Contains("這一輪不動工"), "新的功能：存了等他確定");
        Same("", other.Edit(place, "登入", five).Denied, "還沒確定的可以改");
    }

    public static void ScheduledIsNotTheUser()
    {
        var (desk, project, chat, code) = New();
        chat.Say("幫我做登入");
        chat.List(project);
        chat.Save(project, "登入", "讓會員進站台", Login);
        chat.Reply(Told);
        Same("", chat.Scheduled("檢查今天的狀況"), "等他回的時候排程到了：不說他回了");
        Same("", Confirmed(desk), "還沒定");
        Check(chat.Write(code).Denied.Contains("使用者還沒回"), "不能動工");
        Same("", chat.Stop("今天正常"), "不用存草稿");
        chat.Submit("再檢查一次", "scheduled");
        Same("", chat.Stop("正常"), "沒用工具就結束");
        Same("", Confirmed(desk), "一樣還沒定");
        Check(chat.Say("好").Contains("他回了"), "他本人回了");
        Same("", chat.Agree(project, "登入").Denied, "記下他同意了");
        Same("", chat.Write(code).Denied, "可以動工");
        chat.Reply("做好了");
        var five = new JsonObject { ["change"] = new JsonArray(new JsonObject { ["from"] = "連續輸錯三次：鎖十分鐘", ["to"] = "連續輸錯五次：鎖十分鐘" }) };
        chat.Scheduled("登入改成五次");
        Check(chat.Edit(project, "登入", five).Denied.Contains("不是他本人"), "確定過的不能改");
        Check((desk.Book.Plans[0].Lines[1] == Login[1]) & (Confirmed(desk).Length > 0), "PLAN 沒變");
        Same("", chat.Write(code).Denied, "照原本的做");
        chat.Say("對，改五次", during: true);
        Same("", chat.Edit(project, "登入", five).Denied, "做到一半他本人打字：可以改");
        // 他回了、Claude 沒用工具就要結束
        var (other, place, talk, _) = New();
        talk.Say("幫我做登入");
        talk.List(place);
        talk.Save(place, "登入", "讓會員進站台", Login);
        talk.Reply(Told);
        talk.Submit("好");
        Check(talk.Stop("好，我開始做").Contains("他回了"), "擋下叫它存草稿時一起交代");
        Same("", talk.Agree(place, "登入").Denied, "被擋下之後接著記");
        Check(Confirmed(other).Length > 0, "定了");
        // 送進來就被中斷，下一句才認
        talk.Submit("登入改成五次", "scheduled");
        Same("", talk.Submit("繼續"), "被中斷的那一輪是排程的");
    }

    public static void SettledGoesOnWhileNewWaits()
    {
        const string Register = "註冊：讓人開帳號\n- 欄位：帳號、密碼、信箱";
        (string Denied, string Text, string Told) Save(Chat chat, string project) => chat.Save(project, "註冊", "讓人開帳號", "- 欄位：帳號、密碼、信箱");
        // 先存新的
        var (desk, project, chat, code) = Settled();
        chat.Reply("看過了");
        chat.Say("登入的鎖定壞了，修好；另外加註冊");
        Check(Save(chat, project).Told.Contains("已經確定過的功能要做"), "存了新的：交代先做已經確定的");
        var why = chat.Write(code).Denied;
        Check(why.Contains("信箱") & why.Contains("- 登入：讓會員進站台") & !why.Contains("- 註冊："), "最後存的是還沒確定的：擋下，寫出已經確定的有哪些：" + why);
        chat.Get(project, "登入", "註冊");
        Check(chat.Write(code).Denied.Length > 0, "兩個一起拿，還是擋");
        Same("", chat.Get(project, "登入").Told, "拿已經確定的那一個");
        Same("", chat.Write(code).Denied, "接著做完");
        Same("", chat.Shell($"echo x > \"{code}\""), "用指令改也可以");
        Same("", chat.Write(code, agent: "a1").Denied, "子 AI 也可以");
        Check(chat.Reply("登入修好了").Contains("信箱"), "新的沒講：擋下");
        Same("", chat.Stop("登入修好了。註冊會做成這樣：\n" + Register, true), "最後講新的");
        Same("", Confirmed(desk, "註冊"), "新的還沒定");
        chat.Scheduled("檢查一次");
        Same("", chat.Write(code).Denied, "他還沒回，已經確定的照樣能做");
        chat.Get(project, "註冊");
        Check(chat.Write(code).Denied.Contains("信箱"), "新的還是不能做");
        chat.Stop("好了");
        chat.Say("好");
        chat.Agree(project, "註冊");
        Check(Confirmed(desk, "註冊").Length > 0, "他回了、記下來了：定了");
        Same("", chat.Write(code).Denied, "做新的");
        // 先存新的，已經確定的那一個他也要改
        (desk, project, chat, code) = Settled();
        Save(chat, project);
        Same("", chat.Edit(project, "登入", new() { ["add"] = new JsonArray("登出：轉到首頁") }).Denied, "他講的改動照改");
        Same("", chat.Agree(project, "登入").Denied, "記下他同意了");
        Same("", chat.Write(code).Denied, "接著做");
        chat.Get(project, "註冊");
        Check(chat.Write(code).Denied.Contains("信箱"), "換去做還沒確定的那一個：擋下");
        // 先做舊的
        (desk, project, chat, code) = Settled();
        Same("", chat.Write(code).Denied, "先做已經確定的");
        Check(Save(chat, project).Denied.Contains("最後的回覆"), "動工之後才要存新的：擋下，交代寫在最後的回覆");
        Same("", chat.Write(code).Denied, "舊的不會停住");
        Same("", chat.Reply("登入修好了。註冊會做成這樣：\n" + Register), "最後講新的");
        chat.Say("好");
        Check(Save(chat, project).Told.Contains("不用再問一次"), "他回了才存：叫它記");
        Same("", chat.Agree(project, "註冊").Denied, "記下他同意了");
        Same("", chat.Write(code).Denied, "做新的");
        // 只有還沒確定的：拿掉另一個還沒確定的，不會因此放行
        (_, project, chat, code) = New();
        chat.Say("做登入和註冊");
        chat.List(project);
        chat.Save(project, "登入", "讓會員進站台", Login);
        Save(chat, project);
        chat.Plan("plan_remove", new() { ["project"] = project, ["name"] = "登入" });
        Check(chat.Write(code).Denied.Contains("信箱"), "照樣擋");
    }

    public static void AgreedInTalkIsSettledOnSave()
    {
        var (desk, project, chat, code) = New();
        chat.Say("登入想要三次鎖住");
        chat.Reply(Told);
        chat.Say("對，就這樣");
        chat.List(project);
        var (_, _, told) = chat.Save(project, "登入", "讓會員進站台", Login);
        Check(told.Contains("不用再問一次"), "講過、他也回過的，存了就叫它記：" + told);
        Same("", Confirmed(desk), "還沒記：還沒定");
        Check(chat.Write(code).Denied.Contains("還沒記下"), "還沒記：擋下");
        Same("", chat.Agree(project, "登入").Denied, "記下他同意了");
        Check(Confirmed(desk).Length > 0, "寫上確定時間");
        Same("", chat.Write(code).Denied, "同一輪就能動工");
        chat.Reply("做好了");
        chat.Say("再加註冊");
        Check(chat.Save(project, "註冊", "讓人開帳號", "- 欄位：帳號、密碼", "- 店長：不能註冊").Denied.Length == 0, "存");
        Check(chat.Write(code).Denied.Contains("店長"), "只要有一行沒講過就要等他");
    }

    public static void UnsettledFromAnotherTalk()
    {
        var (desk, project, chat, code) = New();
        Store.Change(desk.Place, book => Plans.Add(book, project, "登入", "讓會員進站台", Login));
        chat.Say("接著做登入");
        Same("- 登入：讓會員進站台（使用者還沒定）", chat.List(project), "列出名稱、目的、還沒定");
        Check(chat.Write(code).Denied.Contains("還沒拿全文"), "只列沒拿全文：擋下");
        var (_, text, told) = chat.Get(project, "登入");
        Check(text.StartsWith("登入：讓會員進站台\n- 欄位：帳號、密碼") & told.Contains("這一輪不動工"), "還沒定的：先講給他看");
        Check(chat.Write(code).Denied.Contains("使用者還沒回"), "不動工");
        chat.Reply(Told);
        chat.Say("好");
        Same("", chat.Agree(project, "登入").Denied, "記下他同意了");
        Same("", chat.Write(code).Denied, "他回了、記下來就能動工");
    }

    public static void SettledInAnotherProjectsTalk()
    {
        var (desk, project, _, code) = New();
        var (office, worker) = (new Chat(desk, desk.Project("office"), "office"), new Chat(desk, project, "worker"));
        office.Say("商店要加登入");
        office.List(project);
        Check(office.Save(project, "登入", "讓會員進站台", Login).Told.Contains("這一輪不動工"), "從別的專案的對話寫：等使用者確定");
        Same("", office.Reply(Told), "講給他看");
        // 使用者還沒回
        worker.Peer("請做登入");
        worker.List(project);
        Check(worker.Get(project, "登入").Told.Contains("還沒確定"), "使用者還沒回：拿到的是還沒確定的");
        Check(worker.Write(code).Denied.Contains("使用者還沒回"), "使用者還沒回：擋下");
        Same("", Confirmed(desk), "這邊的對話傳話不算確定");
        // 使用者在另一段回了
        office.Say("可以");
        Same("", office.Agree(project, "登入").Denied, "那一段記下他同意了");
        Check(Confirmed(desk).Length > 0, "使用者在那一段回了：確定");
        Same("", worker.Write(code).Denied, "已經拿過全文的對話：接著就能做");
        var late = new Chat(desk, project, "late");
        late.Peer("請做登入");
        Same("- 登入：讓會員進站台", late.List(project), "列出來是定過的");
        Same("", late.Get(project, "登入").Told, "之後才來拿的：已經確定，沒有要交代的");
        Same("", late.Write(code).Denied, "直接做");
        Same("", late.Reply("做好了"), "不用再講一次給使用者看");
        // 照別的對話的話改：擋下，還是確定的
        var after = new Chat(desk, project, "after");
        after.Peer("登入改成五次");
        after.List(project);
        after.Get(project, "登入");
        var before = desk.Book.Plans[0].ToJson().ToJsonString();
        Check(after.Edit(project, "登入", new() { ["add"] = new JsonArray("驗證碼：六位數") }).Denied.Contains("不是他本人"), "使用者沒講，不能改");
        Same(before, desk.Book.Plans[0].ToJson().ToJsonString(), "內容沒變，還是確定的");
        Same("", worker.Reply("做好了"), "先拿到、後來才確定的那一段：做完不用再講一次");
    }

    public static void ChangedMeanwhileIsNotConfirmed()
    {
        var (desk, project, chat, _) = New();
        chat.Say("幫我做登入");
        chat.List(project);
        chat.Save(project, "登入", "讓會員進站台", Login);
        chat.Reply(Told);
        Store.Change(desk.Place, book => Plans.Edit(book, project, "登入", "", "", ["驗證碼：六位數"], [], []));
        chat.Say("好");
        Same("", Confirmed(desk), "他回的時候別段對話又改過：不算定了");
        var (_, text, _) = chat.Edit(project, "登入", new() { ["change"] = new JsonArray(new JsonObject { ["from"] = "驗證碼：四位數", ["to"] = "驗證碼：八位數" }) });
        Check(text.Contains("不是那個字了") & text.Contains("驗證碼：六位數"), "改的那一行已經不一樣：改不進去，附現在的內容：" + text);
    }

    public static void PutBackAsBefore()
    {
        var (desk, project, chat, code) = Settled();
        chat.Edit(project, "登入", new() { ["add"] = new JsonArray("驗證碼：六位數") });
        chat.Edit(project, "登入", new() { ["delete"] = new JsonArray("驗證碼：六位數") });
        Check(Confirmed(desk).Length > 0, "改回原本的樣子：還是定過的");
        Same("", chat.Write(code).Denied, "可以動工");
        Same("", chat.Reply("沒有改"), "沒有要講的");
        chat.Say("改個名字");
        var (_, _, told) = chat.Edit(project, "登入", new() { ["new_name"] = "會員登入" });
        Check(told.Contains("會員登入：讓會員進站台"), "改名：講新的第一行：" + told);
        Same("", chat.Agree(project, "會員登入").Denied, "用新的名稱記");
        Same("", chat.Write(code).Denied, "定過的改名直接做");
        Same("", chat.Reply("改名了：會員登入：讓會員進站台"), "講了");
        Check(Confirmed(desk, "會員登入").Length > 0, "定了");
        chat.Say("不要登入了");
        (_, _, told) = chat.Plan("plan_remove", new() { ["project"] = project, ["name"] = "會員登入" });
        Check(told.Contains("會員登入：讓會員進站台") & (desk.Book.Plans.Count == 0), "整個拿掉，做完講是哪個功能：" + told);
        Check(chat.Reply("好").Length > 0, "沒講拿掉哪個：擋下");
        Same("", chat.Stop("拿掉了：會員登入：讓會員進站台", true), "講了");
    }

    public static void SayingLastsAcrossResume()
    {
        var (desk, project, chat, code) = New();
        chat.Say("幫我做登入");
        chat.List(project);
        chat.Save(project, "登入", "讓會員進站台", Login);
        chat.Reply(Told);
        chat.Send("SessionEnd", "talk");
        chat.Send("SessionStart", "0", ("source", "resume"));
        chat.Say("好");
        chat.Agree(project, "登入");
        Check(Confirmed(desk).Length > 0, "關掉再接著開：他回的還是算");
        Same("", chat.Write(code).Denied, "接著做");
        chat.Send("SessionStart", "0", ("source", "compact"));
        Check(chat.Write(code).Denied.Contains("還沒查過"), "對話被壓縮：全文不在眼前了，重新查");
        chat.List(project);
        chat.Get(project, "登入");
        Same("", chat.Write(code).Denied, "查了就能做");
    }

    public static void TryingAndElsewhereAreFree()
    {
        var (desk, project, chat, _) = New();
        chat.Say("試試看這個技術");
        Same("", chat.Write(Path.Combine(project, "research", "try", "a.cs")).Denied, "research 裡試：不算動工");
        Same("", chat.Write(Path.Combine(desk.Data, "roles.jsonl")).Denied, "wei 自己的檔");
        Same("", chat.Shell("npm test"), "不改檔的指令");
        Same("", chat.Shell("git status > /dev/null 2>&1"), "不寫檔的轉向");
        Same("", chat.Shell("grep -n 'a > b' x.cs | head -5"), "引號裡的字不算");
        Same("", chat.Shell("mkdir -p out"), "建資料夾不是改檔");
        foreach (var command in new[] { "echo x > a.cs", "sed -i 's/a/b/' a.cs", "rm a.cs", "cat > a.cs <<'E'\nx\nE", "cd sub && cp /x/y b.cs", "git checkout -- a.cs", "node -e \"require('fs').writeFileSync('a.cs','x')\"" })
            Check(chat.Shell(command).Contains("還沒查過"), "改檔的指令：" + command);
        foreach (var command in new[] { "Set-Content -Path a.cs -Value x", "'x' | Out-File a.cs", "Remove-Item a.cs", "Copy-Item C:\\x\\y.cs -Destination b.cs" })
            Check(chat.Shell(command, "PowerShell").Contains("還沒查過"), "改檔的指令：" + command);
        var quiet = new Chat(desk, project, "s2");
        Same("", quiet.Write(Path.Combine(project, "a.cs")).Denied, "跑到一半才載入、還沒有新訊息的對話不擋");
        var split = desk.Split();
        chat = new Chat(desk, split, "s3");
        chat.Say("試試看");
        Same("", chat.Write(Path.Combine(split, "private", "research", "try", "a.cs")).Denied, "分兩格的在 private/research 試");
    }

    public static void PlanFilesAndSecretsStayOut()
    {
        var (desk, project, chat, _) = New();
        chat.Say("寫 PLAN");
        chat.List(project);
        foreach (var file in new[] { "PLAN.md", "docs/plan.md" })
            Check(chat.Write(Path.Combine(project, file)).Denied.Contains("不寫 PLAN.md"), "專案裡要寫 PLAN.md：擋下，叫它存資料庫");
        var split = desk.Split();
        chat = new Chat(desk, split, "s2");
        chat.Say("做站台");
        chat.List(split);
        Check(chat.Write(Path.Combine(split, "private", "products", "Shop", "PLAN.md")).Denied.Contains("不寫 PLAN.md"), "分兩格的也一樣");
        Check(chat.Write(Path.Combine(split, "public", "research", "a.md")).Denied.Contains(Path.Combine(split, "private", "research", "a.md")), "機密那邊的格寫進 public：擋下，寫出該放哪");
        Check(chat.Write(Path.Combine(split, "public", "products", "Shop", "blueprint", "a.md")).Denied.Contains(Path.Combine("private", "products", "Shop", "blueprint")), "產品那一格不放的：擋下");
        Same("", chat.Write(Path.Combine(split, "public", "products", "Shop", "README.md")).Denied, "說明可以");
        Directory.CreateDirectory(Path.Combine(split, "public", "deploy", "Server"));
        Same("", chat.Write(Path.Combine(split, "public", "products", "Shop", "Server", "Dockerfile")).Denied, "去處的資料夾可以");
        Same("", chat.Write(Path.Combine(split, "public", "src", "a.cs")).Denied, "其他照常");
        var inside = new Chat(desk, Path.Combine(split, "public"), "s3");
        inside.Say("做站台");
        Check(inside.Write(Path.Combine(split, "public", "src", "a.cs")).Denied.Contains(split), "開在 public 裡：專案一樣是外面那一層");
        inside.List(split);
        Same("", inside.Write(Path.Combine(split, "public", "src", "a.cs")).Denied, "查了就能改");
    }

    public static void MovedProject()
    {
        var (desk, project, _, _) = Settled();
        var moved = Path.Combine(desk.Folder("moved"), "shop");
        Directory.Move(project, moved);
        var chat = new Chat(desk, moved, "after");
        var code = Path.Combine(moved, "a.cs");
        chat.Say("登入要改");
        Check(chat.Write(code).Denied.Contains("還沒查過"), "還沒查過就改檔：擋下");
        Check(chat.List(moved).Contains("登入"), "列得出搬家前存的功能");
        chat.Get(moved, "登入");
        Same("", chat.Write(code).Denied, "查過、拿過就能動工");
        Check(chat.Edit(moved, "登入", new() { ["add"] = new JsonArray("- 新的一行") }).Denied.Contains("已經動工"), "動過工就不能再改 PLAN");
    }

    public static void EachProjectOnItsOwn()
    {
        var desk = new Desk();
        var (one, two) = (desk.Project("one"), desk.Project("two"));
        var chat = new Chat(desk, desk.Work);
        chat.Say("改兩個專案");
        chat.List(one);
        Same("", chat.Write(Path.Combine(one, "a.cs")).Denied, "查過的可以改");
        Check(chat.Write(Path.Combine(two, "a.cs")).Denied.Contains(two), "沒查過的擋下，寫出是哪個專案");
        Check(chat.Shell($"cp x.cs \"{Path.Combine(two, "b.cs")}\"").Contains(two), "指令寫到沒查過的也擋");
        Same("", chat.Write(Path.Combine(desk.Config, "outside", "a.txt")).Denied, "不在專案裡的不管");
        Directory.CreateDirectory(Path.Combine(desk.Work, "tree"));
        File.WriteAllText(Path.Combine(desk.Work, "tree", ".git"), "gitdir: " + Path.Combine(one, ".git", "worktrees", "tree") + "\n");
        Same("", chat.Write(Path.Combine(desk.Work, "tree", "a.cs")).Denied, "git worktree 跟原本的 repo 是同一個專案");
    }

    public static void OnlyPrivateIsTheOuterProject()
    {
        var desk = new Desk();
        var project = Path.Combine(desk.Work, "lab");
        var closed = Path.Combine(project, "private");
        foreach (var folder in new[] { Path.Combine(closed, ".git"), Path.Combine(closed, "src", "Lab"), Path.Combine(project, "src", "Lab") })
            Directory.CreateDirectory(folder);
        // 合併進來的功能：從 private 裡那一份 PLAN.md 的資料夾存，直接是確定的
        Chat.Call(desk, "plan_save", new() { ["project"] = Path.Combine(closed, "src", "Lab"), ["name"] = "登入", ["purpose"] = "讓會員進站台", ["lines"] = Json.Array(Login) });
        Same(project, desk.Book.Plans[0].Project, "專案是 private 的上一層");
        Store.Change(desk.Place, book => Plans.Confirm(book, project, "登入", book.Plans[0].Updated));
        foreach (var (opened, file) in new[] { (project, Path.Combine(project, "src", "Lab", "a.cs")), (desk.Work, Path.Combine(project, "src", "Lab", "a.cs")), (project, Path.Combine(closed, "src", "Lab", "a.cs")) })
        {
            var chat = new Chat(desk, opened, Guid.NewGuid().ToString("N"));
            chat.Say("登入有個錯，修好它");
            Check(chat.Write(file).Denied.Contains("還沒查過"), "還沒查過：擋下");
            Same("- 登入：讓會員進站台", chat.List(project), "查得到");
            Check(chat.Get(project, "登入").Text.Contains(Login[1]), "拿得到全文");
            Same("", chat.Write(file).Denied, "直接動工：" + file);
        }
        Directory.CreateDirectory(Path.Combine(project, "public", ".git"));
        foreach (var part in new[] { "public", "private", "src" })
            Same(project, Projects.RootOf(desk.Place, Path.Combine(project, part, "a.cs")), "之後補上 public：還是同一個專案，" + part);
        Directory.Delete(Path.Combine(project, "public"), true);
        var (code, output) = desk.Run("", "remove", desk.Data);
        Same(0, code, output);
        Check(File.Exists(Path.Combine(closed, "PLAN.md")) & !File.Exists(Path.Combine(project, "PLAN.md")), "移除時寫回 private");
    }

    // ---- 資料庫 ----

    public static void Tools()
    {
        var desk = new Desk();
        var project = desk.Project();
        string Call(string tool, JsonObject input) => Chat.Call(desk, tool, input);
        JsonObject At(params (string Name, JsonNode? Value)[] more)
        {
            var input = new JsonObject { ["project"] = project };
            foreach (var (key, value) in more)
                input[key] = value;
            return input;
        }
        Check(Call("plan_save", At(("name", "登入"), ("purpose", "讓會員進站台"), ("lines", new JsonArray()))).Contains("至少一行"), "沒有內容：不收");
        Check(Call("plan_save", At(("name", "登入"), ("purpose", ""), ("lines", new JsonArray("x")))).Contains("目的"), "沒有目的：不收");
        Same("存好了。", Call("plan_save", At(("name", "登入"), ("purpose", "讓會員進站台"), ("lines", new JsonArray("欄位：帳號、密碼", "  - 縮排的", "")))), "存");
        Same("- 欄位：帳號、密碼|  - 縮排的", string.Join("|", desk.Book.Plans[0].Lines), "每行以 - 開頭，縮排照留，空行不要");
        Check(Call("plan_save", At(("name", "登入"), ("purpose", "x"), ("lines", new JsonArray("x")))).Contains("plan_edit"), "同名：告訴它用 plan_edit");
        Same("跟原本一樣，沒有改。", Call("plan_edit", At(("name", "登入"), ("add", new JsonArray("- 欄位：帳號、密碼")))), "已經有的行不重複加");
        Same("改好了。", Call("plan_edit", At(("name", "登入"), ("change", new JsonArray(new JsonObject { ["from"] = "欄位：帳號、密碼", ["to"] = "欄位：信箱、密碼\n新的一行" })))), "改一行，順便插一行");
        Same("- 欄位：信箱、密碼|- 新的一行|  - 縮排的", string.Join("|", desk.Book.Plans[0].Lines), "插在那一行後面");
        Check(Call("plan_edit", At(("name", "登入"), ("delete", new JsonArray("欄位：信箱、密碼", "新的一行", "縮排的")))).Contains("plan_remove"), "刪光要用 plan_remove");
        Check(Call("plan_edit", At(("name", "沒有的"), ("add", new JsonArray("x")))).Contains("沒有「沒有的」"), "沒有這個功能");
        Check(Call("plan_get", At(("names", new JsonArray("登入", "註冊")))).Contains("「註冊」：這個專案沒有這個功能"), "拿沒有的");
        Check(Call("plan_list", new() { ["project"] = "沒有這個專案" }).Contains("找不到這個專案"), "找不到專案");
        Same("- 登入：讓會員進站台（使用者還沒定）", Call("plan_list", new() { ["project"] = "shop" }), "用存過的專案名稱也找得到");
        Same("- 登入：讓會員進站台（使用者還沒定）", Call("plan_list", new() { ["project"] = Path.Combine(project, ".git", "..") }), "路徑寫法不同也是同一個");
        var plan = desk.Book.Plans[0];
        Check(plan.Created.Length > 0 && plan.Updated.CompareTo(plan.Created) > 0, "建立時間、更新時間");
        Directory.Move(project, project + "-new");
        Directory.CreateDirectory(Path.Combine(desk.Folder("moved"), "shop", ".git"));
        project = Path.Combine(desk.Config, "moved", "shop");
        Check(Call("plan_list", At()).Contains("登入"), "專案搬了家（同名、舊的位置不在了）：還找得到");
        var handshake = desk.Run("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""" + "\n" + """{"jsonrpc":"2.0","method":"notifications/initialized"}""" + "\n" + """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""" + "\n", "mcp").Output;
        Same(2, handshake.Trim().Split('\n').Length, "初始化、列工具各回一次，通知不回");
        Check(new[] { "plan_list", "plan_get", "plan_save", "plan_edit", "plan_remove", "knowledge_get" }.All(handshake.Contains), "六個工具");
    }

    public static void WrittenAtOnce()
    {
        var desk = new Desk();
        var project = desk.Project();
        Parallel.For(0, 24, new ParallelOptions { MaxDegreeOfParallelism = 8 }, at => Chat.Call(desk, "plan_save", new() { ["project"] = project, ["name"] = "功能" + at, ["purpose"] = "x", ["lines"] = new JsonArray("x") }));
        Same(24, desk.Book.Plans.Count, "同時寫的都寫進去");
        Same("data.json", string.Join("、", Directory.GetFileSystemEntries(desk.Place.Home).Select(Path.GetFileName)), "暫存檔、鎖不留");
    }

    public static void StoppedWhileWriting()
    {
        var desk = new Desk();
        var project = desk.Project();
        Chat.Call(desk, "plan_save", new() { ["project"] = project, ["name"] = "大的", ["purpose"] = "x", ["lines"] = new JsonArray(Enumerable.Range(0, 5000).Select(at => (JsonNode)$"第 {at} 行：內容內容內容內容").ToArray()) });
        for (var round = 0; round < 8; round++)
        {
            var many = string.Concat(Enumerable.Range(0, 200).Select(at => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = at, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "plan_edit", ["arguments"] = new JsonObject { ["project"] = project, ["name"] = "大的", ["add"] = new JsonArray($"{round}-{at}") } } }.ToJsonString() + "\n"));
            using var process = desk.Start(many, ["mcp"]);
            process.OutputDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            Thread.Sleep(60 + round * 35);
            process.Kill();
            process.WaitForExit();
            Check(Store.Read(desk.Place) is { Plans.Count: 1 }, "寫到一半被停掉：資料檔讀得出來");
        }
        Same("改好了。", Chat.Call(desk, "plan_edit", new() { ["project"] = project, ["name"] = "大的", ["add"] = new JsonArray("最後一行") }), "之後照樣寫得進去");
        File.WriteAllText(desk.Place.Book, "壞掉的");
        Check(Chat.Call(desk, "plan_save", new() { ["project"] = project, ["name"] = "新的", ["purpose"] = "x", ["lines"] = new JsonArray("x") }) != "存好了。", "資料檔讀不出來：不蓋掉它");
        Same("壞掉的", File.ReadAllText(desk.Place.Book), "壞掉的檔原樣留著");
    }

    public static void RemoveWritesBack()
    {
        var desk = new Desk();
        var (project, split) = (desk.Project(), desk.Split());
        File.WriteAllText(Path.Combine(project, "PLAN.md"), "登入：舊的目的\n- 舊的\n\n首頁：別的\n- 留著\n");
        foreach (var (at, name) in new[] { (project, "登入"), (project, "註冊"), (split, "登入") })
            Store.Change(desk.Place, book => Plans.Add(book, at, name, "目的", ["內容"]));
        var gone = desk.Project("gone");
        Store.Change(desk.Place, book => Plans.Add(book, gone, "登入", "目的", ["內容"]));
        Directory.Delete(gone, true);
        var (code, output) = desk.Run("", "remove", desk.Data);
        Check((code == 1) & output.Contains(gone) & File.Exists(desk.Place.Book), "有寫不回去的：資料檔不刪，寫出是哪個：" + output);
        Directory.CreateDirectory(gone);
        (code, output) = desk.Run("", "remove", desk.Data);
        Same(0, code, "都寫得回去：" + output);
        Same("首頁：別的\n- 留著\n\n登入：目的\n- 內容\n\n註冊：目的\n- 內容\n", File.ReadAllText(Path.Combine(project, "PLAN.md")), "同名的換掉，別的留著，沒有的接在後面");
        Same("登入：目的\n- 內容\n", File.ReadAllText(Path.Combine(split, "private", "PLAN.md")), "分兩格的寫進 private");
        Check(!Directory.Exists(desk.Place.Home), "資料檔刪掉");
    }
}
