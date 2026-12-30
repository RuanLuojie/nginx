using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Wei;

/// <summary>整個專案的 .cs：每個名字在哪幾個檔被提到、資料庫的模型有哪些；一個檔拆成一筆一筆</summary>
internal sealed partial class Sources
{
    /// <summary>比對 DbSet 型別：找出資料庫有哪些模型</summary>
    [GeneratedRegex(@"^DbSet<([\w.]+)>\??$")]
    private static partial Regex Set();

    /// <summary>比對分層字尾：由檔名得知在哪一層</summary>
    [GeneratedRegex("(Controller|Service|Logic|Store)$")]
    private static partial Regex Layered();

    /// <summary>比對不該用的方法開頭：Store 寫入名稱要照規則</summary>
    [GeneratedRegex("^(Update|Save|Upsert|Edit)(?=[A-Z]|$)")]
    private static partial Regex Unwanted();

    /// <summary>比對批次寫入名稱：檢查名稱裡有沒有表名</summary>
    [GeneratedRegex("^(Insert|Delete)(.+)List$")]
    private static partial Regex Listed();

    /// <summary>比對讀取呼叫：找出直接讀表的地方</summary>
    [GeneratedRegex(@"^\w+\.(\w+)\..*(?<=\.)(Where|FirstOrDefault|First|Single|SingleOrDefault|Any|AsNoTracking|Select|ToList|Find|Count)(Async)?$", RegexOptions.Singleline)]
    private static partial Regex Reading();

    /// <summary>比對 Async 字尾：比名稱時不受它影響</summary>
    [GeneratedRegex("Async$")]
    private static partial Regex Waited();

    /// <summary>比對多寫的文件標籤：註解只要一行摘要</summary>
    [GeneratedRegex("<(param|returns|exception|remarks)")]
    private static partial Regex Extra();

    /// <summary>比對摘要格式：確認寫成名稱和目的</summary>
    [GeneratedRegex("<summary>[^：]+：.+</summary>")]
    private static partial Regex Purpose();

