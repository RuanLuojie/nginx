using System.Globalization;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>接到的對話：這段對話的紀錄，和要跟著交給 Claude 的字</summary>
internal sealed record Opened(Talk Talk, string Told);

/// <summary>處理 Claude Code 的 hook：在各時間點交規則、記使用者的話、守住動工</summary>
internal sealed class Hooks(Place place, string mode)
{
    private static readonly HashSet<string> Names = ["SessionStart", "UserPromptSubmit", "PreToolUse", "PostToolUse", "PostToolUseFailure", "Stop", "SessionEnd"];

    private readonly Handed handed = new(place);
    private readonly Draft draft = new(place);
    private readonly Gate gate = new(place, new Checks(place));
    private readonly Rounds rounds = new(place, new Checks(place));

    /// <summary>處理一個 hook 事件：回應 Claude Code，沒做完的檢查下一句話補講；使用者移除了 wei 就把留下的刪掉</summary>
    public void Answer(JsonObject payload, Action<string> print)
    {
        if (place.Installed.Removed)
        {
            print("{}");
            Edge.Guard(() => Removal.Clean(place.Installed, place.Data, Earlier.Of(place.Data), Environment.ProcessPath!));
            return;
        }

        var happening = new Happening(payload);
        handed.Undone.Watch(happening.Id, Handled(happening) ? happening.Name : "", () => print(Handle(payload)));
    }

    /// <summary>這個事件要不要處理：子 AI 裡的只處理用工具前後（門禁對子 AI 也要擋），其他是給主對話的</summary>
    private bool Handled(Happening happening) => happening.Id.Length > 0 && Names.Contains(happening.Name)
        && (!happening.Inside || happening.Name.Contains("ToolUse", StringComparison.Ordinal));

    /// <summary>處理事件：同一段對話一次做一個；使用者講話的時間用檔案時鐘記，之後跟別的檔比才準</summary>
    public string Handle(JsonObject payload)
    {
        var happening = new Happening(payload);
        if (!Handled(happening))
        {
            return Json.Line(new JsonObject());
        }

        if (happening.Name == "SessionStart" || (happening.Name == "UserPromptSubmit" && mode != "said"))
        {
            var part = int.Parse(mode, CultureInfo.InvariantCulture);
            if (happening.Name == "UserPromptSubmit" && handed.Met(happening.Id, part))
            {
                return Json.Line(new JsonObject());
            }

            if (part == 0)
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var folders = Json.Texts(place.Texts, "old_homes").Select(name => Path.Combine(home, name))
                    .Concat(Json.Texts(place.Texts, "old_data").Select(name => Path.Combine(place.Data, "..", name)))
                    .Concat(Json.Texts(place.Texts, "old_dirs").Select(name => Path.Combine(place.Data, name)));
                foreach (var folder in folders.Where(Directory.Exists))
                {
                    Disk.DeleteFolder(folder);
                }

                foreach (var name in Json.Texts(place.Texts, "old_files"))
                {
                    Disk.Delete(Path.Combine(place.Data, name));
                }

                handed.Sweep();
                Disk.Sweep(place.Talks, "*.json", handed.Limit);
                Disk.Sweep(place.In("heard_dir"), "*.json", handed.Limit);
                Disk.Sweep(place.In("panes_dir"), "*.json", handed.Limit);
                rounds.Sweep(handed.Limit);
                if (happening.Name == "SessionStart")
                {
                    Store.Held(place, () =>
                    {
                        var talk = Talk.Of(place, happening.Id);
                        talk.Project = Rule.First(talk.Project, happening.Opened);
                        if (Json.Text(happening.Payload, "source") is "compact" or "clear")
                        {
                            talk.Looked.Clear();
                            talk.Got.Clear();
                        }

                        talk.Write(place, happening.Id);
                        return true;
                    });
                }
            }

            handed.Mark(happening.Id, part);
            return Json.Line(Reply.Told(happening.Name, new Rules(place).Parts(happening.Id).ElementAtOrDefault(part) ?? "") ?? []);
        }

