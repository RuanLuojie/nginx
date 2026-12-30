using System.Text;
using System.Text.RegularExpressions;

namespace Shared;

/// <summary>指令裡的一步：跑哪一個、後面的字、會動到哪些檔、那時在哪個資料夾</summary>
internal sealed record Step
{
    /// <summary>跑的是哪一個：不帶路徑、副檔名</summary>
    public string Verb { get; init; } = "";
    public List<string> Rest { get; init; } = [];
    /// <summary>用 &gt; 導進去的檔</summary>
    public List<string> Into { get; init; } = [];
    /// <summary>照它的用法會寫到的檔</summary>
    public List<string> Written { get; init; } = [];
    /// <summary>照它的用法會不見的檔（刪掉、搬走）</summary>
    public List<string> Gone { get; init; } = [];
    /// <summary>複製、搬過去的來源</summary>
    public List<string> From { get; init; } = [];
    /// <summary>用 heredoc 餵進去的字</summary>
    public List<string> Fed { get; init; } = [];
    /// <summary>直接改在原檔（例：sed -i）</summary>
    public bool Edits { get; init; }
    /// <summary>在別的地方跑（例：docker、ssh）：路徑不一定是這台電腦的</summary>
    public bool Away { get; init; }
    public string Folder { get; init; } = "";
}

/// <summary>指令裡用 ;、|、&amp;、換行隔開的一段：照原本寫的字，變數還沒換</summary>
internal sealed record Piece
{
    public List<string> Words { get; } = [];
    public List<string> Into { get; } = [];
    public List<string> Fed { get; } = [];
    /// <summary>$( ) 裡面的指令</summary>
    public List<string> Inner { get; } = [];
    /// <summary>開了頭、內文還沒讀到的 heredoc 用哪個字結尾</summary>
    public List<string> Tags { get; } = [];
}

/// <summary>看懂一個指令（Bash、PowerShell）：拆成一步一步，每一步會寫到、拿掉哪些檔</summary>
internal static partial class Shell
{
    public static readonly HashSet<string> Interpreters = new(StringComparer.OrdinalIgnoreCase) { "node", "python", "python3", "py", "perl", "ruby", "deno", "bun" };
    /// <summary>再開一層指令的：後面的字也是指令</summary>
    private static readonly HashSet<string> Shells = new(StringComparer.OrdinalIgnoreCase) { "bash", "sh", "zsh", "powershell", "pwsh", "cmd", "eval" };
    private static readonly HashSet<string> Starts = new(StringComparer.OrdinalIgnoreCase) { "do", "then", "else", "elif", "if", "while", "until", "!", "time", "sudo", "env", "command", "exec", "nohup", "export", "&", "@" };
    /// <summary>帶著別的指令跑的指令：後面那一個才是真正要跑的</summary>
    private static readonly HashSet<string> Carriers = new(StringComparer.OrdinalIgnoreCase) { "docker", "wsl", "ssh", "find", "xargs", "timeout", "git" };
    private static readonly HashSet<string> Elsewhere = new(StringComparer.OrdinalIgnoreCase) { "docker", "wsl", "ssh" };
    private static readonly HashSet<string> Copies = new(StringComparer.OrdinalIgnoreCase) { "cp", "install", "Copy-Item" };
    private static readonly HashSet<string> Moves = new(StringComparer.OrdinalIgnoreCase) { "mv", "Move-Item", "Rename-Item" };
    private static readonly HashSet<string> Writers = new(StringComparer.OrdinalIgnoreCase) { "tee", "Set-Content", "Add-Content", "Out-File", "New-Item", "Tee-Object" };
    private static readonly HashSet<string> Removers = new(StringComparer.OrdinalIgnoreCase) { "rm", "Remove-Item" };
    private static readonly HashSet<string> Goes = new(StringComparer.OrdinalIgnoreCase) { "cd", "pushd", "Set-Location" };
    private static readonly HashSet<string> PathOptions = new(StringComparer.OrdinalIgnoreCase) { "-path", "-literalpath", "-filepath", "-destination", "-newname" };
    private static readonly HashSet<string> GitWrites = ["apply", "restore", "mv", "rm"];

    /// <summary>指令裡的變數：換回它的值</summary>
    [GeneratedRegex(@"\$\{?(\w+)\}?")]
    private static partial Regex Variable();

    /// <summary>heredoc 的開頭：知道內文到哪裡為止</summary>
    [GeneratedRegex(@"\G<<-?[ \t]*(['""\\]?)(\w+)\1?")]
    private static partial Regex Heredoc();

    /// <summary>直接改在原檔的選項：sed、perl 帶了它才會改到檔</summary>
    [GeneratedRegex(@"^-[A-Za-z]*i|^--in-place")]
    private static partial Regex InPlace();

    /// <summary>heredoc 的內文：at 是內文前面的換行；text 那一組是內文，沒有結尾的一路到底</summary>
    private static Match Body(string command, int at, string tag) => new Regex(@"\G\n?(?:(?<text>[\s\S]*?)(?<=\n)[ \t]*" + tag + @"[ \t]*\r?(?=\n|\)|$)|(?<text>[\s\S]*))").Match(command, at);

