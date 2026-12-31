using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wei.Service.Models;
using Wei.Service.Store;

namespace Wei.Service.Logic;

/// <summary>Postgres 本身：跟著服務開、跟著服務關，使用者不用另外裝；old 是 0.10.0 把 PLAN 放在哪裡</summary>
public sealed class ClusterLogic(string programs, string folder, string old)
{
    /// <summary>nobody 的編號（Linux）：服務是 root 開的時候，Postgres 用這個身分跑</summary>
    public const int Nobody = 65534;

    /// <summary>開資料庫：第一次用、結構要改，都在旁邊另做一份，做好、核對過才換上；上一支服務做到一半當掉的，它留下的 Postgres 先關掉再重做；沒做成的，原本那一份照舊；交回程式用的連線</summary>
    public string Start()
    {
        Directory.CreateDirectory(folder);
        var (data, next, before, keys) = (Path.Combine(folder, "database"), Path.Combine(folder, "database.new"), Path.Combine(folder, "database.before"), Path.Combine(folder, "keys.json"));
        var (structure, done) = (ClusterStore.Structure(), Path.Combine(data, "structure"));
        if (!Directory.Exists(data) && File.Exists(Path.Combine(next, "structure")))
        {
            Directory.Move(next, data);
        }

        var fresh = !Directory.Exists(data);
        if (!File.Exists(done) || File.ReadAllText(done) != structure)
        {
            if (!fresh)
            {
                Stop();
            }

            while (Removal.Within(Path.Combine(folder, "service")) is { Count: > 0 } left)
            {
                foreach (var unfinished in left)
                {
                    unfinished.Kill();
                    unfinished.WaitForExit();
                }
            }

            if (Directory.Exists(next))
            {
                Directory.Delete(next, true);
            }

            if (fresh)
            {
                var made = new Dictionary<string, string>
                {
                    ["wei_owner"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),
                    ["wei_app"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),
                };
                var password = Path.Combine(folder, "keys.new");
                WritePrivate(password, made["wei_owner"]);
                var ended = Run("initdb", "-D", next, "-U", "wei_owner", "--pwfile", password, "-A", "scram-sha-256", "-E", "UTF8", "--locale=C", "--no-instructions");
                File.Delete(password);
                if (ended != 0)
                {
                    throw new InvalidOperationException($"Postgres 的資料庫建不起來：initdb 結束碼 {ended}");
                }

                WritePrivate(keys, JsonSerializer.Serialize(made));
            }
            else
            {
                foreach (var place in Directory.GetDirectories(data, "*", SearchOption.AllDirectories).Prepend(data))
                {
                    Directory.CreateDirectory(Path.Combine(next, Path.GetRelativePath(data, place)));
                    if (!OperatingSystem.IsWindows())
                    {
                        File.SetUnixFileMode(Path.Combine(next, Path.GetRelativePath(data, place)), File.GetUnixFileMode(place));
                    }
                }

                foreach (var file in Directory.GetFiles(data, "*", SearchOption.AllDirectories).Where(file => Path.GetFileName(file) != "postmaster.pid"))
                {
                    File.Copy(file, Path.Combine(next, Path.GetRelativePath(data, file)));
                }

                if (Environment.IsPrivilegedProcess && !OperatingSystem.IsWindows())
                {
                    foreach (var made in Directory.GetFileSystemEntries(next, "*", SearchOption.AllDirectories).Prepend(next))
                    {
                        if (ChangeOwner(made, Nobody, Nobody) != 0)
                        {
                            throw new IOException($"{made}：{Marshal.GetLastPInvokeErrorMessage()}");
                        }
                    }
                }
            }

            try
            {
                var owner = Open("database.new");
                ClusterStore.Build(owner, JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(keys))!);
                if (fresh && File.Exists(Path.Combine(old, "data.json")))
                {
                    var versions = new Installed(folder).Programs;
                    foreach (var running in Directory.Exists(versions) ? Directory.GetDirectories(versions).Where(one => !AppContext.BaseDirectory.StartsWith(one + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).SelectMany(Removal.Within) : [])
                    {
                        running.Kill();
                        running.WaitForExit();
                    }

                    var kept = JsonNode.Parse(File.ReadAllText(Path.Combine(old, "data.json")))!;
                    foreach (var feature in kept["plans"]!.AsArray().Where(feature => Path.IsPathFullyQualified(feature!["project"]!.GetValue<string>())))
                    {
                        feature!["project"] = Path.GetFullPath(feature["project"]!.GetValue<string>());
                    }

                    var why = new PlanStore(new DbContextOptionsBuilder<WeiContext>().UseNpgsql(new NpgsqlConnectionStringBuilder(owner.ConnectionString) { Database = "wei" }.ConnectionString, npgsql => npgsql.UseVector()).Options).MovePlanList(kept.ToJsonString());
                    if (why.Length > 0)
                    {
                        throw new InvalidDataException("舊的 PLAN 搬不過來，一筆都沒有搬，舊的檔沒有動；對不上的是：\n" + why);
                    }
                }

                File.WriteAllText(Path.Combine(next, "structure"), structure);
            }
            finally
            {
                Stop("database.new");
            }

            if (!fresh)
            {
                if (Directory.Exists(before))
                {
                    Directory.Delete(before, true);
                }

                Directory.Move(data, before);
            }

            Directory.Move(next, data);
        }

        var given = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(keys))!["wei_app"];
        return new NpgsqlConnectionStringBuilder(Open("database").ConnectionString) { Database = "wei", Username = "wei_app", Password = given, Pooling = true, MaxPoolSize = 10 }.ConnectionString;
    }

    /// <summary>開其中一份資料庫：交回建表帳號的連線；已經開著的直接用</summary>
    private NpgsqlConnectionStringBuilder Open(string which)
    {
        var data = Path.Combine(folder, which);
        if (Run("pg_ctl", "status", "-D", data) != 0)
        {
            using var free = new TcpListener(IPAddress.Loopback, 0);
            free.Start();
            var port = ((IPEndPoint)free.LocalEndpoint).Port;
            free.Stop();
            if (Run("pg_ctl", "start", "-w", "-D", data, "-l", Path.Combine(folder, "postgres.log"), "-o", $"-p {port} -c listen_addresses=127.0.0.1 -c unix_socket_directories= -c shared_buffers=32MB -c max_connections=20 -c log_min_messages=fatal") != 0)
            {
                throw new InvalidOperationException("Postgres 開不起來：" + Path.Combine(folder, "postgres.log"));
            }
        }

        using var status = new StreamReader(new FileStream(Path.Combine(data, "postmaster.pid"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var password = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(folder, "keys.json")))!["wei_owner"];
        return new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = int.Parse(status.ReadToEnd().Split('\n')[3]), Database = "postgres", Username = "wei_owner", Password = password, Pooling = false };
    }

    /// <summary>關資料庫：等寫到一半的寫完</summary>
    public void Stop(string which = "database") => Run("pg_ctl", "stop", "-w", "-m", "fast", "-D", Path.Combine(folder, which));

    /// <summary>跑 Postgres 的一支程式：交回結束碼</summary>
    private int Run(string program, params string[] arguments)
    {
        var path = Path.Combine(programs, "bin", program);
        var root = Environment.IsPrivilegedProcess && !OperatingSystem.IsWindows();
        var start = new ProcessStartInfo(root ? Environment.ProcessPath! : path, root ? ["postgres", path, .. arguments] : arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        using var process = Process.Start(start)!;
        process.WaitForExit();
        return process.ExitCode;
    }

    /// <summary>換檔案的擁有者（Linux）：Postgres 只開自己擁有的資料夾</summary>
    [DllImport("libc", EntryPoint = "lchown", SetLastError = true)]
    private static extern int ChangeOwner([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int user, int group);

    /// <summary>寫只有自己讀得到的檔：密碼別的帳號看不到</summary>
    private static void WritePrivate(string path, string text)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var writer = new StreamWriter(path, options);
        writer.Write(text);
    }
}