        var reply = Store.Held(place, () =>
        {
            switch (happening.Name)
            {
                case "UserPromptSubmit":
                {
                    var (talk, told) = Open(happening);
                    talk.Project = Rule.First(talk.Project, happening.Opened);
                    talk.Started = true;
                    var begins = happening.Turn.Length == 0 || happening.Turn != talk.Turn;
                    talk.Turn = happening.Turn;
                    var asked = "";
                    if (happening.Typed.Length == 0)
                    {
                        gate.Others(happening.Id, talk, happening.Relayed, begins);
                    }
                    else
                    {
                        var length = Edge.Guard(() => new FileInfo(Json.Text(happening.Payload, "transcript_path")).Length, 0L);
                        talk.Write(place, happening.Id);
                        var written = Disk.Changed(Talk.PathOf(place, happening.Id));
                        var time = written > DateTime.UtcNow.AddMinutes(-1) ? written : DateTime.UtcNow;
                        var arrival = new Arrival(happening.Prompt, time.Ticks, DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), length);
                        if (begins && happening.Turn.Length > 0)
                        {
                            talk.Arrival = arrival;
                        }
                        else
                        {
                            asked = Heard(happening.Id, talk, arrival);
                        }

                        asked = Reply.Joined(asked, gate.Similar(happening), rounds.Late(happening, talk), handed.Owed.Untold(happening.Id),
                            Reply.Fill(place.Say("draft_first"), ("draft", draft.PathOf(happening.Id))));
                    }

                    talk.Write(place, happening.Id);
                    var failed = place.Failed.Length > 0 && !place.Link.Closed ? handed.Owed.Ask(happening.Id, "failed", place.Failed) : "";
                    var moment = rounds.Moment(happening, talk, new Fact("說話", "", "這一輪", "", "使用者送出一句話", happening.Typed));
                    return Reply.Told(happening.Name, Reply.Joined(told, asked, failed, handed.Undone.Tell(happening.Id), moment));
                }

                case "PreToolUse":
                    return Before(happening);

                case "PostToolUse":
                {
                    var (talk, answered) = Open(happening);
                    var (told, instead) = ("", "");
                    if (draft.Written(happening) && !happening.Inside)
                    {
                        var text = Disk.Read(happening.Target);
                        told = Reply.Joined(draft.Collide(happening, talk, happening.Target), rounds.Drafted(happening, talk, text));
                    }
                    else if (happening.Own.Length > 0)
                    {
                        instead = gate.Trimmed(happening, talk);
                        told = gate.AfterPlan(happening, talk);
                    }
                    else
                    {
                        gate.AfterFile(happening, talk);
                    }

                    talk.Write(place, happening.Id);
                    return Reply.Instead(Reply.Told(happening.Name, Reply.Joined(answered, told)), instead);
                }

                case "PostToolUseFailure":
                    return Failed(happening);

                case "Stop":
                {
                    var (talk, told) = Open(happening);
                    var why = rounds.Done(happening, talk);
                    gate.Replied(happening, talk);
                    if (told.Length > 0 && why.Length == 0)
                    {
                        Gate.Unheard(talk);
                    }

                    talk.Write(place, happening.Id);
                    return why.Length > 0 ? Reply.Block(Reply.Joined(told, why)) : null;
                }

                default:
                {
                    draft.Forget(happening.Id);
                    rounds.Forget(happening.Id);
                    handed.Unmark(happening.Id);
                    return null;
                }
            }
        });
        return Json.Line(reply ?? []);
    }

    /// <summary>這段對話的紀錄。開始這一輪的那句話還沒認出是誰送的，先認：使用者打的就記下來，交回要 Claude 怎麼看這句話；程式自己送的不算他講的</summary>
    private Opened Open(Happening happening)
    {
        var talk = Talk.Of(place, happening.Id);
        var arrival = talk.Arrival;
        talk.Arrival = Arrival.None;
        if (arrival.Prompt.Length == 0)
        {
            return new Opened(talk, "");
        }

        if (Transcript.Automatic(Json.Text(happening.Payload, "transcript_path"), arrival.From, talk.Turn))
        {
            gate.Others(happening.Id, talk, false, true);
            return new Opened(talk, "");
        }

        return new Opened(talk, Heard(happening.Id, talk, arrival));
    }

    /// <summary>這句話是使用者打的：講給他看過、還沒確定的功能，Claude 會看這句話是不是同意</summary>
    private string Heard(string id, Talk talk, Arrival arrival)
    {
        (talk.Prompt, talk.Iso, talk.Time) = (Words.OwnWords(arrival.Prompt), arrival.Iso, arrival.Time);
        return gate.Typed(id, talk);
    }

    /// <summary>用工具之前：不該做的擋下，該做的交給 Claude 用得到的規則</summary>
    private JsonObject? Before(Happening happening)
    {
        var (talk, told) = Open(happening);
        var own = happening.Own.Length > 0 || draft.Own(happening);
        var denied = happening.Own.Length > 0 ? gate.BeforePlan(happening, talk) : own ? "" : gate.BeforeFile(happening, talk);
        if (denied.Length == 0 && !own && talk.Started)
        {
            denied = rounds.Before(happening, talk, gate.Touching(happening));
        }

        talk.Write(place, happening.Id);
        return Reply.With(denied.Length > 0 ? Reply.Deny(denied) : own ? Reply.Allow() : null, happening.Name, told);
    }

    /// <summary>工具沒做成：這一輪第一次沒做成時，交出找原因的那幾句</summary>
    private JsonObject? Failed(Happening happening)
    {
        var (talk, told) = Open(happening);
        talk.Write(place, happening.Id);
        return Reply.Told(happening.Name, Reply.Joined(told, rounds.Moment(happening, talk, new Fact("指令", "", "這一輪", "", "第一次失敗", "是"))));
    }
}
