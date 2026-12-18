using System.Text.Json;

namespace AIDock.Core;

/// <summary>Claude Code의 세션 로그에서 오늘 토큰을, 보조 프로그램이 저장한 파일에서 한도를 읽는다.</summary>
public sealed class ClaudeProvider(string configDirectory, string limitsFile) : IUsageProvider
{
    private readonly Dictionary<string, JsonlTail> _files = new(StringComparer.OrdinalIgnoreCase);

    // 같은 응답이 여러 줄(때로는 여러 파일)에 기록되므로 응답 단위로 하나만 남긴다.
    private readonly Dictionary<string, (DateTimeOffset Time, TokenTotals Tokens)> _responses = [];

    public string Id => "claude";
    public string Name => "Claude Code";
    public string LimitScope => "한도에 Claude.ai 사용량 포함";
    public string DataDirectory { get; } = Path.Combine(configDirectory, "projects");
    public bool IsDetected => Directory.Exists(DataDirectory);

    /// <summary>끄면 저장된 한도가 있어도 표시하지 않는다.</summary>
    public bool LimitsEnabled { get; set; }

    public UsageSnapshot Read(DateTimeOffset now)
    {
        var today = LogFiles.StartOfDay(now);
        foreach (var old in _responses.Where(r => r.Value.Time < today).Select(r => r.Key).ToList())
            _responses.Remove(old);

        foreach (var path in LogFiles.ChangedSince(DataDirectory, today, "*.jsonl"))
        {
            if (!_files.TryGetValue(path, out var tail))
                _files[path] = tail = new JsonlTail();
            LogFiles.IgnoreBusy(() => tail.Read(path, () => { }, line => AddLine(line, today)));
        }

        var total = _responses.Values.Aggregate(default(TokenTotals), (sum, r) => sum + r.Tokens);
        DateTimeOffset? last = _responses.Count > 0 ? _responses.Values.Max(r => r.Time) : null;
        return new UsageSnapshot(total, LimitsEnabled ? ClaudeLimitStore.Read(limitsFile) : [], last);
    }

    private void AddLine(ReadOnlyMemory<byte> line, DateTimeOffset today)
    {
        if (line.Span.IndexOf("\"usage\""u8) < 0)
            return;
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            if (root.Text("type") != "assistant"
                || root.Get("message") is not { } message
                || message.Get("usage") is not { } usage
                || root.Time("timestamp") is not { } time
                || time < today)
                return;

            var tokens = new TokenTotals(
                usage.Long("input_tokens"),
                usage.Long("output_tokens"),
                usage.Long("cache_read_input_tokens") + usage.Long("cache_creation_input_tokens"));
            var key = message.Text("id") is { } id ? $"{id}|{root.Text("requestId")}" : root.Text("uuid");
            if (key is null)
                return;
            if (!_responses.TryGetValue(key, out var existing) || tokens.Total > existing.Tokens.Total)
                _responses[key] = (time, tokens);
        }
        catch (JsonException)
        {
            // 손상된 줄은 건너뛴다.
        }
    }
}
