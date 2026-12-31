using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>這一輪動過的檔：動手之前記下每個檔的樣子，之後把動過的拆成一樣一樣，拿去給資料庫比規則</summary>
internal sealed class Rounds(Place place)
{
    private string Folder => place.In("rounds_dir");

    /// <summary>記下專案原貌：之後看得出改了什麼；這段對話已經記過的，留著先記的那一份</summary>
    public void Remember(string session, IEnumerable<string> projects)
    {
        foreach (var project in projects)
        {
            var file = Path.Combine(Folder, $"{session}.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Shared.Folder.Key(project))))[..16]}.seen");
            if (!File.Exists(file))
            {
                var half = file + "." + Guid.NewGuid().ToString("N");
                var files = new JsonObject(Files.Seen(place, project).Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value)));
                Disk.Write(half, Json.Line(new JsonObject { ["project"] = project, ["files"] = files }));
                Edge.Guard(() => File.Move(half, file, false));
                Disk.Delete(half);
            }
        }
    }

    /// <summary>動過的檔裡有什麼：touched 是這一輪動到的，fresh 是動手之前還沒有的；left 是上一輪留下來的，沒動到也再看一次</summary>
    public JsonArray Facts(string session, JsonArray left)
    {
        var found = new JsonArray();
        var records = Disk.Files(Folder, session + ".*.seen").Select(file => new { file, kept = Disk.Json(file) }).ToList();
        foreach (var project in records.Select(record => Json.Text(record.kept, "project")).Concat(left.Select(one => Json.Text(one, "project"))).DistinctBy(Shared.Folder.Key).Where(Directory.Exists))
        {
            var record = records.Find(one => Shared.Folder.Same(Json.Text(one.kept, "project"), project));
            var still = left.Where(one => Shared.Folder.Same(Json.Text(one, "project"), project)).ToList();
            var before = Json.Pairs(Json.Field(record?.kept, "files")).ToDictionary(pair => pair.Key, pair => Json.Value(pair.Value, ""));
            var now = Files.Seen(place, project);
            var changed = now.Keys.Where(file => record is not null && now[file] != before.GetValueOrDefault(file)).ToHashSet();
            changed.ExceptWith(Files.Brought(place, project, changed, Disk.Changed(record?.file ?? "")));
            var looked = changed.Union(still.Select(one => Json.Text(one, "file"))).ToHashSet();
            if (looked.Count == 0)
            {
                continue;
            }

            var old = Files.Facts("", before, [.. looked, .. before.Keys.Where(file => !now.ContainsKey(file))]);
            var same = old.Select(fact => (fact.Kind, fact.Name, fact.Look, fact.Text, fact.Value)).ToHashSet();
            var had = old.Select(fact => (fact.Kind, fact.Name, fact.Look)).ToHashSet();
            foreach (var fact in Files.Facts(project, now, looked))
            {
                var touched = changed.Contains(fact.File) && !same.Contains((fact.Kind, fact.Name, fact.Look, fact.Text, fact.Value));
                if (touched || still.Exists(one => Json.Text(one, "kind") == fact.Kind && Json.Text(one, "look") == fact.Look && Json.Text(one, "name") == fact.Name))
                {
                    found.Add((JsonNode)new JsonObject
                    {
                        ["project"] = project, ["file"] = fact.File, ["kind"] = fact.Kind, ["name"] = fact.Name, ["look"] = fact.Look, ["value"] = fact.Value,
                        ["touched"] = touched, ["fresh"] = touched && !had.Contains((fact.Kind, fact.Name, fact.Look)),
                    });
                }
            }
        }

        return found;
    }

    /// <summary>這一輪查過了、對話關掉了：動手之前的樣子不用了</summary>
    public void Forget(string session)
    {
        foreach (var file in Disk.Files(Folder, session + ".*.seen"))
        {
            Disk.Delete(file);
        }
    }
}
