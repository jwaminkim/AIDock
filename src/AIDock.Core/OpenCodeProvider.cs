using Microsoft.Data.Sqlite;

namespace AIDock.Core;

/// <summary>OpenCode의 SQLite DB에서 오늘 토큰을 읽는다. 한도 정보는 제공되지 않는다.</summary>
public sealed class OpenCodeProvider(string dataDirectory) : IUsageProvider
{
    private readonly string _database = Path.Combine(dataDirectory, "opencode.db");

    public string Id => "opencode";
    public string Name => "OpenCode";
    public string DataDirectory => dataDirectory;
    public bool IsDetected => File.Exists(_database);

    public UsageSnapshot Read(DateTimeOffset now)
    {
        if (!IsDetected)
            return new UsageSnapshot(default, [], null);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _database,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 2,
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(SUM(json_extract(data, '$.tokens.input')), 0),
                   COALESCE(SUM(json_extract(data, '$.tokens.output')), 0)
                     + COALESCE(SUM(json_extract(data, '$.tokens.reasoning')), 0),
                   COALESCE(SUM(json_extract(data, '$.tokens.cache.read')), 0)
                     + COALESCE(SUM(json_extract(data, '$.tokens.cache.write')), 0),
                   MAX(time_updated)
            FROM message
            WHERE time_created >= $today AND json_extract(data, '$.role') = 'assistant'
            """;
        command.Parameters.AddWithValue("$today", LogFiles.StartOfDay(now).ToUnixTimeMilliseconds());
        using var reader = command.ExecuteReader();
        reader.Read();
        return new UsageSnapshot(
            new TokenTotals(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2)),
            [],
            reader.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)));
    }
}