    /// <summary>比對別的語言的執行檔：C# 不組另一種語言來跑</summary>
    [GeneratedRegex(@"^(?:.*[\\/])?(?:powershell|pwsh|cmd|bash|sh|python3?|node|wscript|cscript)(?:\.exe)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Foreign();

    /// <summary>比對單字：畫面檔裡提到的名字也算有人叫</summary>
    [GeneratedRegex(@"\w+")]
    private static partial Regex Word();

    /// <summary>每一層不能直接叫的層</summary>
    static readonly Dictionary<string, string[]> Skipped = new() { ["Controller"] = ["Logic", "Store"], ["Store"] = ["Logic", "Service"], ["Logic"] = ["Service"] };

    static readonly HashSet<string> Middle = ["Controller", "Service", "Logic"];
    static readonly HashSet<string> Entries = ["Controller", "Store"];
    static readonly Dictionary<string, string> Looks = new() { ["Controller"] = "三層碰資料庫", ["Service"] = "三層碰資料庫", ["Logic"] = "三層碰資料庫", ["Store"] = "Store 碰資料庫" };
    static readonly HashSet<string> Connections = ["NpgsqlConnection", "NpgsqlCommand", "NpgsqlDataSource"];
    static readonly HashSet<string> Writing = ["SaveChanges", "SaveChangesAsync", "ExecuteUpdate", "ExecuteDelete", "ExecuteUpdateAsync", "ExecuteDeleteAsync"];
    static readonly HashSet<string> Work = ["GroupBy", "OrderBy", "OrderByDescending", "Sum", "Average", "Count", "Max", "Min"];
    static readonly HashSet<SyntaxKind> Forced = [SyntaxKind.PartialKeyword, SyntaxKind.OverrideKeyword, SyntaxKind.ExternKeyword, SyntaxKind.AbstractKeyword];
    static readonly HashSet<SyntaxKind> Open = [SyntaxKind.PublicKeyword, SyntaxKind.InternalKeyword, SyntaxKind.ProtectedKeyword];
    static readonly HashSet<SyntaxKind> Notes = [SyntaxKind.SingleLineCommentTrivia, SyntaxKind.MultiLineCommentTrivia];
    static readonly HashSet<SyntaxKind> Documents = [SyntaxKind.SingleLineDocumentationCommentTrivia, SyntaxKind.MultiLineDocumentationCommentTrivia];

    /// <summary>EF Core 產生的 DbContext 都有的一句</summary>
    const string Scaffolded = "partial void OnModelCreatingPartial(ModelBuilder ";

    readonly Dictionary<string, SyntaxNode> files;
    readonly ILookup<string, string> mentions;
    readonly Dictionary<string, string> sets;
    readonly HashSet<string> tables;
    readonly HashSet<string> generated;

    /// <param name="texts">每一個 .cs 檔和它的內容；檔名是從專案資料夾算起、用 / 隔開的</param>
    /// <param name="pages">每一個畫面檔和它的內容：畫面也會叫到方法</param>
    public Sources(IEnumerable<KeyValuePair<string, string>> texts, IEnumerable<KeyValuePair<string, string>> pages)
    {
        var written = texts.ToList();
        var contexts = written.Where(file => file.Value.Contains(Scaffolded, StringComparison.Ordinal)).ToLookup(file => Path.GetDirectoryName(file.Key), file => file.Value);
        generated = written.Where(file => Generated(file.Key, file.Value, contexts[Path.GetDirectoryName(file.Key)])).Select(file => file.Key).ToHashSet();
        files = written.AsParallel().ToDictionary(file => file.Key, file => CSharpSyntaxTree.ParseText(file.Value).GetRoot());
        mentions = files.SelectMany(file => Names(file.Value).Select(name => (Name: name, File: file.Key)))
            .Concat(pages.SelectMany(page => Word().Matches(page.Value).Select(found => (Name: found.Value, File: page.Key)))).ToLookup(one => one.Name, one => one.File);
        sets = files.Values.SelectMany(root => root.DescendantNodes().OfType<PropertyDeclarationSyntax>())
            .Select(property => (property.Identifier.Text, Found: Set().Match(property.Type.ToString()))).Where(one => one.Found.Success)
            .GroupBy(one => one.Text, one => one.Found.Groups[1].Value.Split('.')[^1]).ToDictionary(group => group.Key, group => group.Last());
        tables = sets.Values.Where(type => !type.StartsWith("vw_", StringComparison.Ordinal)).ToHashSet();
    }

    /// <summary>列出提到的名字：知道誰在用誰</summary>
    static IEnumerable<string> Names(SyntaxNode node) => node.DescendantNodes().OfType<SimpleNameSyntax>().Select(name => name.Identifier.Text);

    /// <summary>列出呼叫式：看方法叫了什麼</summary>
    static IEnumerable<string> Calls(SyntaxNode node) => node.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(call => call.Expression.ToString());

    /// <summary>判斷有無指定修飾詞：分辨不能併掉的方法</summary>
    static bool Has(SyntaxTokenList modifiers, HashSet<SyntaxKind> kinds) => modifiers.Any(modifier => kinds.Contains(modifier.Kind()));

    /// <summary>判斷有沒有 tuple 型別：找出用 tuple 傳的地方</summary>
    static bool Tuple(IEnumerable<SyntaxNode> nodes) => nodes.OfType<TupleTypeSyntax>().Any();

    /// <summary>電腦產生的：開頭寫著自動產生的，和 EF Core 從資料庫產生的（它不寫開頭那一行），都不用人改</summary>
    public static bool Generated(string file, string text, IEnumerable<string> beside)
    {
        var head = text[..Math.Min(text.Length, 2000)];
        return head.Contains("AUTO-GENERATED", StringComparison.Ordinal) || head.Contains("<auto-generated", StringComparison.Ordinal)
            || text.Contains(Scaffolded, StringComparison.Ordinal)
            || beside.Any(context => context.Contains(Scaffolded, StringComparison.Ordinal) && context.Contains($"DbSet<{Path.GetFileNameWithoutExtension(file)}>", StringComparison.Ordinal));
    }

    /// <summary>一個檔拆成一筆一筆：類別、方法各看什麼；電腦產生的不看</summary>
    public List<Fact> Facts(string file)
    {
        var facts = new List<Fact>();
        var trees = new[] { files[file] }.Where(_ => !generated.Contains(file)).ToList();
        var layer = Layered().Match(Path.GetFileNameWithoutExtension(file)).Value;
        void Put(bool holds, string kind, string name, string look, string value, SyntaxNode at)
        {
            if (holds)
            {
                facts.Add(new Fact("寫檔", file, kind, name, look, value, at.ToString()));
            }
        }

        foreach (var type in trees.SelectMany(tree => tree.DescendantNodes()).OfType<TypeDeclarationSyntax>())
        {
            var (name, head) = (type.Identifier.Text, type.WithMembers([]));
            Put(true, "類別", name, "註解", Note(type), head);
            var parts = type.Members.OfType<FieldDeclarationSyntax>().Select(field => (TypeSyntax?)field.Declaration.Type)
                .Concat(type.Members.OfType<ConstructorDeclarationSyntax>().Select(made => made.ParameterList).Append(type.ParameterList)
                    .OfType<ParameterListSyntax>().SelectMany(list => list.Parameters).Select(parameter => parameter.Type))
                .OfType<TypeSyntax>().Select(part => part.ToString()).Distinct();
            Put(true, "類別", name, "跳過的層", string.Join("、", parts.Where(part => Skipped.GetValueOrDefault(layer, []).Any(skip => part.EndsWith(skip, StringComparison.Ordinal)))), head);
            Put(type.Parent is not TypeDeclarationSyntax, "類別", name, Looks.GetValueOrDefault(layer, "別的地方碰資料庫"),
                string.Join("、", Names(type).Where(used => used.EndsWith("DbContext", StringComparison.Ordinal) | Connections.Contains(used)).Distinct()), head);
        }
        foreach (var method in trees.SelectMany(tree => tree.DescendantNodes()).OfType<MethodDeclarationSyntax>())
        {
            var owners = method.Ancestors().OfType<TypeDeclarationSyntax>().ToList();
            var (called, name) = (method.Identifier.Text, string.Concat(owners.Take(1).Select(owner => owner.Identifier.Text)) + "." + method.Identifier.Text);
            var open = Has(method.Modifiers, Open);
            var forced = Has(method.Modifiers, Forced) | (method.ExplicitInterfaceSpecifier != null) | (method.AttributeLists.Count > 0) | (open & owners.Take(1).Any(owner => owner.BaseList != null));
            var parted = owners.Any(owner => owner.Modifiers.Any(SyntaxKind.PartialKeyword));
            var callers = mentions[called].Where(where => open | parted | (where == file)).ToList();
            var alone = !forced & !Names(method).Contains(called) & (!open | !Entries.Contains(layer)) & (callers.Count == 1) & callers.Contains(file);
            Put(true, "方法", name, "同一層只有一個地方叫", Fact.Yes(alone, Folder.Name(file)), method);
            Put(true, "方法", name, "註解", Note(method), method);
            var inside = new SyntaxNode?[] { method.Body, method.ExpressionBody }.OfType<SyntaxNode>().SelectMany(body => body.DescendantTrivia());
            Put(true, "方法", name, "裡面的註解", Fact.Yes(inside.Any(note => Notes.Contains(note.Kind())), "有"), method);
            Put(true, "方法", name, "用 tuple 傳", Fact.Yes(Tuple(method.ReturnType.DescendantNodesAndSelf()) | Tuple(method.ParameterList.DescendantNodes())), method);

            var started = method.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(word => word.Ancestors().TakeWhile(above => above != method).Any(above =>
                above is ObjectCreationExpressionSyntax { Type: var made } && made.ToString().EndsWith("ProcessStartInfo", StringComparison.Ordinal)
                || above is InvocationExpressionSyntax { Expression: var call } && call.ToString().EndsWith("Process.Start", StringComparison.Ordinal)
                || above is AssignmentExpressionSyntax { Left: var set } && set.ToString().EndsWith("FileName", StringComparison.Ordinal)));
            Put(true, "方法", name, "叫別的語言", string.Join("、", started.Select(word => word.Token.ValueText).Where(word => Foreign().IsMatch(word)).Distinct()), method);

            var (store, bare) = (layer == "Store", Waited().Replace(called, ""));
            var writes = store & Calls(method).Any(call => Writing.Contains(call.Split('.')[^1]));
            Put(store, "Store 方法", name, "名字開頭", Unwanted().Match(called).Value, method);
            Put(writes, "Store 方法", name, "寫入的名字", bare, method);
            var listed = Listed().Match(bare);
            Put(writes & listed.Success, "Store 方法", name, "寫入的名字裡有沒有表名", Fact.Yes(tables.Any(table => table.Replace("_", "").Equals(listed.Groups[2].Value, StringComparison.OrdinalIgnoreCase)), "有"), method);
            var read = Calls(method).Select(call => Reading().Match(call)).Where(found => found.Success).Select(found => found.Groups[1].Value)
                .Where(set => sets.ContainsKey(set) & tables.Contains(sets.GetValueOrDefault(set, ""))).Distinct();
            Put(store & !called.StartsWith("Insert", StringComparison.Ordinal) & !called.StartsWith("Delete", StringComparison.Ordinal), "Store 方法", name, "直接讀表", string.Join("、", read), method);
            var work = method.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(call => call.Expression).OfType<MemberAccessExpressionSyntax>().Select(call => call.Name.Identifier.Text).Where(Work.Contains).Distinct();
            Put(Middle.Contains(layer), "方法", name, "自己分組排序計數", string.Join("、", work), method);
            var whole = method.ParameterList.Parameters.Where(parameter => tables.Contains((parameter.Type + "").TrimEnd('?')) & !parameter.AttributeLists.ToString().Contains("Bind", StringComparison.Ordinal)).Select(parameter => parameter.Identifier.Text);
            Put(layer == "Controller", "入口", name, "收表的型別沒寫收哪幾欄", string.Join("、", whole), method);
            Put(layer.Length > 0, "寫了 " + layer, name, "哪一支", name, method);
        }
        return facts;
    }

    /// <summary>上面的註解：對的是空的；沒寫、超過一行、不是「名稱：目的」、多寫參數的，回哪裡不對</summary>
    static string Note(SyntaxNode node)
    {
        var written = node.GetLeadingTrivia().Where(note => Documents.Contains(note.Kind())).Select(note => "///" + note.ToFullString()).LastOrDefault("");
        var lines = written.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
        return written.Length == 0 ? "沒有寫"
            : Extra().IsMatch(written) ? "寫了參數、回傳值"
            : lines.Count > 1 ? $"寫了 {lines.Count} 行"
            : Purpose().IsMatch(written) ? "" : "不是「名稱：目的」";
    }
}
