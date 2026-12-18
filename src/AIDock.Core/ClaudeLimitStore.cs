using System.Text.Json;

namespace AIDock.Core;

/// <summary>
/// Claude Code가 statusLine에 넘긴 JSON에서 한도만 꺼내 저장하고 읽는다.
/// 보조 프로그램(ClaudeBridge)도 이 파일을 함께 컴파일한다.
/// </summary>
public static class ClaudeLimitStore
{
    private static readonly (string Key, string Name)[] Windows = [("five_hour", "5시간"), ("seven_day", "7일")];

    // 같은 기간인데 사용률이 내려간 값은 보통 쉬고 있던 다른 세션의 옛 값이다.
    // 다만 한도가 중간에 초기화될 수도 있으므로, 기존 값이 이만큼 오래되면 받아들인다.
    private static readonly TimeSpan AcceptLowerAfter = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan SameReset = TimeSpan.FromMinutes(2);

    public static List<LimitWindow> ParseStatusLine(string json, DateTimeOffset now)
    {
        using var document = JsonDocument.Parse(json);
        var result = new List<LimitWindow>();
        if (document.RootElement.Get("rate_limits") is not { } limits)
            return result;
        foreach (var (key, name) in Windows)
        {
            if (limits.Get(key) is { } window
                && window.Double("used_percentage") is { } used
                && window.Double("resets_at") is { } reset)
                result.Add(new LimitWindow(name, used, DateTimeOffset.FromUnixTimeSeconds((long)reset), now));
        }
        return result;
    }

    public static List<LimitWindow> Merge(IReadOnlyList<LimitWindow> saved, IReadOnlyList<LimitWindow> incoming)
    {
        var result = new List<LimitWindow>();
        foreach (var (_, name) in Windows)
        {
            var old = saved.FirstOrDefault(w => w.Name == name);
            var fresh = incoming.FirstOrDefault(w => w.Name == name);
            if ((old is null || fresh is null ? fresh ?? old : Newer(old, fresh)) is { } window)
                result.Add(window);
        }
        return result;
    }

    private static LimitWindow Newer(LimitWindow old, LimitWindow fresh)
    {
        if (old.IsExpired(fresh.UpdatedAt))
            return fresh;
        if (fresh.IsExpired(fresh.UpdatedAt))
            return old;
        if (fresh.UpdatedAt - old.UpdatedAt > AcceptLowerAfter)
            return fresh;
        var difference = fresh.ResetsAt - old.ResetsAt;
        if (difference > SameReset)
            return fresh;
        if (difference < -SameReset)
            return old;
        return fresh.UsedPercent >= old.UsedPercent ? fresh : old;
    }

    public static List<LimitWindow> Read(string path)
    {
        try
        {
            // 읽는 동안에도 보조 프로그램이 새 파일로 바꿀 수 있게 삭제 공유를 허용한다.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream);
            return document.RootElement.EnumerateArray().Select(w => new LimitWindow(
                w.GetProperty("name").GetString()!,
                w.GetProperty("used").GetDouble(),
                DateTimeOffset.FromUnixTimeSeconds(w.GetProperty("resetsAt").GetInt64()),
                DateTimeOffset.FromUnixTimeSeconds(w.GetProperty("updatedAt").GetInt64()))).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                      or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // 아직 없거나 손상된 파일은 "한도 정보 없음"으로 다룬다. 다음 응답 때 새로 기록된다.
            return [];
        }
    }

    public static void Write(string path, IEnumerable<LimitWindow> windows)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Environment.ProcessId}.tmp";
        using (var stream = File.Create(temporary))
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var window in windows)
            {
                writer.WriteStartObject();
                writer.WriteString("name", window.Name);
                writer.WriteNumber("used", window.UsedPercent);
                writer.WriteNumber("resetsAt", window.ResetsAt!.Value.ToUnixTimeSeconds());
                writer.WriteNumber("updatedAt", window.UpdatedAt.ToUnixTimeSeconds());
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // 다른 세션이나 앱이 같은 순간에 쓰는 중이면 잠시 후 다시 시도한다.
                if (attempt == 5)
                {
                    File.Delete(temporary);
                    throw;
                }
                Thread.Sleep(20);
            }
        }
    }
}
