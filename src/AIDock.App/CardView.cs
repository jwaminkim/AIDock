using System.Windows;
using AIDock.Core;

namespace AIDock.App;

public sealed record LimitView(string Name, string Used, string Left, string Reset, string Remaining, LimitLevel Level, double Percent)
{
    // 화면 읽기 프로그램이 읽는 이름
    public override string ToString() => $"{Name} {Used}{Left}, {Reset}";

    public GridLength Filled => new(Percent, GridUnitType.Star);
    public GridLength Rest => new(100 - Percent, GridUnitType.Star);

    public static LimitView From(LimitWindow window, DateTimeOffset now)
    {
        var level = DisplayText.Level(window, now);
        var name = window.Name + " 한도";
        if (level == LimitLevel.Expired)
            return new(name, "갱신 필요", "", DisplayText.When(window.ResetsAt!.Value, now) + "에 초기화됨", "", level, 0);
        var left = $" ({DisplayText.Left(window)})";
        var used = 100 - window.LeftPercent;
        return window.ResetsAt is { } reset
            ? new(name, DisplayText.Used(window), left, DisplayText.Reset(reset, now),
                DisplayText.Duration(reset - now) + " 남음", level, used)
            : new(name, DisplayText.Used(window), left, "초기화 시각 정보 없음", "", level, used);
    }
}

/// <summary>위젯에서 AI 하나를 보여주는 데 필요한 문자열과 상태.</summary>
public sealed record CardView(
    string Name, string? Scope, string Updated, bool IsOld, IReadOnlyList<LimitView> Limits, string? Note,
    string Input, string Output, string Cache,
    string MiniStrong, string MiniRest, LimitLevel MiniLevel)
{
    public override string ToString() => Name;

    // 한도 목록도 내용으로 비교한다. 기본 동작은 목록 객체가 같은지만 본다.
    public bool Equals(CardView? other) => other is not null
        && (Name, Scope, Updated, IsOld) == (other.Name, other.Scope, other.Updated, other.IsOld)
        && (Note, Input, Output, Cache) == (other.Note, other.Input, other.Output, other.Cache)
        && (MiniStrong, MiniRest, MiniLevel) == (other.MiniStrong, other.MiniRest, other.MiniLevel)
        && Limits.SequenceEqual(other.Limits);

    public override int GetHashCode() => HashCode.Combine(Name, Updated);

    public static CardView From(IUsageProvider provider, UsageSnapshot? snapshot, DateTimeOffset now)
    {
        if (snapshot is null || snapshot.Failed)
        {
            var note = snapshot is null ? "기록을 읽는 중입니다" : "기록을 읽지 못했습니다";
            return new(provider.Name, null, "", false, [], note, "-", "-", "-", "", note, LimitLevel.Normal);
        }

        var limits = snapshot.Limits.Select(l => LimitView.From(l, now)).ToList();
        var (strong, rest, level) = ("", "오늘 " + DisplayText.Tokens(snapshot.Today.Total), LimitLevel.Normal);
        if (snapshot.Limits.Count > 0)
        {
            // 접었을 때는 기간이 가장 짧은 한도 하나만 보여준다. Claude Code는 5시간 한도다. 한도 목록은 짧은 기간부터 들어 있다.
            var shortest = snapshot.Limits[0];
            var view = LimitView.From(shortest, now);
            (strong, rest, level) = ($"{shortest.Name} {view.Used}", ", " + view.Reset, view.Level);
        }

        var updated = snapshot.Limits.Count > 0 ? snapshot.Limits.Max(l => l.UpdatedAt) : snapshot.LastActivity;
        // 초기화 시각이 지났거나 하루 넘게 갱신되지 않은 한도는 눈에 띄게 표시한다.
        var isOld = snapshot.Limits.Any(l => l.IsExpired(now) || DisplayText.IsStale(l.UpdatedAt, now));
        return new(provider.Name,
            limits.Count > 0 ? provider.LimitScope : null,
            updated is { } time ? DisplayText.Updated(time, now) : "오늘 사용 없음",
            isOld,
            limits,
            limits.Count > 0 ? null : MissingLimitNote(provider),
            DisplayText.Tokens(snapshot.Today.Input),
            DisplayText.Tokens(snapshot.Today.Output),
            DisplayText.Tokens(snapshot.Today.Cache),
            strong, rest, level);
    }

    private static string MissingLimitNote(IUsageProvider provider) => provider is ClaudeProvider claude
        ? claude.LimitsEnabled ? "한도 정보 없음. Claude Code에서 응답을 받으면 표시됩니다" : "한도 표시가 꺼져 있습니다"
        : "한도 정보 없음";
}