    /// <summary>「$(」到哪裡結束：裡面的引號、括號、heredoc 都算在裡面，交回右括號的位置</summary>
    private static int Closing(string command, int at, char escape)
    {
        var tags = new List<string>();
        for (var deep = 0; at < command.Length; at++)
        {
            var one = command[at];
            if (one == escape)
            {
                at++;
            }
            else if (one is '"' or '\'')
            {
                for (at++; at < command.Length && command[at] != one; at++)
                {
                    if (one == '"' && command[at] == escape)
                    {
                        at++;
                    }
                    else if (one == '"' && command[at] == '$' && at + 1 < command.Length && command[at + 1] == '(')
                    {
                        at = Closing(command, at + 1, escape);
                    }
                }
            }
            else if (one == '<' && escape == '\\' && Heredoc().Match(command, at) is { Success: true } tag)
            {
                tags.Add(tag.Groups[2].Value);
                at += tag.Length - 1;
            }
            else if (one == '\n' && tags.Count > 0)
            {
                foreach (var name in tags)
                {
                    at += Body(command, at, name).Length;
                }

                tags.Clear();
                at--;
            }
            else if (one == '(')
            {
                deep++;
            }
            else if (one == ')' && --deep == 0)
            {
                return at;
            }
        }

        return command.Length - 1;
    }

