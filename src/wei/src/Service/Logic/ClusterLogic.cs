using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;
using Wei.Service.Store;

namespace Wei.Service.Logic;

/// <summary>Postgres 本身：跟著服務開、跟著服務關，使用者不用另外裝</summary>
public sealed class ClusterLogic(string programs, string scripts, string folder)
{
    private readonly string data = Path.Combine(folder, "database");

    /// <summary>開資料庫：第一次先建好，結構要改之前先備份，交回程式用的連線</summary>
    public string Start()
    {
        Directory.CreateDirectory(folder);
        var keys = Path.Combine(folder, "keys.json");
        if (!File.Exists(Path.Combine(data, "PG_VERSION")) || !File.Exists(keys))
        {
            var made = new Dictionary<string, string>
            {
                ["wei_owner"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),
                ["wei_app"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),
            };
            var (fresh, password) = (data + ".new", Path.Combine(folder, "keys.new"));
            if (Directory.Exists(fresh))
            {
                Directory.Delete(fresh, true);
            }

            WritePrivate(password, made["wei_owner"]);
            var ended = Run("initdb", "-D", fresh, "-U", "wei_owner", "--pwfile", password, "-A", "scram-sha-256", "-E", "UTF8", "--locale=C", "--no-instructions");
            File.Delete(password);
            if (ended != 0)
            {
                throw new InvalidOperationException($"Postgres 的資料庫建不起來：initdb 結束碼 {ended}");
            }

            WritePrivate(keys, JsonSerializer.Serialize(made));
            Directory.Move(fresh, data);
        }

        var structure = Convert.ToHexString(SHA256.HashData(Directory.GetFiles(scripts, "*.sql", SearchOption.AllDirectories).Order(StringComparer.Ordinal).SelectMany(File.ReadAllBytes).ToArray()));
        var built = Path.Combine(folder, "structure");
        if (File.Exists(built) && File.ReadAllText(built) != structure)
        {
            Stop();
            var copy = data + ".before";
            if (Directory.Exists(copy))
            {
                Directory.Delete(copy, true);
            }

            foreach (var place in Directory.GetDirectories(data, "*", SearchOption.AllDirectories).Prepend(data))
            {
                Directory.CreateDirectory(Path.Combine(copy, Path.GetRelativePath(data, place)));
            }

            foreach (var file in Directory.GetFiles(data, "*", SearchOption.AllDirectories))
            {
                File.Copy(file, Path.Combine(copy, Path.GetRelativePath(data, file)));
            }
        }

        var passwords = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(keys))!;
        var running = Path.Combine(data, "postmaster.pid");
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

        using var status = new StreamReader(new FileStream(running, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var address = new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = int.Parse(status.ReadToEnd().Split('\n')[3]), Database = "postgres", Username = "wei_owner", Password = passwords["wei_owner"], Pooling = false };
        ClusterStore.Build(address, scripts, passwords);
        File.WriteAllText(built, structure);
        return new NpgsqlConnectionStringBuilder(address.ConnectionString) { Database = "wei", Username = "wei_app", Password = passwords["wei_app"], Pooling = true, MaxPoolSize = 10 }.ConnectionString;
    }

    /// <summary>關資料庫：等寫到一半的寫完</summary>
    public void Stop() => Run("pg_ctl", "stop", "-w", "-m", "fast", "-D", data);

    /// <summary>跑 Postgres 的一支程式：交回結束碼</summary>
    private int Run(string program, params string[] arguments)
    {
        var path = Path.Combine(programs, "bin", program);
        var root = Environment.IsPrivilegedProcess && !OperatingSystem.IsWindows();
        var start = new ProcessStartInfo(root ? Environment.ProcessPath! : path, root ? ["--postgres", path, .. arguments] : arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        using var process = Process.Start(start)!;
        process.WaitForExit();
        return process.ExitCode;
    }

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
