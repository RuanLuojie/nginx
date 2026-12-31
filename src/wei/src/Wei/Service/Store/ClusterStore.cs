using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Wei.Service.Store;

/// <summary>資料庫的結構：第一次開、換版時建好，舊的資料照樣在</summary>
public static class ClusterStore
{
    /// <summary>包在程式裡的 SQL：檔名是從 database/Postgres/ 算起的位置</summary>
    private static readonly SortedDictionary<string, string> Scripts = new(typeof(ClusterStore).Assembly.GetManifestResourceNames().Where(name => name.EndsWith(".sql")).ToDictionary(name => name.Replace('\\', '/'), name =>
    {
        using var reader = new StreamReader(typeof(ClusterStore).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }), StringComparer.Ordinal);

    /// <summary>這一版的結構：SQL 有一個字不一樣就不一樣</summary>
    public static string Structure() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(Scripts.Select(file => file.Key + file.Value)))));

    /// <summary>建資料庫的結構：照 init.sql 的順序跑每一個檔，已經有的不動</summary>
    public static void Build(NpgsqlConnectionStringBuilder address, Dictionary<string, string> passwords)
    {
        var connection = new NpgsqlConnection(address.ConnectionString);
        connection.Open();
        foreach (var line in Scripts["init.sql"].Split('\n').Where(line => line.Length > 0 && !line.StartsWith("--")))
        {
            if (line.StartsWith(@"\c "))
            {
                connection.Dispose();
                connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(address.ConnectionString) { Database = line[3..].Trim() }.ConnectionString);
                connection.Open();
                continue;
            }

            var text = line.StartsWith(@"\i ") ? Scripts[line[3..].Trim()] : line;
            foreach (var (name, password) in passwords)
            {
                text = text.Replace($":'{name}'", $"'{password}'");
            }

            try
            {
                using var command = new NpgsqlCommand(text, connection);
                command.ExecuteNonQuery();
            }
            catch (PostgresException e) when (e.SqlState is "42710" or "42P04")
            {
                continue;
            }
        }

        connection.Dispose();
    }
}
