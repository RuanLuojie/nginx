using System.Text.RegularExpressions;

namespace Wei;

/// <summary>SQL 的一個字：種類（w 字、q 加引號的名字、s 字串、b $$ 裡的內文、n 數字、o 符號、m psql 的指令、c 註解）、內容、位置</summary>
internal sealed record Tok(char Type, string Text, int At, int End);

/// <summary>名字：主題、名稱、後面接到第幾個字</summary>
internal sealed record Named(string Schema, string Name, int Next);

/// <summary>一句 SQL：每一個字和原文</summary>
internal sealed class Stmt(List<Tok> toks, string text)
{
    readonly string[] words = toks.Select(tok => tok.Type == 'w' ? tok.Text.ToLowerInvariant() : tok.Text).ToArray();

    public List<Tok> Toks => toks;

    public string Text => text;

    /// <summary>第幾個字：關鍵字、名字都是小寫；超過就是空的</summary>
    public string W(int at) => words.ElementAtOrDefault(at) + "";

    /// <summary>這幾個字連著出現在哪裡：從第幾個字找起，沒有是 -1</summary>
    public int Find(int from, params string[] wanted) =>
        Enumerable.Range(from, Math.Max(0, words.Length - wanted.Length - from + 1)).Where(at => words.AsSpan(at, wanted.Length).SequenceEqual(wanted)).FirstOrDefault(-1);

    /// <summary>判斷句子含指定詞組：認出語句種類</summary>
    public bool Has(params string[] wanted) => Find(0, wanted) >= 0;

    /// <summary>名字：有寫主題的照它，沒寫的用這個檔的主題</summary>
    public Named Named(int at, string schema) => W(at + 1) == "." ? new Named(W(at), W(at + 2), at + 3) : new Named(schema, W(at), at + 1);

    /// <summary>取語句片段原文：提示時照原樣引用</summary>
    public string Part(Range range) => text[(toks[range.Start.Value].At - toks[0].At)..(toks[range.End.Value - 1].End - toks[0].At)];
}

