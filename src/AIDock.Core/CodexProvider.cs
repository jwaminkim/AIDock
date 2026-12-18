using System.Text.Json;
using ZstdSharp;

namespace AIDock.Core;

/// <summary>Codex 세션 로그(.jsonl, 압축된 .jsonl.zst)의 token_count 이벤트에서 토큰과 한도를 읽는다.</summary>
public sealed class CodexProvider(string codexHome) : IUsageProvider
{
    private const int MaxFilesToSearchForLimits = 20;

    // Codex에서 보관 처리한 세션은 이 폴더로 옮겨진다.
    private readonly string _archive = Path.Combine(codexHome, "archived_sessions");

    // 파일 이름이 키다. 보관이나 압축으로 파일이 옮겨져도 같은 세션으로 다룬다.
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private bool _searchedForLimits;
    private DateTimeOffset _limitsTime = DateTimeOffset.MinValue;
    private IReadOnlyList<LimitWindow> _limits = [];

    public string Id => "codex";
    public string Name => "Codex";
    public string LimitScope => "한도에 ChatGPT 일반 대화는 제외";
    public string DataDirectory { get; } = Path.Combine(codexHome, "sessions");
    public bool IsDetected => Directory.Exists(DataDirectory);

    public UsageSnapshot Read(DateTimeOffset now)
    {
        var today = LogFiles.StartOfDay(now);
        foreach (var path in LogFiles.ChangedSince(DataDirectory, today, "*.jsonl*")
                     .Concat(LogFiles.ChangedSince(_archive, today, "*.jsonl*")))
            ReadFile(path);

        // 오늘 쓰지 않았더라도 마지막으로 알려진 한도는 보여준다.
        if (!_searchedForLimits)
        {
            _searchedForLimits = _limits.Count > 0 || SearchOlderFilesForLimits();
        }

        // 며칠씩 켜 두어도 지난 기록이 쌓이지 않게 한다.
        foreach (var session in _sessions.Values)
            session.Events.RemoveAll(e => e.Time < today);

        var events = _sessions.Values.SelectMany(s => s.Events).ToList();
        var total = events.Aggregate(default(TokenTotals), (sum, e) => sum + e.Tokens);
        return new UsageSnapshot(total, _limits, events.Count > 0 ? events.Max(e => e.Time) : null);
    }

    /// <returns>잠긴 파일 없이 찾아봤으면 true. 아니면 다음 주기에 다시 찾는다.</returns>
    private bool SearchOlderFilesForLimits()
    {
        var recent = LogFiles.All(DataDirectory, "*.jsonl*")
            .Concat(LogFiles.All(_archive, "*.jsonl*"))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Take(MaxFilesToSearchForLimits);
        var complete = true;
        foreach (var path in recent)
        {
            complete &= ReadFile(path);
            if (_limits.Count > 0)
                return complete;
        }
        return complete;
    }

    private bool ReadFile(string path)
    {
        var compressed = path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase);
        if (!compressed && !path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            return true;

        // 세션이 끝나면 a.jsonl이 a.jsonl.zst로 바뀐다. 같은 세션으로 묶어 두 번 더하지 않는다.
        var plainPath = compressed ? path[..^4] : path;
        var key = Path.GetFileName(plainPath);
        if (!_sessions.TryGetValue(key, out var session))
            _sessions[key] = session = new Session();

        return LogFiles.IgnoreBusy(() =>
        {
            if (!compressed)
            {
                session.Tail.Read(path, session.Clear, line => AddLine(session, line));
                return;
            }

            var stamp = File.GetLastWriteTimeUtc(path);
            if (session.CompressedStamp == stamp || File.Exists(plainPath))
                return;
            var fresh = new Session { CompressedStamp = stamp };
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var plain = new DecompressionStream(file);
                JsonlTail.ReadLines(plain, line => AddLine(fresh, line), includeLastLine: true);
                _sessions[key] = fresh;
            }
            catch (ZstdException)
            {
                // 압축 파일을 쓰는 중이면 다음 주기에 다시 읽는다.
            }
        });
    }

    private void AddLine(Session session, ReadOnlyMemory<byte> line)
    {
        if (line.Span.IndexOf("\"token_count\""u8) < 0)
            return;
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            if (root.Get("payload") is not { } payload
                || payload.Text("type") != "token_count"
                || root.Time("timestamp") is not { } time)
                return;

            if (payload.Get("rate_limits") is { } limits)
                SetLimits(limits, time);

            if (payload.Get("info") is not { } info || info.Get("last_token_usage") is not { } last)
                return;

            // 누적값이 그대로면 한도만 바뀐 반복 이벤트다.
            var cumulative = info.Get("total_token_usage")?.GetRawText();
            if (cumulative is not null && cumulative == session.Cumulative)
                return;
            session.Cumulative = cumulative;

            // input_tokens에는 캐시 토큰이 포함되어 있다.
            var cache = last.Long("cached_input_tokens") + last.Long("cache_write_input_tokens");
            session.Events.Add((time, new TokenTotals(
                Math.Max(0, last.Long("input_tokens") - cache), last.Long("output_tokens"), cache)));
        }
        catch (JsonException)
        {
            // 손상된 줄은 건너뛴다.
        }
    }

    private void SetLimits(JsonElement limits, DateTimeOffset time)
    {
        // 모델별 별도 한도는 제외하고 Codex 전체 한도만 쓴다.
        if (time < _limitsTime || (limits.Text("limit_id") ?? "codex") != "codex")
            return;

        var windows = new List<LimitWindow>();
        foreach (var name in (string[])["primary", "secondary"])
        {
            if (limits.Get(name) is { } window && window.Double("used_percent") is { } used)
            {
                var seconds = window.Long("resets_at");
                DateTimeOffset? reset = seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
                windows.Add(new LimitWindow(DisplayText.WindowName(window.Long("window_minutes")), used, reset, time));
            }
        }
        if (windows.Count == 0)
            return;
        _limits = windows;
        _limitsTime = time;
    }

    private sealed class Session
    {
        public JsonlTail Tail { get; } = new();
        public List<(DateTimeOffset Time, TokenTotals Tokens)> Events { get; } = [];
        public string? Cumulative { get; set; }
        public DateTime? CompressedStamp { get; init; }

        public void Clear()
        {
            Events.Clear();
            Cumulative = null;
        }
    }
}
