using System.Diagnostics;
using System.Text.Json;

namespace AIDock.Core;

/// <summary>
/// Claude Code가 켜진 세션마다 남기는 sessions\*.json을 읽어 작업 상태를 구분한다.
/// 그 파일은 세션이 끝나면 사라지므로, 중단을 알아내려고 마지막 상태를 따로 저장한다.
/// 공식 문서에 없는 형식이라 모르는 값이 나오면 표시하지 않는다.
/// </summary>
public sealed class ClaudeTaskTracker(string sessionsDirectory, string stateFile, Func<int, long, bool>? isAlive = null)
{
    private static readonly TimeSpan KeepStopped = TimeSpan.FromDays(7);

    private readonly Func<int, long, bool> _isAlive = isAlive ?? IsAlive;
    private readonly Lock _lock = new();
    private Dictionary<string, ClaudeTask>? _tasks;

    public bool IsDetected => Directory.Exists(sessionsDirectory);

    /// <returns>현재 작업 목록과 이번에 상태가 바뀐 작업</returns>
    public (IReadOnlyList<ClaudeTask> Tasks, IReadOnlyList<ClaudeTask> Changed) Update(DateTimeOffset now)
    {
        lock (_lock)
        {
            var old = _tasks ??= Load();
            var next = new Dictionary<string, ClaudeTask>();
            var liveProcesses = new HashSet<int>();
            foreach (var session in ReadSessions())
            {
                liveProcesses.Add(session.ProcessId);
                old.TryGetValue(session.SessionId, out var before);
                var state = session.Status switch
                {
                    "busy" => TaskState.Running,
                    "waiting" => session.WaitingFor?.Contains("permission") == true
                        ? TaskState.WaitingApproval
                        : TaskState.WaitingAnswer,
                    // 답을 기다리다 바로 끝난 것은 사용자가 거절하거나 취소한 것이라 알릴 필요가 없다.
                    _ => before?.State is TaskState.Running or TaskState.Done ? TaskState.Done : TaskState.Open,
                };
                next[session.SessionId] = before is not null && before.State == state
                    ? before with { ProcessId = session.ProcessId }
                    : new ClaudeTask(session.SessionId, session.Directory, session.ProcessId, state, session.Since);
            }

            foreach (var task in old.Values.Where(t => !next.ContainsKey(t.SessionId)))
            {
                if (task.State == TaskState.Stopped)
                {
                    if (now - task.Since < KeepStopped)
                        next[task.SessionId] = task;
                }
                // 같은 터미널에서 다른 대화로 옮겨 갔으면 중단된 것이 아니다.
                else if ((task.State == TaskState.Running || task.IsWaiting) && !liveProcesses.Contains(task.ProcessId))
                {
                    next[task.SessionId] = task with { State = TaskState.Stopped, Since = now };
                }
            }

            var changed = next.Values.Where(t => !old.TryGetValue(t.SessionId, out var b) || b.State != t.State).ToList();
            Replace(next);
            return (Sorted(), changed);
        }
    }

    /// <summary>끝난 작업을 확인했다.</summary>
    public IReadOnlyList<ClaudeTask> MarkSeen(string sessionId)
    {
        lock (_lock)
        {
            var tasks = new Dictionary<string, ClaudeTask>(_tasks ??= Load());
            if (tasks.TryGetValue(sessionId, out var task) && task.State == TaskState.Done)
                tasks[sessionId] = task with { State = TaskState.Open };
            Replace(tasks);
            return Sorted();
        }
    }

    /// <summary>중단된 작업을 목록에서만 없앤다. Claude Code의 대화 기록은 건드리지 않는다.</summary>
    public IReadOnlyList<ClaudeTask> Hide(string sessionId)
    {
        lock (_lock)
        {
            var tasks = new Dictionary<string, ClaudeTask>(_tasks ??= Load());
            if (tasks.TryGetValue(sessionId, out var task) && task.State == TaskState.Stopped)
                tasks.Remove(sessionId);
            Replace(tasks);
            return Sorted();
        }
    }

    /// <summary>터미널 탭 제목으로 쓰이는 세션 이름. 탭을 찾을 때만 쓰고 저장하거나 표시하지 않는다.</summary>
    public string? FindTerminalTitle(int processId)
    {
        string? name = null;
        LogFiles.IgnoreBusy(() =>
        {
            using var json = Parse(Path.Combine(sessionsDirectory, processId + ".json"));
            name = json?.RootElement.Text("name");
        });
        return name;
    }

    private List<ClaudeTask> Sorted() => _tasks!.Values.OrderBy(t => t.State).ThenBy(t => t.Since).ToList();

    private void Replace(Dictionary<string, ClaudeTask> tasks)
    {
        var same = _tasks!.Count == tasks.Count && tasks.All(t => _tasks.TryGetValue(t.Key, out var b) && b == t.Value);
        _tasks = tasks;
        if (!same)
            Save();
    }

    private IEnumerable<Session> ReadSessions()
    {
        if (!IsDetected)
            yield break;
        // 같은 폴더의 *.key 파일은 열지 않는다.
        foreach (var path in Directory.EnumerateFiles(sessionsDirectory, "*.json"))
        {
            Session? session = null;
            LogFiles.IgnoreBusy(() =>
            {
                using var json = Parse(path);
                session = json is null ? null : ToSession(json.RootElement);
            });
            if (session is { } found && _isAlive(found.ProcessId, found.ProcessStart))
                yield return found;
            // 쓰는 중이라 읽지 못했으면 지난 상태를 유지해야 중단된 것으로 오해하지 않는다.
            else if (session is null && int.TryParse(Path.GetFileNameWithoutExtension(path), out var id)
                     && _tasks!.Values.FirstOrDefault(t => t.IsLive && t.ProcessId == id) is { } known && _isAlive(id, 0))
                yield return new Session(known.SessionId, known.Directory, id, 0, known.State switch
                {
                    TaskState.Running => "busy",
                    TaskState.WaitingApproval or TaskState.WaitingAnswer => "waiting",
                    _ => "idle",
                }, known.State == TaskState.WaitingApproval ? "permission" : null, known.Since);
        }
    }

    private static Session? ToSession(JsonElement root)
    {
        if (root.Text("kind") != "interactive"
            || root.Text("sessionId") is not { } id
            || root.Text("cwd") is not { } directory
            || root.Text("status") is not { } status)
            return null;
        _ = long.TryParse(root.Text("procStart"), out var start);
        return new Session(id, directory, (int)root.Long("pid"), start, status, root.Text("waitingFor"),
            DateTimeOffset.FromUnixTimeMilliseconds(root.Long("statusUpdatedAt")));
    }

    private static JsonDocument? Parse(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            return JsonDocument.Parse(stream);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <param name="start">프로세스 시작 시각(FILETIME). 번호가 재사용된 다른 프로세스를 걸러낸다. 모르면 0.</param>
    private static bool IsAlive(int processId, long start)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return start == 0 || Math.Abs(process.StartTime.ToFileTimeUtc() - start) < TimeSpan.TicksPerSecond * 2;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private Dictionary<string, ClaudeTask> Load()
    {
        try
        {
            return JsonSerializer.Deserialize<List<ClaudeTask>>(File.ReadAllText(stateFile))?.ToDictionary(t => t.SessionId) ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return [];
        }
    }

    private void Save() => LogFiles.IgnoreBusy(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
        var temporary = stateFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_tasks!.Values.ToList()));
        File.Move(temporary, stateFile, overwrite: true);
    });

    private sealed record Session(
        string SessionId, string Directory, int ProcessId, long ProcessStart, string Status, string? WaitingFor, DateTimeOffset Since);
}