/// <summary>拆 SQL：一個檔拆成一句一句、一個字一個字，不用連資料庫</summary>
internal static partial class Sql
{
    /// <summary>切出 SQL 詞：註解和字串不被誤認成語法</summary>
    [GeneratedRegex(@"(?<c>--[^\n]*|/\*(?>[^/*]+|/(?!\*)|\*(?!/)|(?<deep>/\*)|(?<-deep>\*/))*(?(deep)(?!))\*/)|(?<m>\\[A-Za-z][^\r\n]*)|[eE]'(?<s>(?>[^'\\]+|\\.|'')*)'|'(?<s>(?>[^']+|'')*)'|""(?<q>(?>[^""]+|"""")*)""|\$(?<tag>(?:[A-Za-z_\u0080-\uFFFF]\w*)?)\$(?<b>.*?)\$\k<tag>\$|(?<w>[\p{L}_][\p{L}\p{Nd}_$]*)|(?<n>\d[\w.]*)|(?<o>[^\s\uFEFF])", RegexOptions.Singleline)]
    private static partial Regex Word();

    static readonly char[] Types = ['w', 'o', 's', 'n', 'c', 'q', 'b', 'm'];

    static readonly int[] Groups = Types.Select(type => Word().GroupNumberFromName(type.ToString())).ToArray();

    /// <summary>一個字一個字：註解不算</summary>
    public static List<Tok> Cut(string text) => Word().Matches(text).Select(found =>
    {
        var at = Array.FindIndex(Groups, group => found.Groups[group].Success);
        return new Tok(Types[at], found.Groups[Groups[at]].Value.Trim(), found.Index, found.Index + found.Length);
    }).Where(tok => tok.Type != 'c').ToList();

    /// <summary>一句一句：括號外面的分號斷開，psql 的指令自己一句</summary>
    public static List<Stmt> Split(string text)
    {
        var (deep, part) = (0, 0);
        var parts = new List<(int Part, Tok Tok)>();
        foreach (var tok in Cut(text))
        {
            var alone = tok.Type == 'm';
            var ends = (tok.Type == 'o') & (tok.Text == ";") & (deep <= 0);
            part += Convert.ToInt32(alone);
            parts.AddRange(new[] { (part, tok) }.Where(_ => !ends));
            part += Convert.ToInt32(alone | ends);
            deep = (deep + Convert.ToInt32((tok.Type == 'o') & (tok.Text == "(")) - Convert.ToInt32((tok.Type == 'o') & (tok.Text == ")"))) * Convert.ToInt32(!(alone | ends));
        }
        return parts.GroupBy(pair => pair.Part, pair => pair.Tok).Select(group => group.ToList()).Select(toks => new Stmt(toks, text[toks[0].At..toks[^1].End])).ToList();
    }
}

/// <summary>SQL 定義：記下物件在哪個庫、結構、檔案</summary>
internal sealed record Def(string Kind, string Db, string Schema, string Name, string File);

/// <summary>一個地方用到了哪一樣：哪個檔、那個檔的主題、是不是呼叫、由觸發器還是別的地方</summary>
internal sealed record Use(string Db, string Schema, string Name, bool Call, string From, string FromSchema, bool Trigger);

/// <summary>整個專案的 .sql：什麼定義在哪、誰用到誰；一個檔拆成一筆一筆</summary>
internal sealed partial class Schemas
{
    /// <summary>比對庫和結構路徑：由位置得知物件屬於哪裡</summary>
    [GeneratedRegex(@"(?:^|/)databases/([^/]+)(?:/schemas/([^/]+))?/")]
    private static partial Regex Home();

    /// <summary>比對 database 下的相對路徑：認出檔案放的格子</summary>
    [GeneratedRegex(@"(?:^|/)database/[^/]+/(.+)$")]
    private static partial Regex Cell();

    /// <summary>比對 databases 之前的路徑：分辨不同組資料庫</summary>
    [GeneratedRegex(@"^.*?(?=databases/)")]
    private static partial Regex Above();

    /// <summary>比對物件分類路徑：由資料夾得知種類和名稱</summary>
    [GeneratedRegex(@"/(tables|views|functions|foreign_tables)/([^/]+)\.sql$")]
    private static partial Regex Shelf();

    /// <summary>比對有長度的字串型別：找出不合規則的欄位型別</summary>
    [GeneratedRegex(@"^(varchar|character varying|char|character) ?\(")]
    private static partial Regex Sized();

    /// <summary>比對只跑一次的條件：辨認紀錄類查詢</summary>
    [GeneratedRegex(@"WHERE\s+\(?\(?type\)?(::text)?\s*=\s*'(start|result)'", RegexOptions.IgnoreCase)]
    private static partial Regex Once();

    /// <summary>比對函式的 SET 設定：檢查函式有沒有固定設定</summary>
    [GeneratedRegex(@"\sSET\s+\w+\s*(=|TO)", RegexOptions.IgnoreCase)]
    private static partial Regex Setting();

    /// <summary>比對切換資料庫指令：知道後面的語句作用在哪個庫</summary>
    [GeneratedRegex(@"^\\(c|connect)\s")]
    private static partial Regex Connects();

    static readonly Dictionary<string, string> Kinds = new()
    {
        ["table"] = "表", ["view"] = "view", ["materialized"] = "view", ["function"] = "函式", ["procedure"] = "函式", ["foreign"] = "外部表", ["index"] = "索引", ["trigger"] = "觸發器", ["policy"] = "政策",
        ["schema"] = "schema", ["role"] = "帳號", ["user"] = "帳號", ["database"] = "庫", ["extension"] = "擴充", ["server"] = "連線", ["type"] = "型別", ["domain"] = "型別", ["sequence"] = "流水號",
    };

    static readonly HashSet<string> Between = ["or", "replace", "unique", "constraint", "temp", "temporary", "unlogged", "recursive", "global", "local"];
    static readonly HashSet<string> Temporary = ["temp", "temporary"];
    static readonly HashSet<string> Pairs = ["foreign", "materialized"];
    static readonly HashSet<string> Holders = ["表", "view", "函式", "外部表"];
    static readonly HashSet<string> Mains = ["表", "view", "函式", "外部表", "型別", "擴充", "帳號", "連線"];
    static readonly HashSet<string> Passing = ["comment", "grant", "revoke", "drop", "alter"];
    static readonly HashSet<string> Keys = ["constraint", "primary", "unique", "check", "foreign", "exclude", "like"];
    static readonly HashSet<string> Ends = ["not", "null", "default", "check", "primary", "unique", "references", "generated", "constraint", "collate"];
    static readonly HashSet<string> Common = ["check", "any", "array", "text", "in", "character", "varying", "or", "and", "is", "not", "null"];
    static readonly HashSet<string> Opened = ["table", "unlogged"];
    static readonly HashSet<string> Callables = ["function", "procedure"];
    static readonly HashSet<string> On = ["true", "on"];
    static readonly HashSet<string> States = ["status", "state"];
    static readonly HashSet<string> Accounts = ["create", "alter"];

    readonly Dictionary<string, List<Stmt>> files;
    readonly List<Def> defs;
    readonly List<Use> uses;
    readonly HashSet<string> called;

    /// <param name="texts">每一個 .sql 檔和它的內容；檔名是從專案資料夾算起、用 / 隔開的</param>
    /// <param name="called">程式的字串裡提到的「主題.名字」：程式也在叫的函式</param>
    public Schemas(IEnumerable<KeyValuePair<string, string>> texts, HashSet<string> called)
    {
        this.called = called;
        files = texts.AsParallel().ToDictionary(file => file.Key, file => Sql.Split(file.Value));
        defs = files.SelectMany(file => file.Value.SelectMany(made => Defined(made, SchemaOf(file.Key))).Select(one => one with { Db = DbOf(file.Key), File = file.Key })).ToList();
        var known = defs.Where(def => Holders.Contains(def.Kind)).Select(def => (def.Db, def.Schema, def.Name)).ToHashSet();
        uses = files.SelectMany(file => file.Value.Where(made => !Passing.Contains(made.W(0))).SelectMany(made =>
        {
            var self = Defined(made, SchemaOf(file.Key)).FirstOrDefault(new Def("", "", SchemaOf(file.Key), "", ""));
            var trigger = made.W(0) == "create" & Enumerable.Range(1, 3).Contains(made.Find(0, "trigger")) & !made.Has("returns", "trigger");
            return Used(made.Toks, known, DbOf(file.Key), SchemaOf(file.Key), self, file.Key, trigger);
        })).ToList();
    }

    /// <summary>取檔案所屬資料庫：依路徑歸類</summary>
    static string DbOf(string file) => Home().Match(file).Groups[1].Value;

    /// <summary>取檔案所屬結構：沒寫時算 dbo</summary>
    static string SchemaOf(string file) => Rule.First(Home().Match(file).Groups[2].Value, "dbo");

    /// <summary>這一句開了什麼：種類、主題、名稱；不是在開東西就沒有</summary>
    static IEnumerable<Def> Defined(Stmt made, string schema)
    {
        var at = Enumerable.Range(1, made.Toks.Count + 1).First(at => !Between.Contains(made.W(at)));
        var kind = Kinds.GetValueOrDefault(made.W(at), "");
        var next = at + 1 + Convert.ToInt32(Pairs.Contains(made.W(at)));
        next += Convert.ToInt32(made.W(next) == "concurrently");
        next += 3 * Convert.ToInt32(made.W(next) == "if");
        return new[] { made }.Where(_ => (made.W(0) == "create") & (kind.Length > 0) & !Temporary.Contains(made.W(1)) & (made.W(next) != "mapping"))
            .Select(_ => made.Named(next, schema)).Select(name => new Def(kind, "", name.Schema, name.Name, ""));
    }

    /// <summary>用到了哪幾樣：寫了主題的，或後面是括號的；沒寫主題、也不是呼叫的字太容易撞名（例：欄位名），不算</summary>
    static IEnumerable<Use> Used(List<Tok> toks, HashSet<(string, string, string)> known, string db, string schema, Def self, string file, bool trigger)
    {
        string At(int at) => string.Concat(toks.Skip(at).Take(Convert.ToInt32(at >= 0)).Select(tok => tok.Text));
        return Enumerable.Range(0, toks.Count).Where(at => "wqb".Contains(toks[at].Type) & (At(at - 1) != ".")).SelectMany(at =>
        {
            if (toks[at].Type == 'b')
            {
                return Used(Sql.Cut(toks[at].Text), known, db, schema, self, file, trigger);
            }

            var full = At(at + 1) == ".";
            var name = full ? new Named(At(at).ToLowerInvariant(), At(at + 2).ToLowerInvariant(), at + 3) : new Named(schema, At(at).ToLowerInvariant(), at + 1);
            var use = new Use(db, name.Schema, name.Name, At(name.Next) == "(", file, self.Schema, trigger);
            return known.Contains((db, use.Schema, use.Name)) && (use.Schema, use.Name) != (self.Schema, self.Name) && (full || use.Call) ? [use] : [];
        });
    }

    /// <summary>一個檔拆成一筆一筆：表、欄位、索引、政策、view、函式各看什麼</summary>
    public List<Fact> Facts(string file)
    {
        var facts = new List<Fact>();
        var (db, schema, list) = (DbOf(file), SchemaOf(file), files[file]);
        void Put(bool holds, string kind, string name, string look, string value, string text = "") =>
            facts.AddRange(new[] { new Fact(file, kind, name, look, value, text) }.Where(_ => holds));

        var made = list.SelectMany(one => Defined(one, schema)).ToList();
        var cell = Cell().Match(file).Groups[1].Value;
        Put((cell.Length > 0) & !cell.StartsWith("migrate/", StringComparison.Ordinal) & made.Any(def => Holders.Contains(def.Kind) | (def.Kind == "schema")), "SQL 檔", file, "放在哪", Above().Replace(cell, ""));
        Put((cell.Length == 0) & made.Any(def => Holders.Contains(def.Kind) & (def.Kind != "外部表")), "SQL 檔", file, "不在 database", "是");

        var mains = made.Where(def => Mains.Contains(def.Kind)).Select(def => (def.Kind, def.Name)).Distinct().ToList();
        var shelf = Shelf().Match(file);
        Put(shelf.Success, "SQL 檔", file, "放了幾樣", mains.Count.ToString());
        Put(shelf.Success & (mains.Count == 1), "SQL 檔", file, "檔名是不是它的名字", Rule.First(Fact.Yes(mains.Any(main => main.Name == shelf.Groups[2].Value.ToLowerInvariant())), "不是"));

        var comments = list.Where(one => (one.W(0) == "comment") & (one.W(1) == "on")).Select(one =>
        {
            var at = one.Find(2, "is");
            var says = one.Toks.Skip(at + 1).Take(1).Where(tok => (at > 0) & "sb".Contains(tok.Type)).Select(tok => tok.Text.Replace("''", "'")).FirstOrDefault("");
            return (Kind: one.W(2), Name: string.Concat(one.Toks.Skip(3).Take(at - 3).Select(tok => tok.Text.ToLowerInvariant())), Says: says);
        }).ToList();
        string Said(string kind, string full) => comments.Where(one => (one.Kind == kind) & ((one.Name == full) | (one.Name == full[(full.IndexOf('.') + 1)..]))).Select(one => one.Says).LastOrDefault("");
        string Called(Stmt one)
        {
            var name = one.Named(one.Find(0, "execute") + 2, schema);
            return name.Schema + "." + name.Name;
        }
        string Body(Stmt one) => string.Join("\n", defs.Where(def => (def.Kind == "函式") & (def.Db == db) & (def.Schema + "." + def.Name == Called(one))).Take(1)
            .SelectMany(def => files[def.File]).SelectMany(other => other.Toks).Where(tok => tok.Type == 'b').Select(tok => tok.Text));
        var triggers = list.Where(one => (one.W(0) == "create") & one.Has("trigger")).ToList();

        foreach (var table in list.Where(one => (one.W(0) == "create") & Opened.Contains(one.W(1))))
        {
            var self = Defined(table, schema).First();
            var full = self.Schema + "." + self.Name;
            var columns = new List<(string Name, string Type, string Text)>();
            bool Mentions(string word) => !Common.Contains(word) & table.Toks.Any(tok => (tok.Type == 'w') & (tok.Text == word));
            var open = table.Find(0, "(");
            var deep = 0;
            var inside = Enumerable.Range(0, table.Toks.Count).Skip(open).Select(at => (At: at, Word: Fact.Yes(table.Toks[at].Type == 'o', table.W(at))))
                .Select(one => (one.At, one.Word, Deep: deep += Convert.ToInt32(one.Word == "(") - Convert.ToInt32(one.Word == ")"))).ToList();
            var end = inside.Where(one => one.Deep == 0).Select(one => one.At).Take(1).ToList();
            var cuts = inside.TakeWhile(one => one.Deep > 0).Where(one => (one.Word == ",") & (one.Deep == 1)).Select(one => one.At).Prepend(open).Concat(end).ToList();
            var items = cuts.Zip(cuts.Skip(1)).Where(pair => (open >= 0) & (pair.Second > pair.First + 1)).Select(pair => new Range(pair.First + 1, pair.Second));
            foreach (var item in items)
            {
                var words = Enumerable.Range(item.Start.Value, item.End.Value - item.Start.Value).Select(table.W).ToList();
                var text = table.Part(item);
                var key = Keys.Contains(words[0]);
                var type = words.Skip(1).TakeWhile(word => !Ends.Contains(word));
                columns.AddRange(new[] { (words[0], string.Join(" ", type), text) }.Where(_ => !key));
                var check = words.SkipWhile(word => word != "check").ToList();
                var only = (check.Where(word => char.IsLetter(word.FirstOrDefault())).Distinct().Count(Mentions) == 1) & check.Contains("type");
                Put((check.Count > 0) & ((key & only) | (!key & (words[0] == "type"))), "欄位", full + ".type", "加了 CHECK", "是", text);
                var index = !key ? $"{self.Name}_{words[0]}_key" : words[0] == "constraint" ? words.ElementAtOrDefault(1) + "" : self.Name + "_key";
                Put(words.Contains("unique"), "唯一索引", index, "說明", Said("index", self.Schema + "." + index), text);
            }
            var typed = columns.Any(column => column.Name == "type");
            Put(true, "寫了表", full, "哪一支", full, table.Text);
            Put(true, "表", full, "說明", Said("table", full), table.Text);
            Put(true, "表", full, "最後兩欄", string.Join("、", columns.TakeLast(2).Select(column => column.Name)), table.Text);
            foreach (var (column, next) in columns.Zip(columns.Skip(1).Select(column => column.Name).Append("")))
            {
                var (name, says) = (full + "." + column.Name, Said("column", full + "." + column.Name));
                Put(true, "欄位", name, "說明", says, column.Text);
                Put(typed & (says.Length > 0), "欄位", name, "說明開頭有沒有哪幾種在用", Rule.First(Fact.Yes(says.StartsWith('['), "有"), "沒有"), column.Text);
                Put(true, "欄位", name, "長度寫在型別", Fact.Yes(Sized().IsMatch(column.Type), column.Type), column.Text);
                Put(true, "欄位", name, "名稱", Fact.Yes(States.Contains(column.Name), "狀態"), column.Text);
                Put(column.Name == "account_id", "欄位", name, "下一欄", next, column.Text);
            }
            Put(true, "表", full, "Row-Level Security", Fact.Yes(list.Any(one => (one.W(0) == "alter") & one.Has("enable", "row", "level", "security") & one.Has(self.Name)), "有"), table.Text);
            Put(true, "表", full, "有沒有政策", Fact.Yes(list.Any(one => (one.W(0) == "create") & (one.W(1) == "policy") & one.Has(self.Name)), "有"), table.Text);
            Put(true, "表", full, "在哪個 schema", self.Schema, table.Text);
            var changes = list.Any(one => (one.W(0) == "grant") & one.Has("update") & one.Has(self.Name)) & columns.Any(column => column.Name == "updated_at");
            var stamps = triggers.Any(one => one.Has("update") & (one.Text.Contains("updated_at", StringComparison.Ordinal) | Body(one).Contains("updated_at", StringComparison.Ordinal)));
            Put(true, "表", full, "改的時候寫 updated_at", Fact.Yes(!changes | stamps, "有"), table.Text);
            var stoppers = triggers.Where(one => one.Has("before") | one.Has("constraint")).Select(one => (Name: Called(one), Body: Body(one)))
                .Where(one => one.Body.Contains("RAISE EXCEPTION", StringComparison.OrdinalIgnoreCase) | one.Body.Contains(".refuse(", StringComparison.Ordinal)).Select(one => one.Name).Distinct();
            Put(true, "表", full, "擋的函式有幾支", stoppers.Count().ToString(), table.Text);
        }

        foreach (var index in list.Where(one => (one.W(0) == "create") & (one.W(1) == "unique") & !Once().IsMatch(one.Text)))
            foreach (var self in Defined(index, schema))
                Put(true, "唯一索引", self.Name, "說明", Said("index", self.Schema + "." + self.Name), index.Text);
        foreach (var table in list.Where(one => (one.W(0) == "alter") & (one.W(1) == "table")))
            foreach (var name in Enumerable.Range(0, table.Toks.Count).Where(at => (table.W(at) == "add") & (table.W(at + 1) == "constraint") & (table.W(at + 3) == "unique")).Select(at => table.W(at + 2)))
                Put(true, "唯一索引", name, "說明", Said("index", schema + "." + name), table.Text);
        foreach (var policy in list.Where(one => (one.W(0) == "create") & (one.W(1) == "policy")))
        {
            var on = policy.Named(policy.Find(2, "on") + 1, schema);
            Put(true, "政策", $"{on.Schema}.{on.Name} {policy.W(2)}", "寫了什麼", policy.Text[(policy.Toks[Math.Min(on.Next, policy.Toks.Count - 1)].At - policy.Toks[0].At)..], policy.Text);
        }

        var tables = defs.Where(def => def.Kind == "表").Select(def => (def.Db, def.Schema, def.Name)).ToHashSet();
        string TopicOf(string name) => tables.Where(one => one.Db == db).Select(one => one.Name).Where(one => (name == one) | (name == "vw_" + one) | name.StartsWith(one + "_", StringComparison.Ordinal) | name.StartsWith("vw_" + one + "_", StringComparison.Ordinal)).MaxBy(one => one.Length) + "";
        string Away(Stmt one, Def self) => string.Join("、", Used(one.Toks, tables, db, schema, self, file, false).Where(use => (TopicOf(self.Name).Length > 0) & (use.Name != TopicOf(self.Name)) & !use.Call).Select(use => use.Schema + "." + use.Name).Distinct());
        foreach (var view in list.Where(one => (one.W(0) == "create") & Enumerable.Range(0, 5).Contains(one.Find(0, "view"))))
            foreach (var self in Defined(view, schema))
            {
                var (full, at) = (self.Schema + "." + self.Name, view.Find(0, "security_invoker"));
                Put(true, "寫了 view", full, "哪一支", full, view.Text);
                Put(true, "view", full, "security_invoker", Fact.Yes((at > 0) & (at < view.Find(0, "as")) & ((view.W(at + 1) != "=") | On.Contains(view.W(at + 2))), "有"), view.Text);
                Put(true, "view", full, "名字是不是 vw_ 主題名", Rule.First(Fact.Yes(self.Name == "vw_" + TopicOf(self.Name)), "不是"), view.Text);
                Put(true, "view", full, "說明", Said("view", full), view.Text);
                Put(true, "view", full, "直接用別的主題的表", Away(view, self), view.Text);
            }
        foreach (var function in list.Where(one => (one.W(0) == "create") & (Callables.Contains(one.W(1)) | Callables.Contains(one.W(3)))))
            foreach (var self in Defined(function, schema))
            {
                var full = self.Schema + "." + self.Name;
                var calls = uses.Where(use => use.Call & (use.Db == db) & (use.Schema == self.Schema) & (use.Name == self.Name)).ToList();
                var alone = calls.Where(use => (calls.Count == 1) & !use.Trigger & (use.FromSchema == self.Schema) & use.From.Contains("/schemas/", StringComparison.Ordinal) & !called.Contains(full)
                    & !Setting().IsMatch(function.Text.Split('$')[0]));
                Put(true, "寫了 SQL 函式", full, "哪一支", full, function.Text);
                Put(true, "SQL 函式", full, "只有一個地方叫", string.Concat(alone.Select(use => Folder.Name(use.From))), function.Text);
                Put(true, "SQL 函式", full, "SECURITY DEFINER", Fact.Yes(function.Has("security", "definer")), function.Text);
                var body = Sql.Cut(string.Join("\n", function.Toks.Where(tok => tok.Type == 'b').Select(tok => tok.Text))).Select(tok => tok.Text.ToLowerInvariant()).ToList();
                Put(function.Has("returns", "trigger"), "SQL 函式", full, "擋的時候丟錯丟幾次", body.Zip(body.Skip(1)).Count(pair => pair == ("raise", "exception")).ToString(), function.Text);
                Put(true, "SQL 函式", full, "直接用別的主題的表", Away(function, self), function.Text);
            }
        foreach (var type in list.Where(one => (one.W(0) == "create") & (one.W(1) == "type") & one.Has("as", "enum")))
            Put(true, "型別", type.Text.Split('(')[0], "enum", "是", type.Text);
        Put(list.Any(one => Accounts.Contains(one.W(0)) & one.Toks.Zip(one.Toks.Skip(1)).Any(pair => pair.First.Text.Equals("password", StringComparison.OrdinalIgnoreCase) & (pair.Second.Type == 's'))), "密碼", file, "直接寫在檔裡", "是");
        foreach (var (one, next) in list.Zip(list.Skip(1).Select(after => after.Text).Append("")))
            Put((Folder.Name(file) == "init.sql") & Connects().IsMatch(one.Text), "切庫", one.Text, "下一行", next);
        return facts;
    }
}
