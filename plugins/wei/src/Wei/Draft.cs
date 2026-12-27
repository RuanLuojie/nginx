using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>
/// 回覆先存稿、審稿、定稿：Claude 用 Write 把要回的字存成草稿，程式拿草稿寫好材料、刪掉草稿，提醒 Claude 讀材料自己撞（不開子 AI，太耗額度）；
/// 這一句話還沒存過草稿就要結束回覆，擋下
/// </summary>
internal sealed class Draft(Place place)
{
    public string PathOf(string session) => Path.Combine(place.In("drafts_dir"), session + ".md");

    string Material(string session) => Path.Combine(place.In("materials_dir"), session + ".md");

    string Heard(string session) => Path.Combine(place.In("heard_dir"), session + ".json");

    /// <summary>這個工具剛寫好一份草稿</summary>
    public bool Written(Happening happening) => (happening.Tool == "Write") & Folder.Under(happening.Target, place.In("drafts_dir"));

    /// <summary>wei 要 Claude 寫的檔（草稿、漏掉的角色紀錄）、要它讀的檔（材料、風格）：直接放行，不跳權限詢問</summary>
    public bool Own(Happening happening) => !happening.Inside
        & ((happening.Writes & (Folder.Under(happening.Target, place.In("drafts_dir")) | (Folder.Key(happening.Target) == Folder.Key(place.In("roles_file")))))
           | ((happening.Tool == "Read") & (Folder.Under(happening.Target, place.In("materials_dir")) | Folder.Under(happening.Target, place.In("style_dir")))));

    /// <summary>草稿存好了：寫材料、刪掉草稿、記下這一句話撞過了；交回提醒 Claude 的字</summary>
    public string Collide(Happening happening, Talk talk, string file)
    {
        Disk.Write(Material(happening.Id), Text(happening, talk, Disk.Read(file)));
        Disk.Delete(file);
        talk.Collided = true;
        talk.Write(place, happening.Id);
        return Reply.Fill(place.Say("draft_done"), ("material", Material(happening.Id)));
    }

    /// <summary>
    /// 要結束回覆：這一句話還沒撞過就擋下，交回原因；不用擋是空的（沒記到使用者這一句話的也不擋）。
    /// 草稿存了、卻還在（處理好的會刪掉）：存好時那個 hook 沒做完，現在補做，不叫 Claude 重存
    /// </summary>
    public string Missing(Happening happening, Talk talk)
    {
        var draft = PathOf(happening.Id);
        return new (bool When, Func<string> Reason)[]
            {
                (talk.Collided | (talk.Time == 0), () => ""),
                (Disk.Changed(draft).Ticks >= talk.Time, () => place.Say("stop_late") + Collide(happening, talk, draft)),
            }
            .Where(rule => rule.When).Select(rule => rule.Reason).DefaultIfEmpty(() => Reply.Fill(place.Say("stop_draft"), ("draft", draft))).First()();
    }

    /// <summary>
    /// 材料：東西本身是這次的草稿，目的是回應使用者這一句話；附上這段對話拿過、存過的功能的目的，使用者打的每一句、這句話之後改過的檔、
    /// 每一條規則的路徑、對話用的風格、漏掉的角色紀錄
    /// </summary>
    string Text(Happening happening, Talk talk, string draft)
    {
        var (typed, written) = Listen(happening, talk.Iso);
        var files = place.Say("no_files");
        return Reply.Fill(place.Say("material"), ("reply", draft), ("prompt", talk.Prompt), ("plans", Reply.Bullets(talk.Read, place.Say("no_plans"))),
            ("shared", Reply.Fill(place.Say("shared"), ("sentences", Rule.First(string.Join(place.Say("sentence_sep"), typed), place.Say("no_sentences"))),
                ("files", Reply.Bullets(written.Take(Json.Number(place.Texts, "list_limit", 200)), files)),
                ("rule_paths", Reply.Bullets(new Rules(place).Files, files)), ("styles", Reply.Bullets(new Style(place).ForTalk, place.Say("no_style"))),
                ("roles", place.In("roles_file")))));
    }

    /// <summary>
    /// 使用者在這段對話打的每一句（從舊到新）、iso 之後用 Write、Edit 改過的檔（同一個只列一次，wei 自己的資料不算）。
    /// 對話檔只讀上一次之後新增的，讀過的記下來：對話再長，每一次要讀的都只有一點。對話檔變短了（換了一份）就從頭讀
    /// </summary>
    (List<string> Typed, List<string> Written) Listen(Happening happening, string iso)
    {
        var path = Json.Text(happening.Payload, "transcript_path");
        var kept = Disk.Json(Heard(happening.Id));
        var length = Edge.Guard(() => new FileInfo(path).Length, 0L);
        var start = Json.Long(kept, "size", 0);
        var before = new[] { kept }.Where(_ => (Json.Text(kept, "path") == path) & (start <= length)).FirstOrDefault();
        var (rows, end) = Rows(path, Json.Long(before, "size", 0));
        var typed = Json.Texts(before, "typed").Concat(rows.Select(Transcript.SaidIn).Where(said => said.Length > 0)).ToList();
        var written = Json.List(before, "written").Select(pair => (Time: Json.Text(pair, "time"), File: Json.Text(pair, "file")))
            .Concat(rows.SelectMany(row => Transcript.WrittenIn(row).Select(file => (Time: Json.Text(row, "timestamp"), File: file))))
            .Where(pair => (string.CompareOrdinal(pair.Time, iso) >= 0) & !Folder.Under(pair.File, place.Data)).ToList();
        Disk.Write(Heard(happening.Id), Json.Line(new JsonObject
        {
            ["path"] = path, ["size"] = end, ["typed"] = Json.Array(typed),
            ["written"] = new JsonArray(written.Select(pair => (JsonNode)new JsonObject { ["time"] = pair.Time, ["file"] = pair.File }).ToArray()),
        }));
        return (typed, written.Select(pair => pair.File).Distinct().ToList());
    }

    /// <summary>對話檔從第 start 個 byte 起的每一列（只解開使用者的、叫工具的那幾列），和讀到哪裡；還沒寫完的最後一行不算。讀不到就是沒有</summary>
    static (List<JsonNode> Rows, long End) Rows(string path, long start) => Edge.Guard(() =>
    {
        var rows = new List<JsonNode>();
        var end = Transcript.Lines(path, start, (bytes, _) =>
            rows.AddRange(new[] { bytes }.Where(line => (line.AsSpan().IndexOf("\"user\""u8) >= 0) | (line.AsSpan().IndexOf("\"tool_use\""u8) >= 0))
                .Select(Json.Parse).Where(row => row is JsonObject).Select(row => row!)));
        return (rows, end);
    }, (new List<JsonNode>(), start));

    /// <summary>對話結束：材料、沒撞到的草稿、讀到對話檔哪裡都不用了</summary>
    public void Forget(string session)
    {
        foreach (var file in new[] { PathOf(session), Material(session), Heard(session) })
            Disk.Delete(file);
    }
}
