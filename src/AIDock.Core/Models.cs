namespace AIDock.Core;

/// <summary>토큰 합계. Input에는 캐시가 포함되지 않고, Output에는 추론 토큰이 포함된다.</summary>
public readonly record struct TokenTotals(long Input, long Output, long Cache)
{
    public long Total => Input + Output + Cache;

    public static TokenTotals operator +(TokenTotals a, TokenTotals b) =>
        new(a.Input + b.Input, a.Output + b.Output, a.Cache + b.Cache);
}

public sealed record LimitWindow(string Name, double UsedPercent, DateTimeOffset? ResetsAt, DateTimeOffset UpdatedAt)
{
    public double LeftPercent => Math.Clamp(100 - UsedPercent, 0, 100);

    public bool IsExpired(DateTimeOffset now) => ResetsAt is { } reset && reset <= now;
}

public sealed record UsageSnapshot(
    TokenTotals Today,
    IReadOnlyList<LimitWindow> Limits,
    DateTimeOffset? LastActivity,
    bool Failed = false)
{
    public static readonly UsageSnapshot Error = new(default, [], null, Failed: true);
}

public interface IUsageProvider
{
    string Id { get; }
    string Name { get; }

    /// <summary>기록이 있는 폴더. 변경 감시와 감지 여부 확인에 쓴다.</summary>
    string DataDirectory { get; }

    bool IsDetected { get; }

    /// <summary>한도에 무엇이 포함되는지 알려주는 문구. 따로 알릴 것이 없으면 null.</summary>
    string? LimitScope => null;

    UsageSnapshot Read(DateTimeOffset now);
}
