using System.IO;
using AIDock.Core;

namespace AIDock.App;

/// <summary>색으로 구분하는 글자 조각</summary>
public sealed record StatusPart(string Text, TaskState State)
{
    // 화면 읽기 프로그램이 읽는 이름
    public override string ToString() => Text;
}

public sealed record TaskView(
    string Id, string Name, string Status, string Detail, string Path, string FullPath, TaskState State)
{
    public bool IsStopped => State == TaskState.Stopped;

    public override string ToString() => $"{Name}, {Status}{Detail}, {FullPath}";
}

public sealed record RecentView(string Name, string LastUsed, string Path, string FullPath)
{
    public override string ToString() => $"{Name}, {LastUsed}, {FullPath}";
}

/// <summary>작업 구역에 보여줄 내용. 확인할 작업만 바로 보이고 나머지는 접힌다.</summary>
public sealed record TasksView(
    IReadOnlyList<StatusPart> Summary, IReadOnlyList<TaskView> Attention,
    IReadOnlyList<TaskView> Running, IReadOnlyList<TaskView> Open)
{
    public bool IsEmpty => Attention.Count + Running.Count + Open.Count == 0;

    public static TasksView From(IReadOnlyList<ClaudeTask> tasks, DateTimeOffset now)
    {
        // 같은 폴더에서 여러 개를 켜면 번호를 붙인다. 상태가 바뀌어도 번호가 바뀌지 않게 고정된 순서로 매긴다.
        var names = new Dictionary<string, string>();
        foreach (var group in tasks.OrderBy(t => t.SessionId, StringComparer.Ordinal).GroupBy(t => t.Directory, StringComparer.OrdinalIgnoreCase))
        {
            var number = 0;
            foreach (var task in group)
                names[task.SessionId] = ++number == 1 ? FolderName(task.Directory) : $"{FolderName(task.Directory)} ({number})";
        }

        var views = tasks.Select(t => new TaskView(
            t.SessionId, names[t.SessionId], Label(t.State), Detail(t, now),
            DisplayText.ShortPath(t.Directory), t.Directory, t.State)).ToList();
        (string Name, TaskState State, int Count)[] counts =
        [
            ("중단됨", TaskState.Stopped, tasks.Count(t => t.State == TaskState.Stopped)),
            ("답변 대기", TaskState.WaitingApproval, tasks.Count(t => t.IsWaiting)),
            ("완료", TaskState.Done, tasks.Count(t => t.State == TaskState.Done)),
            ("작업 중", TaskState.Running, tasks.Count(t => t.State == TaskState.Running)),
        ];
        if (tasks.All(t => t.State != TaskState.WaitingAnswer))
            counts[1].Name = "승인 대기";
        var summary = counts.Where(c => c.Count > 0)
            .Select((c, i) => new StatusPart($"{(i > 0 ? ", " : "")}{c.Name} {c.Count}", c.State)).ToList();
        return new TasksView(summary,
            views.Where(v => v.State < TaskState.Running).ToList(),
            views.Where(v => v.State == TaskState.Running).ToList(),
            views.Where(v => v.State == TaskState.Open).ToList());
    }

    public static string FolderName(string directory) =>
        System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(directory)) is { Length: > 0 } name ? name : directory;

    public static string Label(TaskState state) => state switch
    {
        TaskState.Stopped => "중단됨",
        TaskState.WaitingApproval => "승인 대기",
        TaskState.WaitingAnswer => "답변 대기",
        TaskState.Done => "완료, 확인 필요",
        TaskState.Running => "작업 중",
        _ => "열려 있음",
    };

    private static string Detail(ClaudeTask task, DateTimeOffset now)
    {
        var elapsed = DisplayText.Elapsed(task.Since, now);
        return ", " + task.State switch
        {
            TaskState.Stopped => (elapsed is null ? "방금" : elapsed + " 전") + " 터미널이 꺼짐",
            TaskState.Done or TaskState.Open => elapsed is null ? "방금" : elapsed + " 전",
            _ => elapsed is null ? "방금" : elapsed + "째",
        };
    }

    public bool Equals(TasksView? other) => other is not null && Summary.SequenceEqual(other.Summary)
        && Attention.SequenceEqual(other.Attention) && Running.SequenceEqual(other.Running) && Open.SequenceEqual(other.Open);

    public override int GetHashCode() => HashCode.Combine(Attention.Count, Running.Count, Open.Count);
}
