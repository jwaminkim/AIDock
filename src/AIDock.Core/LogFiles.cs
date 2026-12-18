namespace AIDock.Core;

internal static class LogFiles
{
    private static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
    };

    public static DateTimeOffset StartOfDay(DateTimeOffset now) => new(now.LocalDateTime.Date);

    public static IEnumerable<string> All(string directory, string pattern) =>
        Directory.Exists(directory) ? Directory.EnumerateFiles(directory, pattern, Recursive) : [];

    // 열려 있는 파일은 폴더 목록의 수정 시각이 늦게 바뀔 수 있어 파일마다 직접 조회한다.
    public static List<string> ChangedSince(string directory, DateTimeOffset since, string pattern) =>
        All(directory, pattern).Where(path => File.GetLastWriteTimeUtc(path) >= since.UtcDateTime).ToList();

    /// <summary>다른 프로그램이 잠갔거나 방금 지운 파일은 다음 주기에 다시 읽는다.</summary>
    /// <returns>끝까지 읽었으면 true</returns>
    public static bool IgnoreBusy(Action read)
    {
        try
        {
            read();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
