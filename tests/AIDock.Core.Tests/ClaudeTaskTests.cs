using System.Text.Json;
using AIDock.Core;

namespace AIDock.Core.Tests;

public sealed class ClaudeTaskTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 17, 16, 0, 0, DateTimeKind.Local));

    private readonly string _root = Directory.CreateTempSubdirectory("AIDockTests").FullName;
    private readonly HashSet<int> _dead = [];
    private ClaudeTaskTracker _tracker;

    private string Sessions => Path.Combine(_root, "sessions");
    private string StateFile => Path.Combine(_root, "tasks.json");

    public ClaudeTaskTests()
    {
        Directory.CreateDirectory(Sessions);
        _tracker = NewTracker();
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ClaudeTaskTracker NewTracker() => new(Sessions, StateFile, (id, _) => !_dead.Contains(id));

    private void Session(int pid, string status, string? waitingFor = null, string? id = null, string kind = "interactive", int minute = 0) =>
        File.WriteAllText(Path.Combine(Sessions, pid + ".json"), JsonSerializer.Serialize(new
        {
            pid, sessionId = id ?? "s" + pid, cwd = @"D:\Project\A", procStart = "1", kind, status, waitingFor, name = "비밀 제목",
            statusUpdatedAt = Now.AddMinutes(minute).ToUnixTimeMilliseconds(),
        }));

    private TaskState? State(string id = "s1") => _tracker.Update(Now).Tasks.FirstOrDefault(t => t.SessionId == id)?.State;

    [Fact]
    public void States_follow_the_session_until_the_result_is_seen()
    {
        Session(1, "idle");
        Assert.Equal(TaskState.Open, State());
        Session(1, "busy");
        Assert.Equal(TaskState.Running, State());
        Session(1, "waiting", "permission prompt");
        Assert.Equal(TaskState.WaitingApproval, State());
        Session(1, "waiting", "input needed");
        Assert.Equal(TaskState.WaitingAnswer, State());
        Session(1, "busy");
        Assert.Equal(TaskState.Running, State());
        Session(1, "idle");
        Assert.Equal(TaskState.Done, State());
        Assert.Equal(TaskState.Done, State());
        Assert.Equal(TaskState.Open, Assert.Single(_tracker.MarkSeen("s1")).State);
        Assert.Equal(TaskState.Open, State());
    }

    [Fact]
    public void Declined_request_is_not_reported_as_done()
    {
        Session(1, "waiting", "permission prompt");
        Assert.Equal(TaskState.WaitingApproval, State());
        Session(1, "idle");
        Assert.Equal(TaskState.Open, State());
    }

    [Theory]
    [InlineData("busy", true)]
    [InlineData("waiting", true)]
    [InlineData("idle", false)]
    public void Only_unfinished_work_is_reported_as_stopped(string status, bool stopped)
    {
        Session(1, status);
        State();
        File.Delete(Path.Combine(Sessions, "1.json"));
        Assert.Equal(stopped ? TaskState.Stopped : null, State());
    }

    [Fact]
    public void Killed_process_is_stopped_even_if_its_file_remains_and_survives_restart()
    {
        Session(1, "busy");
        State();
        _dead.Add(1);
        _tracker = NewTracker();
        Assert.Equal(TaskState.Stopped, State());
        Assert.Equal(TaskState.Stopped, State());

        // 같은 대화를 새 터미널에서 다시 열면 목록에서 사라진다.
        Session(2, "idle", id: "s1");
        Assert.Equal(TaskState.Open, State());
    }

    [Fact]
    public void Hidden_and_old_stopped_tasks_disappear()
    {
        Session(1, "busy");
        Session(2, "busy");
        State();
        _dead.UnionWith([1, 2]);
        Assert.Equal(2, _tracker.Update(Now).Tasks.Count);
        Assert.Equal("s2", Assert.Single(_tracker.Hide("s1")).SessionId);
        Assert.Empty(_tracker.Update(Now.AddDays(8)).Tasks);
    }

    [Fact]
    public void Switching_conversation_in_the_same_terminal_is_not_stopped()
    {
        Session(1, "busy");
        State();
        Session(1, "idle", id: "other");
        Assert.Equal("other", Assert.Single(_tracker.Update(Now).Tasks).SessionId);
    }

    [Fact]
    public void Half_written_file_keeps_the_last_state()
    {
        Session(1, "busy");
        State();
        File.WriteAllText(Path.Combine(Sessions, "1.json"), "{\"pid\":");
        Assert.Equal(TaskState.Running, State());
    }

    [Fact]
    public void Background_sessions_are_ignored_and_titles_are_not_saved()
    {
        Session(1, "busy");
        Session(2, "busy", kind: "background");
        Assert.Single(_tracker.Update(Now).Tasks);
        Assert.Equal("비밀 제목", _tracker.FindTerminalTitle(1));
        Assert.DoesNotContain("name", File.ReadAllText(StateFile), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Changes_are_reported_once()
    {
        Session(1, "busy");
        Assert.Single(_tracker.Update(Now).Changed);
        Assert.Empty(_tracker.Update(Now).Changed);
        Session(1, "idle");
        Assert.Equal(TaskState.Done, Assert.Single(_tracker.Update(Now).Changed).State);
    }

    [Fact]
    public void Recent_projects_skip_open_missing_and_temporary_folders()
    {
        var projects = Path.Combine(_root, "projects");
        // 임시 폴더 아래는 제외되므로 실제로 있는 다른 폴더를 쓴다.
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var system = Environment.SystemDirectory;
        void Add(string name, string directory, int day)
        {
            var file = Path.Combine(Directory.CreateDirectory(Path.Combine(projects, name)).FullName, "x.jsonl");
            File.WriteAllText(file, "{\"type\":\"summary\"}\n" + JsonSerializer.Serialize(new { cwd = directory }) + "\n");
            File.SetLastWriteTime(file, Now.LocalDateTime.AddDays(-day));
        }
        Add("a", windows, 2);
        Add("b", system, 1);
        Add("c", @"D:\없는 폴더", 0);
        Add("d", _root, 0);

        Assert.Equal([system, windows], new RecentProjects(projects).Read([], 3).Select(p => p.Directory));
        Assert.Equal([windows], new RecentProjects(projects).Read([system + "\\"], 3).Select(p => p.Directory));
        Assert.Equal([system], new RecentProjects(projects).Read([], 1).Select(p => p.Directory));
    }

    [Fact]
    public void Task_texts()
    {
        Assert.Equal(@"D:\PersonalProjects\AIDock", DisplayText.ShortPath(@"D:\PersonalProjects\AIDock"));
        Assert.Equal(@"D:\…\공통 모듈\API 정리", DisplayText.ShortPath(@"D:\Project\사내시스템\서버\소스\공통 모듈\API 정리", 26));
        Assert.Equal(@"C:\", DisplayText.ShortPath(@"C:\"));
        Assert.Null(DisplayText.Elapsed(Now, Now));
        Assert.Equal("3분", DisplayText.Elapsed(Now.AddMinutes(-3), Now));
        Assert.Equal("1시간 5분", DisplayText.Elapsed(Now.AddMinutes(-65), Now));
        Assert.Equal(["오늘", "어제", "12/12"], new[] { 0, 1, 5 }.Select(d => DisplayText.LastUsed(Now.AddDays(-d), Now)));
    }
}
