using System.Globalization;

namespace AIDock.Core;

public enum LimitLevel { Normal, Warning, Critical, Expired }

/// <summary>화면 시안의 표시 형식.</summary>
public static class DisplayText
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Tokens(long value) => value switch
    {
        >= 999_995_000 => (value / 1e9).ToString("0.00", Invariant) + "B",
        >= 999_950 => (value / 1e6).ToString("0.00", Invariant) + "M",
        >= 1_000 => (value / 1e3).ToString("0.0", Invariant) + "K",
        _ => value.ToString(Invariant),
    };

    // Claude Code의 /usage와 바로 비교할 수 있게 사용한 양을 앞세운다.
    public static string Used(LimitWindow window) => $"{UsedWhole(window)}% 사용";

    public static string Left(LimitWindow window) => $"{100 - UsedWhole(window)}% 남음";

    private static int UsedWhole(LimitWindow window) =>
        (int)Math.Round(100 - window.LeftPercent, MidpointRounding.AwayFromZero);

    public static string Duration(TimeSpan span)
    {
        var minutes = (long)Math.Max(0, Math.Ceiling(span.TotalMinutes));
        var (days, hours) = (minutes / 1440, minutes % 1440 / 60);
        return days > 0 ? $"{days}일 {hours}시간" : hours > 0 ? $"{hours}시간 {minutes % 60}분" : $"{minutes}분";
    }

    public static string When(DateTimeOffset time, DateTimeOffset now)
    {
        var local = time.LocalDateTime;
        return local.ToString(local.Date == now.LocalDateTime.Date ? "HH:mm" : "M'/'d HH:mm", Invariant);
    }

    public static string Reset(DateTimeOffset time, DateTimeOffset now) =>
        (time.LocalDateTime.Date == now.LocalDateTime.Date ? "오늘 " : "") + When(time, now) + " 초기화";

    public static string Updated(DateTimeOffset time, DateTimeOffset now)
    {
        var minutes = (int)(now - time).TotalMinutes;
        return minutes < 1 ? "방금 갱신" : minutes < 60 ? $"{minutes}분 전 갱신"
            : When(time, now) + (IsStale(time, now) ? " 기준" : " 갱신");
    }

    /// <summary>하루 넘게 갱신되지 않아 지금 값과 다를 수 있다.</summary>
    public static bool IsStale(DateTimeOffset updated, DateTimeOffset now) => now - updated >= TimeSpan.FromDays(1);

    /// <summary>지금까지 지난 시간. 1분이 안 되면 null.</summary>
    public static string? Elapsed(DateTimeOffset since, DateTimeOffset now)
    {
        var minutes = (long)(now - since).TotalMinutes;
        var (days, hours) = (minutes / 1440, minutes % 1440 / 60);
        return minutes < 1 ? null : days > 0 ? $"{days}일" : hours > 0 ? $"{hours}시간 {minutes % 60}분" : $"{minutes}분";
    }

    public static string LastUsed(DateTimeOffset time, DateTimeOffset now) =>
        (now.LocalDateTime.Date - time.LocalDateTime.Date).Days switch
        {
            0 => "오늘",
            1 => "어제",
            _ => time.LocalDateTime.ToString("M'/'d", Invariant),
        };

    /// <summary>오늘이면 "3시간 전", 그 전이면 "어제"나 날짜</summary>
    public static string Ago(DateTimeOffset time, DateTimeOffset now)
    {
        var span = now - time;
        if (span < TimeSpan.FromMinutes(1))
            return "방금";
        if (span < TimeSpan.FromHours(1))
            return $"{(int)span.TotalMinutes}분 전";
        return time.LocalDateTime.Date == now.LocalDateTime.Date ? $"{(int)span.TotalHours}시간 전" : LastUsed(time, now);
    }

    /// <summary>길면 가운데 폴더를 줄인다. 드라이브와 마지막 폴더는 항상 남긴다.</summary>
    public static string ShortPath(string path, int width = 46)
    {
        var parts = path.Split('\\').ToList();
        for (var cut = false; parts.Count > (cut ? 3 : 2) && Width(string.Join('\\', parts)) > width; cut = true)
        {
            if (cut)
                parts.RemoveAt(2);
            else
                parts[1] = "…";
        }
        return string.Join('\\', parts);
    }

    // 한글은 영문보다 약 두 배 넓다.
    private static int Width(string text) => text.Sum(c => c >= 0x1100 ? 2 : 1);

    public static string WindowName(long minutes) => minutes switch
    {
        <= 0 => "사용",
        _ when minutes % 1440 == 0 => $"{minutes / 1440}일",
        _ when minutes % 60 == 0 => $"{minutes / 60}시간",
        _ => $"{minutes}분",
    };

    public static LimitLevel Level(LimitWindow window, DateTimeOffset now) =>
        window.IsExpired(now) ? LimitLevel.Expired
        : window.LeftPercent <= 5 ? LimitLevel.Critical
        : window.LeftPercent <= 20 ? LimitLevel.Warning
        : LimitLevel.Normal;
}
