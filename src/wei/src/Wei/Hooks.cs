using System.Globalization;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>處理 Claude Code 的 hook：對話裡發生什麼就傳一筆給資料庫，照它判斷的回給 Claude</summary>
internal sealed class Hooks(Place place, string mode)
{
    private static readonly HashSet<string> Names = ["SessionStart", "UserPromptSubmit", "PreToolUse", "PostToolUse", "PostToolUseFailure", "Stop", "SessionEnd"];

    private readonly Rounds rounds = new(place);
    private readonly Undone undone = new(Path.Combine(place.Data, Json.Text(place.Running, "undone_dir")), place.Running);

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
        undone.Watch(happening.Id, Handled(happening) ? happening.Name : "", () => print(Handle(payload)));
    }

    /// <summary>這個事件要不要處理：子 AI 裡的只處理用工具前後（門禁對子 AI 也要擋），其他是給主對話的</summary>
    private static bool Handled(Happening happening) => happening.Id.Length > 0 && Names.Contains(happening.Name)
        && (!happening.Inside || happening.Name.Contains("ToolUse", StringComparison.Ordinal));

    /// <summary>處理事件：一種事件傳一種資料，服務關著、開不起來的不查、不擋</summary>
    public string Handle(JsonObject payload)
    {
        var happening = new Happening(payload);
        if (!Handled(happening))
        {
            return Json.Line(new JsonObject());
        }

        var (id, name) = (happening.Id, happening.Name);
        var drafts = place.In("drafts_dir");
        var (draft, material, roles) = (Path.Combine(drafts, id + ".md"), Path.Combine(place.In("materials_dir"), id + ".md"), place.In("roles_file"));

        JsonNode? Keep(string type, JsonObject? more = null)
        {
            var talk = more ?? [];
            (talk["type"], talk["session"], talk["turn"], talk["inside"]) = (type, id, happening.Turn, happening.Inside);
            if (happening.Call.Length > 0 && type != "failed")
            {
                talk["call"] = happening.Call;
            }

            return place.Link.Ask(new JsonObject { ["ask"] = "keep", ["transcript"] = Json.Text(payload, "transcript_path"), ["talk"] = talk }).Done;
        }

        JsonArray Dirty() => rounds.Facts(id, Json.List(Json.Parse(Json.Value(place.Link.Ask(new JsonObject { ["ask"] = "left", ["talk"] = new JsonObject { ["session"] = id } }).Done, ""))));

        string Resolved(string given) => Store.Read(place) is { } book ? Projects.Resolve(place, book, given, happening.Opened) : "";

        switch (name)
        {
            case "SessionStart":
            case "UserPromptSubmit" when mode != "said":
            {
                var part = int.Parse(mode, CultureInfo.InvariantCulture);
                if (part == 0)
                {
                    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    var folders = Json.Texts(place.Texts, "old_homes").Select(old => Path.Combine(home, old))
                        .Concat(Json.Texts(place.Texts, "old_data").Select(old => Path.Combine(place.Data, "..", old)))
                        .Concat(Json.Texts(place.Texts, "old_dirs").Select(old => Path.Combine(place.Data, old)));
                    foreach (var folder in folders.Where(Directory.Exists))
                    {
                        Disk.DeleteFolder(folder);
                    }

                    foreach (var old in Json.Texts(place.Texts, "old_files"))
                    {
                        Disk.Delete(Path.Combine(place.Data, old));
                    }

                    var limit = DateTime.UtcNow.AddDays(-Json.Number(place.Running, "keep_days", 30));
                    undone.Sweep(limit);
                    Disk.Sweep(place.In("rounds_dir"), "*", limit);
                }

                if (name == "SessionStart" && place.Link.Closed)
                {
                    place.Link.Open();
                }

                var opened = Keep("open", new JsonObject { ["part"] = part, ["version"] = place.Version, ["places"] = Json.Array([draft, roles]), ["content"] = name == "SessionStart" ? Json.Text(payload, "source") : "said" });
                return Json.Line(Reply.Told(name, Json.Text(opened, "told")) ?? []);
            }

            case "UserPromptSubmit":
            {
                var project = Resolved("");
                var said = Keep("said", new JsonObject
                {
                    ["origin"] = happening.Typed.Length > 0 ? "user" : happening.Relayed ? "peer" : "system",
                    ["projects"] = project.Length > 0 ? Json.Array([Projects.NameOf(Store.Read(place)!, project)]) : null,
                    ["places"] = Json.Array([draft]),
                    ["content"] = happening.Typed,
                    ["item"] = undone.Left(id),
                    ["transcript_from"] = Edge.Guard(() => new FileInfo(Json.Text(payload, "transcript_path")).Length, 0L),
                });
                return Json.Line(Reply.Told(name, said is null && !place.Link.Closed ? Reply.Fill(place.Say("untold"), ("sentence", place.Say("unopened"))) : Json.Text(said, "told")) ?? []);
            }

            case "PreToolUse":
            {
                JsonNode? judged = null;
                JsonObject? answer = null;
                if (happening.Own is { Length: > 0 } own)
                {
                    var given = Json.Text(happening.Input, "project");
                    answer = Reply.Allow();
                    if (Resolved(given) is { Length: > 0 } project)
                    {
                        judged = Keep(own.Replace("plan_", ""), new JsonObject
                        {
                            ["projects"] = Json.Array([Projects.NameOf(Store.Read(place)!, project)]),
                            ["places"] = Json.Array([project]),
                            ["features"] = Json.Array(new[] { Json.Text(happening.Input, "name"), Json.Text(happening.Input, "new_name") }.Concat(Json.Texts(happening.Input, "features")).Concat(Json.Texts(happening.Input, "names"))
                                .Select(feature => feature.Trim()).Where(feature => feature.Length > 0)),
                        });
                    }
                }
                else if (!happening.Inside && ((happening.Writes && (Folder.Under(happening.Target, drafts) || Folder.Same(happening.Target, roles)))
                    || (happening.Tool == "Read" && Folder.Under(happening.Target, place.In("materials_dir")))))
                {
                    answer = Reply.Allow();
                }
                else if (happening.Asks)
                {
                    judged = Keep("ask");
                }
                else if ((happening.Writes || happening.Runs) && Store.Read(place) is { } book)
                {
                    var target = happening.Writes && happening.Target.Length > 0 ? Commands.Full(happening.Target, happening.Cwd) : "";
                    bool Temporary(string file) => Folder.Under(file, Path.GetTempPath()) || Folder.Under(file, "/tmp");
                    var touching = new List<string>();
                    foreach (var file in (happening.Runs ? Commands.Targets(happening.Command, happening.Cwd, happening.Tool == "PowerShell") : target.Length > 0 ? [target] : [])
                        .Where(file => !Folder.Under(file, place.Data) && (Temporary(happening.Opened) || !Temporary(file))))
                    {
                        var project = Projects.Of(place, file, happening.Opened, () => book);
                        var trying = new[] { project, Path.Combine(project, place.Say("private_dir")) }.Any(folder => Folder.Under(file, Path.Combine(folder, place.Say("trial_dir"))));
                        if (project.Length > 0 && !trying && !touching.Exists(one => Folder.Same(one, project)))
                        {
                            touching.Add(project);
                        }
                    }

                    var facts = new JsonArray();
                    void Put(string look, string value) => facts.Add((JsonNode)new JsonObject { ["kind"] = "檔", ["file"] = target, ["name"] = target, ["look"] = look, ["value"] = value });
                    if (target.Length > 0)
                    {
                        var beside = target.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? Edge.Guard(() => Directory.GetFiles(Path.GetDirectoryName(target)!, "*.cs"), []).Select(Disk.Read) : [];
                        Put("是產生出來的", Fact.Yes(Sources.Generated(target, Disk.Read(target), beside)));
                        var root = Projects.Of(place, target, happening.Opened, () => book);
                        if (root.Length > 0 && !Folder.Under(target, place.Data) && string.Equals(Folder.Name(target), place.Say("plan_file"), StringComparison.OrdinalIgnoreCase))
                        {
                            Put("寫成檔的 PLAN，改用", $"plan_save、plan_edit（project 寫 {root}）");
                        }

                        if (Projects.SplitOf(place, target) is { } split && Folder.Under(target, split.Public))
                        {
                            var parts = Folder.Parts(target)[Folder.Parts(split.Public).Length..];
                            var moved = Path.Combine([split.Private, .. parts]);
                            if (parts.Length > 0 && Json.Texts(place.Texts, "private_cells").Contains(parts[0]))
                            {
                                Put("不能給人看的，改寫到", moved);
                            }
                            else if (parts.Length >= 3 && parts[0] == place.Say("products_dir") && !File.Exists(target))
                            {
                                var declared = Disk.Json(Path.Combine(split.Public, place.Say("products_dir"), parts[1], place.Say("product_file")));
                                var allowed = parts.Length == 3
                                    ? Json.Texts(place.Texts, "product_files")
                                    : [.. Disk.Folders(Path.Combine(split.Public, place.Say("deploy_dir"))).Select(Folder.Name), .. Json.Pairs(Json.Field(declared, "deploy")).Select(pair => pair.Key)];
                                Put("這一格不放的，改寫到", allowed.Contains(parts[2]) ? "" : moved);
                            }
                        }
                    }

                    if (touching.Count > 0 || facts.Any(fact => Json.Text(fact, "value").Length > 0))
                    {
                        var kept = touching.ConvertAll(project => Projects.Kept(book, project));
                        judged = Keep("write", new JsonObject
                        {
                            ["projects"] = Json.Array(kept.Select(project => Projects.NameOf(book, project))), ["places"] = Json.Array(kept),
                            ["item"] = target.Length > 0 ? target : null, ["facts"] = Json.Line(facts),
                        });
                    }

                    if (Json.Text(judged, "denied").Length == 0)
                    {
                        rounds.Remember(id, touching.Append(Projects.RootOf(place, Path.Combine(happening.Opened, "x"))).Where(project => project.Length > 0).DistinctBy(Folder.Key));
                    }
                }

                answer = Json.Text(judged, "denied") is { Length: > 0 } denied ? Reply.Deny(denied) : answer;
                return Json.Line(Reply.With(answer, name, Json.Text(judged, "told")) ?? []);
            }

            case "PostToolUse" when happening is { Tool: "Write", Inside: false } && Folder.Under(happening.Target, drafts):
            {
                var judged = Keep("draft", new JsonObject { ["content"] = Disk.Read(happening.Target), ["places"] = Json.Array([material, roles]), ["facts"] = Json.Line(Dirty()) });
                if (judged is not null)
                {
                    Disk.Write(material, Json.Text(judged, "material"));
                    Disk.Delete(happening.Target);
                }

                return Json.Line(Reply.Told(name, Json.Text(judged, "told")) ?? []);
            }

            case "PostToolUse":
            {
                var judged = Keep(happening.Own is { Length: > 0 } own ? own.Replace("plan_", "") : "write", new JsonObject { ["done"] = true });
                return Json.Line(Reply.Instead(Reply.Told(name, Json.Text(judged, "told")), Json.Text(judged, "instead")) ?? []);
            }

            case "PostToolUseFailure":
                return Json.Line(Reply.Told(name, Json.Text(Keep("failed"), "told")) ?? []);

            case "Stop":
            {
                var judged = Keep("reply", new JsonObject { ["content"] = Json.Text(payload, "last_assistant_message"), ["facts"] = Json.Line(Dirty()) });
                if (Json.Text(judged, "denied") is { Length: > 0 } denied)
                {
                    return Json.Line(Reply.Block(Reply.Joined(Json.Text(judged, "told"), denied)));
                }

                rounds.Forget(id);
                return Json.Line(new JsonObject());
            }

            default:
                Disk.Delete(draft);
                Disk.Delete(material);
                rounds.Forget(id);
                undone.Forget(id);
                return Json.Line(new JsonObject());
        }
    }
}
