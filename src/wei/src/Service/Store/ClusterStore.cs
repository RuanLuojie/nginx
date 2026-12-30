using Npgsql;

namespace Wei.Service.Store;

/// <summary>資料庫的結構：第一次開、換版時建好，舊的資料照樣在</summary>
public static class ClusterStore
{
    /// <summary>建資料庫的結構：照 init.sql 的順序跑每一個檔，已經有的不動</summary>
    public static void Build(NpgsqlConnectionStringBuilder address, string scripts, Dictionary<string, string> passwords)
    {
        var connection = new NpgsqlConnection(address.ConnectionString);
        connection.Open();
        foreach (var line in File.ReadLines(Path.Combine(scripts, "init.sql")).Where(line => line.Length > 0 && !line.StartsWith("--")))
        {
            if (line.StartsWith(@"\c "))
            {
                connection.Dispose();
                connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(address.ConnectionString) { Database = line[3..].Trim() }.ConnectionString);
                connection.Open();
                continue;
            }

            var text = line.StartsWith(@"\i ") ? File.ReadAllText(Path.Combine(scripts, line[3..].Trim())) : line;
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
