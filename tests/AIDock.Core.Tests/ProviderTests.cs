using System.Text;
using AIDock.Core;
using Microsoft.Data.Sqlite;
using ZstdSharp;

namespace AIDock.Core.Tests;

public sealed class ProviderTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Now;
    private static readonly DateTimeOffset Midnight = new(Now.LocalDateTime.Date);

    private readonly string _root = Directory.CreateTempSubdirectory("AIDockTests").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Iso(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    private static string Claude(string id, int input, int output, int cacheRead, int cacheWrite, DateTimeOffset time) =>
        $$$"""{"type":"assistant","requestId":"r-{{{id}}}","timestamp":"{{{Iso(time)}}}","message":{"id":"{{{id}}}","usage":{"input_tokens":{{{input}}},"output_tokens":{{{output}}},"cache_read_input_tokens":{{{cacheRead}}},"cache_creation_input_tokens":{{{cacheWrite}}} } } }""" + "\n";

    private static string Codex(int total, int input, int cached, int output, DateTimeOffset time, double used = 10,
        long reset = 4102444800, string limitId = "codex") =>
        $$$"""{"timestamp":"{{{Iso(time)}}}","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"total_tokens":{{{total}}}},"last_token_usage":{"input_tokens":{{{input}}},"cached_input_tokens":{{{cached}}},"cache_write_input_tokens":0,"output_tokens":{{{output}}} } },"rate_limits":{"limit_id":"{{{limitId}}}","primary":{"used_percent":{{{used}}},"window_minutes":43200,"resets_at":{{{reset}}} },"secondary":null} } }""" + "\n";

    private string WriteFile(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private ClaudeProvider NewClaude() => new(_root, Path.Combine(_root, "limits.json"));

    [Fact]
    public void Claude_counts_each_response_once_across_lines_and_files()
    {
        WriteFile("projects/a/s1.jsonl", Claude("m1", 1, 20, 300, 4000, Now) + Claude("m1", 1, 20, 300, 4000, Now));
        WriteFile("projects/a/s2.jsonl", Claude("m1", 1, 20, 300, 4000, Now));
        WriteFile("projects/a/s1/subagents/x.jsonl", Claude("m2", 2, 5, 0, 0, Now));

        Assert.Equal(new TokenTotals(3, 25, 4300), NewClaude().Read(Now).Today);
    }

    [Fact]
    public void Claude_waits_for_partial_line_and_reads_only_appended_lines()
    {
        var line = Claude("m2", 5, 5, 5, 5, Now);
        var path = WriteFile("projects/a/s.jsonl", Claude("m1", 1, 1, 1, 1, Now) + line[..40]);
        var provider = NewClaude();
        Assert.Equal(4, provider.Read(Now).Today.Total);

        File.AppendAllText(path, line[40..]);
        Assert.Equal(24, provider.Read(Now).Today.Total);
        Assert.Equal(24, provider.Read(Now).Today.Total);
    }

    [Fact]
    public void Claude_ignores_yesterday_and_resets_after_midnight()
    {
        WriteFile("projects/a/s.jsonl",
            Claude("old", 100, 0, 0, 0, Midnight.AddSeconds(-1)) + Claude("new", 7, 0, 0, 0, Midnight));
        var provider = NewClaude();
        Assert.Equal(7, provider.Read(Now).Today.Total);
        Assert.Equal(0, provider.Read(Now.AddDays(1)).Today.Total);
    }

    [Fact]
    public void Claude_skips_broken_lines_and_handles_missing_folder()
    {
        Assert.Equal(0, NewClaude().Read(Now).Today.Total);
        Assert.False(NewClaude().IsDetected);

        WriteFile("projects/a/s.jsonl", "{\"usage\": broken\n" + Claude("m1", 1, 2, 3, 4, Now));
        Assert.Equal(10, NewClaude().Read(Now).Today.Total);
    }

    [Fact]
    public void Claude_reads_file_that_another_process_is_writing()
    {
        var path = WriteFile("projects/a/s.jsonl", "");
        using var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        writer.Write(Encoding.UTF8.GetBytes(Claude("m1", 1, 2, 3, 4, Now)));
        writer.Flush();
        Assert.Equal(10, NewClaude().Read(Now).Today.Total);
    }

    [Fact]
    public void Claude_handles_lines_larger_than_the_buffer()
    {
        var padding = "{\"type\":\"user\",\"text\":\"" + new string('x', 900_000) + "\"}\n";
        WriteFile("projects/a/s.jsonl", padding + Claude("m1", 1, 2, 3, 4, Now) + padding + Claude("m2", 1, 2, 3, 4, Now));
        Assert.Equal(20, NewClaude().Read(Now).Today.Total);
    }

    [Fact]
    public void Codex_separates_cache_and_skips_repeated_totals()
    {
        WriteFile("sessions/2026/a.jsonl",
            Codex(110, 100, 60, 10, Now) + Codex(110, 100, 60, 10, Now, used: 12) + Codex(170, 50, 0, 10, Now, used: 15));

        var snapshot = new CodexProvider(_root).Read(Now);
        Assert.Equal(new TokenTotals(90, 20, 60), snapshot.Today);
        var limit = Assert.Single(snapshot.Limits);
        Assert.Equal("30일", limit.Name);
        Assert.Equal(85, limit.LeftPercent);
    }

    [Fact]
    public void Codex_does_not_double_count_when_session_gets_compressed()
    {
        var content = Codex(110, 100, 60, 10, Now);
        var path = WriteFile("sessions/a.jsonl", content);
        var provider = new CodexProvider(_root);
        Assert.Equal(110, provider.Read(Now).Today.Total);

        using (var compressor = new Compressor())
            File.WriteAllBytes(path + ".zst", compressor.Wrap(Encoding.UTF8.GetBytes(content)).ToArray());
        Assert.Equal(110, provider.Read(Now).Today.Total);
        File.Delete(path);
        Assert.Equal(110, provider.Read(Now).Today.Total);
        Assert.Equal(110, new CodexProvider(_root).Read(Now).Today.Total);
    }

    [Fact]
    public void Codex_keeps_tokens_when_session_is_archived()
    {
        var path = WriteFile("sessions/2026/a.jsonl", Codex(110, 100, 60, 10, Now));
        var provider = new CodexProvider(_root);
        Assert.Equal(110, provider.Read(Now).Today.Total);

        Directory.CreateDirectory(Path.Combine(_root, "archived_sessions"));
        File.Move(path, Path.Combine(_root, "archived_sessions", "a.jsonl"));
        Assert.Equal(110, provider.Read(Now).Today.Total);
        Assert.Equal(110, new CodexProvider(_root).Read(Now).Today.Total);
    }

    [Fact]
    public void Codex_retries_incomplete_zst()
    {
        using var compressor = new Compressor();
        var full = compressor.Wrap(Encoding.UTF8.GetBytes(Codex(110, 100, 60, 10, Now))).ToArray();
        var path = Path.Combine(_root, "sessions", "a.jsonl.zst");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, full[..(full.Length / 2)]);
        var provider = new CodexProvider(_root);
        Assert.Equal(0, provider.Read(Now).Today.Total);

        File.WriteAllBytes(path, full);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        Assert.Equal(110, provider.Read(Now).Today.Total);
    }

    [Fact]
    public void Codex_shows_last_known_limit_from_older_session_without_counting_tokens()
    {
        var old = Now.AddDays(-8);
        var path = WriteFile("sessions/a.jsonl", Codex(110, 100, 60, 10, old, used: 11) + Codex(120, 5, 0, 5, old, used: 99, limitId: "other"));
        File.SetLastWriteTimeUtc(path, old.UtcDateTime);

        var snapshot = new CodexProvider(_root).Read(Now);
        Assert.Equal(0, snapshot.Today.Total);
        Assert.Equal(11, Assert.Single(snapshot.Limits).UsedPercent);
    }

    [Fact]
    public void OpenCode_sums_today_assistant_messages_only()
    {
        var provider = new OpenCodeProvider(_root);
        Assert.False(provider.IsDetected);
        Assert.Equal(0, provider.Read(Now).Today.Total);

        using (var connection = new SqliteConnection($"Data Source={Path.Combine(_root, "opencode.db")};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            var (today, old) = (Now.ToUnixTimeMilliseconds(), Midnight.AddHours(-1).ToUnixTimeMilliseconds());
            const string data = """{"role":"assistant","tokens":{"input":10,"output":2,"reasoning":3,"cache":{"read":40,"write":5}}}""";
            command.CommandText = $$"""
                CREATE TABLE message (id TEXT, time_created INTEGER, time_updated INTEGER, data TEXT);
                INSERT INTO message VALUES ('1', {{today}}, {{today}}, '{{data}}'), ('2', {{old}}, {{old}}, '{{data}}'),
                    ('3', {{today}}, {{today}}, '{"role":"user"}');
                """;
            command.ExecuteNonQuery();
        }
        Assert.Equal(new TokenTotals(10, 5, 45), provider.Read(Now).Today);
    }
}
