using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIDock.Core;

public sealed record RecentProject(string Directory, DateTimeOffset LastUsed);

/// <summary>Claude Code 대화 기록의 폴더와 수정 시각으로 최근에 쓴 프로젝트를 찾는다. 대화 내용은 쓰지 않는다.</summary>
public sealed partial class RecentProjects(string projectsDirectory)
{
    private const int HeadBytes = 256 * 1024;

    // 대화를 시작한 폴더는 바뀌지 않으므로 파일마다 한 번만 읽는다.
    private readonly Dictionary<string, string?> _directories = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="excluded">이미 열려 있거나 목록에 나온 폴더</param>
    public IReadOnlyList<RecentProject> Read(IEnumerable<string> excluded, int count)
    {
        if (!Directory.Exists(projectsDirectory))
            return [];
        var skip = new HashSet<string>(excluded.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        var temporary = Normalize(Path.GetTempPath());
        var result = new List<RecentProject>();
        var newest = Directory.EnumerateDirectories(projectsDirectory)
            .Select(d => new DirectoryInfo(d).EnumerateFiles("*.jsonl").MaxBy(f => f.LastWriteTimeUtc))
            .OfType<FileInfo>()
            .OrderByDescending(f => f.LastWriteTimeUtc);
        foreach (var file in newest)
        {
            if (!_directories.TryGetValue(file.FullName, out var directory))
            {
                if (!LogFiles.IgnoreBusy(() => directory = ReadDirectory(file.FullName)))
                    continue;
                _directories[file.FullName] = directory;
            }
            if (directory is null
                || !Directory.Exists(directory)
                || Normalize(directory).StartsWith(temporary, StringComparison.OrdinalIgnoreCase)
                || !skip.Add(Normalize(directory)))
                continue;
            result.Add(new RecentProject(directory, file.LastWriteTimeUtc));
            if (result.Count == count)
                break;
        }
        return result;
    }

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;

    private static string? ReadDirectory(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[(int)Math.Min(HeadBytes, stream.Length)];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var match = Cwd().Match(System.Text.Encoding.UTF8.GetString(buffer, 0, length));
        return match.Success ? JsonSerializer.Deserialize<string>(match.Groups[1].Value) : null;
    }

    [GeneratedRegex("""
        "cwd":("(?:[^"\\]|\\.)*")
        """)]
    private static partial Regex Cwd();
}
