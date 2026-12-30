using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>回覆先存稿、審稿、定稿：回答在打出來之前就檢查好、改好，使用者只看到一份</summary>
internal sealed class Draft(Place place)
{
    /// <summary>草稿路徑：每段對話各自放一份草稿</summary>
    public string PathOf(string session) => Path.Combine(place.In("drafts_dir"), session + ".md");

    /// <summary>材料路徑：每段對話各自放審稿材料</summary>
    string Material(string session) => Path.Combine(place.In("materials_dir"), session + ".md");

    /// <summary>已讀紀錄路徑：記住對話檔讀到哪裡</summary>
    string Heard(string session) => Path.Combine(place.In("heard_dir"), session + ".json");

    /// <summary>判斷剛寫好草稿：好接著準備審稿</summary>
    public bool Written(Happening happening) => (happening.Tool == "Write") & Folder.Under(happening.Target, place.In("drafts_dir"));

    /// <summary>wei 要 Claude 寫的檔（草稿、漏掉的角色紀錄）、要它讀的檔（材料）：直接放行，不跳權限詢問</summary>
    public bool Own(Happening happening) => !happening.Inside
        & ((happening.Writes & (Folder.Under(happening.Target, place.In("drafts_dir")) | (Folder.Key(happening.Target) == Folder.Key(place.In("roles_file")))))
           | ((happening.Tool == "Read") & Folder.Under(happening.Target, place.In("materials_dir"))));

    /// <summary>撞草稿：Claude 拿得到要對的材料，打出來之前自己改好</summary>
    public string Collide(Happening happening, Talk talk, string file)
    {
        Disk.Write(Material(happening.Id), Text(happening, talk, Disk.Read(file)));
        Disk.Delete(file);
        return Reply.Fill(place.Say("draft_done"), ("material", Material(happening.Id)));
    }

    /// <summary>組審稿材料：讓審稿的人拿到草稿和判斷依據；對話檔只讀上次之後新增的，長對話也快</summary>
    string Text(Happening happening, Talk talk, string draft)
    {
        var iso = talk.Iso;
        var path = Json.Text(happening.Payload, "transcript_path");
        var kept = Disk.Json(Heard(happening.Id));
        var length = Edge.Guard(() => new FileInfo(path).Length, 0L);
        var start = Json.Long(kept, "size", 0);
        var before = new[] { kept }.Where(_ => (Json.Text(kept, "path") == path) & (start <= length)).FirstOrDefault();
        var from = Json.Long(before, "size", 0);
        var (rows, end) = Edge.Guard(() =>
        {
            var found = new List<JsonNode>();
            var reached = Transcript.Lines(path, from, (bytes, _) =>
                found.AddRange(new[] { bytes }.Where(line => (line.AsSpan().IndexOf("\"user\""u8) >= 0) | (line.AsSpan().IndexOf("\"tool_use\""u8) >= 0))
                    .Select(Json.Parse).Where(row => row is JsonObject).Select(row => row!)));
            return (found, reached);
        }, (new List<JsonNode>(), from));
        var typed = Json.Texts(before, "typed").Concat(rows.Select(Transcript.SaidIn).Where(said => said.Length > 0)).ToList();
        var written = Json.List(before, "written").Select(pair => (Time: Json.Text(pair, "time"), File: Json.Text(pair, "file")))
            .Concat(rows.SelectMany(row => Transcript.WrittenIn(row).Select(file => (Time: Json.Text(row, "timestamp"), File: file))))
            .Where(pair => (string.CompareOrdinal(pair.Time, iso) >= 0) & !Folder.Under(pair.File, place.Data)).ToList();
        Disk.Write(Heard(happening.Id), Json.Line(new JsonObject
        {
            ["path"] = path, ["size"] = end, ["typed"] = Json.Array(typed),
            ["written"] = new JsonArray(written.Select(pair => (JsonNode)new JsonObject { ["time"] = pair.Time, ["file"] = pair.File }).ToArray()),
        }));
        var changed = written.Select(pair => pair.File).Distinct().ToList();
        var files = place.Say("no_files");
        return Reply.Fill(place.Say("material"), ("reply", draft), ("prompt", talk.Prompt), ("plans", Reply.Bullets(talk.Read, place.Say("no_plans"))),
            ("shared", Reply.Fill(place.Say("shared"), ("sentences", Rule.First(string.Join(place.Say("sentence_sep"), typed), place.Say("no_sentences"))),
                ("files", Reply.Bullets(changed.Take(Json.Number(place.Texts, "list_limit", 200)), files)),
                ("rule_paths", Reply.Bullets(new Rules(place).Files, files)), ("roles", place.In("roles_file")))));
    }

    /// <summary>對話結束：材料、沒撞到的草稿、讀到對話檔哪裡都不用了</summary>
    public void Forget(string session)
    {
        foreach (var file in new[] { PathOf(session), Material(session), Heard(session) })
            Disk.Delete(file);
    }
}