    /// <summary>拆成一步一步：變數換成值、跟著 cd 換資料夾；$( )、bash -c 裡面的也拆；known 是外面那一層設過的變數</summary>
    public static List<Step> Steps(string command, string folder, bool power, Dictionary<string, string>? known = null)
    {
        known ??= [];
        var steps = new List<Step>();
        var pieces = new List<Piece> { new() };
        var letters = new StringBuilder();
        var escape = power ? '`' : '\\';
        var (reading, writing) = (false, false);
        string Open(string word) => Variable().Replace(word, match => known.GetValueOrDefault(match.Groups[1].Value, match.Value));
        void End()
        {
            if (reading)
            {
                (writing ? pieces[^1].Into : pieces[^1].Words).Add(letters.ToString());
            }

            writing = writing && !reading;
            letters.Clear();
            reading = false;
        }

        int Nested(int at)
        {
            var end = Closing(command, at + 1, escape);
            pieces[^1].Inner.Add(command[Math.Min(at + 2, end)..end]);
            letters.Append(command, at, end - at + 1);
            return end;
        }

        for (var at = 0; at < command.Length; at++)
        {
            var one = command[at];
            var next = at + 1 < command.Length ? command[at + 1] : '\0';
            if (power && one == '@' && next is '"' or '\'' && command.IndexOf("\n" + next + "@", at, StringComparison.Ordinal) is var stop && stop > at)
            {
                letters.Append(command, at + 2, stop - at - 2);
                (reading, at) = (true, stop + 2);
            }
            else if (one is '"' or '\'')
            {
                for (at++; at < command.Length && command[at] != one; at++)
                {
                    if (one == '"' && command[at] == '$' && at + 1 < command.Length && command[at + 1] == '(')
                    {
                        at = Nested(at);
                        continue;
                    }

                    if (one == '"' && command[at] == escape && at + 1 < command.Length && command[at + 1] is '"' or '\\' or '$' or '`')
                    {
                        at++;
                    }

                    letters.Append(command[at]);
                }

                reading = true;
            }
            else if (one == escape && next != '\0')
            {
                if (next is not ('\n' or '\r'))
                {
                    letters.Append(next);
                    reading = true;
                }

                at++;
            }
            else if (one == '$' && next == '(')
            {
                (at, reading) = (Nested(at), true);
            }
            else if (one == '#' && !reading && (at == 0 || char.IsWhiteSpace(command[at - 1])))
            {
                at = (command.IndexOf('\n', at) is var line && line < 0 ? command.Length : line) - 1;
            }
            else if (one == '<' && next == '<' && !power)
            {
                var tag = Heredoc().Match(command, at);
                if (!tag.Success)
                {
                    at += 2;
                    continue;
                }

                End();
                pieces[^1].Tags.Add(tag.Groups[2].Value);
                at += tag.Length - 1;
            }
            else if (one == '>')
            {
                var other = reading && letters.Length == 1 && letters[0] is >= '2' and <= '9';
                if (reading && letters.Length == 1 && char.IsDigit(letters[0]))
                {
                    letters.Clear();
                    reading = false;
                }

                End();
                at += next == '>' ? 1 : 0;
                if (at + 1 < command.Length && command[at + 1] == '&')
                {
                    at++;
                }

                writing = !other;
            }
            else if (one == '\n' && pieces.Exists(piece => piece.Tags.Count > 0))
            {
                End();
                foreach (var piece in pieces)
                {
                    foreach (var tag in piece.Tags)
                    {
                        var body = Body(command, at, tag);
                        piece.Fed.Add(body.Groups["text"].Value);
                        at += body.Length;
                    }

                    piece.Tags.Clear();
                }

                at--;
                pieces.Add(new());
            }
            else if (one is '{' or '}' && (reading || (one == '{' && next == '}')))
            {
                letters.Append(one);
                reading = true;
            }
            else if (one is ';' or '|' or '&' or '\n' or '(' or ')' or '{' or '}')
            {
                End();
                writing = one == '&' && next == '>' && writing;
                pieces.Add(new());
            }
            else if (char.IsWhiteSpace(one) || (power && one == ','))
            {
                End();
            }
            else
            {
                letters.Append(one);
                reading = true;
            }
        }

        End();
        foreach (var piece in pieces.Where(piece => piece.Words.Count + piece.Into.Count + piece.Fed.Count > 0))
        {
            steps.AddRange(piece.Inner.SelectMany(inner => Steps(inner, folder, power, known)));
            var words = piece.Words.ConvertAll(Open);
            if (words.Count > 2 && (words[0] == "for" || words[0].Equals("foreach", StringComparison.OrdinalIgnoreCase)))
            {
                words.RemoveAt(0);
            }

            if (words.Count > 2 && words[1] == "in")
            {
                known[piece.Words[piece.Words.IndexOf("in") - 1].TrimStart('$')] = string.Join(" ", words.Skip(2));
                continue;
            }

            if (words.Count > 2 && words[1] == "=" && piece.Words[0].StartsWith('$'))
            {
                known[piece.Words[0].TrimStart('$')] = string.Join(" ", words.Skip(2));
                words.RemoveRange(0, 2);
            }

            while (words.Count > 0 && (Starts.Contains(words[0]) || Regex.IsMatch(words[0], @"^\$?\w+=")))
            {
                if (words[0].Split('=', 2) is [var name, var value])
                {
                    known[name.TrimStart('$')] = value;
                }

                words.RemoveAt(0);
            }

            var verb = Path.GetFileNameWithoutExtension(words.FirstOrDefault(""));
            var away = Elsewhere.Contains(verb);
            if (Carriers.Contains(verb) && words.FindIndex(1, word => Copies.Contains(word) || Moves.Contains(word) || Writers.Contains(word) || word == "sed" || Interpreters.Contains(Path.GetFileNameWithoutExtension(word)) || Shells.Contains(word)) is var real && real > 0)
            {
                words.RemoveRange(0, real);
                verb = Path.GetFileNameWithoutExtension(words[0]);
            }

            var rest = words.Skip(1).ToList();
            var plain = rest.Where(word => !word.StartsWith('-')).ToList();
            var named = rest.Zip(rest.Skip(1)).Where(pair => PathOptions.Contains(pair.First)).Select(pair => pair.Second).ToList();
            var paths = named.Count > 0 ? named : plain;
            var edits = verb is "sed" or "perl" && rest.Exists(InPlace().IsMatch);
            var (written, gone, from) = (new List<string>(), new List<string>(), new List<string>());
            if (edits)
            {
                var programs = rest.Exists(word => word is "-e" or "-f" || word.StartsWith("--expression", StringComparison.Ordinal));
                written = rest.Where((word, at) => !word.StartsWith('-') && (at == 0 || rest[at - 1] is not ("-e" or "-f"))).Skip(programs ? 0 : 1).SelectMany(word => word.Split(' ')).ToList();
            }
            else if (Copies.Contains(verb) || Moves.Contains(verb))
            {
                (written, from) = (paths.TakeLast(1).ToList(), plain.SkipLast(1).ToList());
                gone = Moves.Contains(verb) ? paths.SkipLast(1).ToList() : [];
            }
            else if (Writers.Contains(verb))
            {
                written = named.Count > 0 || verb == "tee" ? paths : plain.Take(1).ToList();
            }
            else if (verb == "touch")
            {
                written = plain;
            }
            else if (Removers.Contains(verb))
            {
                gone = paths;
            }
            else if (verb == "git" && (GitWrites.Contains(plain.FirstOrDefault("")) || (rest.Contains("checkout") && rest.Contains("--"))))
            {
                written = ["."];
            }

            steps.Add(new Step { Verb = verb, Rest = rest, Into = piece.Into.ConvertAll(Open), Written = written, Gone = gone, From = from, Fed = piece.Fed, Edits = edits, Away = away, Folder = folder });
            if (Goes.Contains(verb) && plain.Count > 0)
            {
                folder = Path.IsPathRooted(plain[0]) || plain[0] is ['$' or '~' or '%', ..] ? plain[0] : folder + "/" + plain[0];
            }

            if (Shells.Contains(verb))
            {
                steps.AddRange(Steps(string.Join(" ", rest.SkipWhile(word => word.StartsWith('-') || word.StartsWith('/'))), folder, verb.StartsWith('p'), known).Select(step => step with { Away = step.Away || away }));
            }
        }

        return steps;
    }
}
