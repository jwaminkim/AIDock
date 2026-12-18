namespace AIDock.Core;

public sealed record TaskUpdate(
    IReadOnlyList<ClaudeTask> Tasks, IReadOnlyList<ClaudeTask> Changed, IReadOnlyList<RecentProject> Recent);

/// <summary>세션 파일이 바뀌면 바로, 강제 종료처럼 파일이 바뀌지 않는 경우에 대비해 5초마다 작업 상태를 확인한다.</summary>
public sealed class TaskMonitor(ClaudeTaskTracker tracker, RecentProjects projects, string sessionsDirectory) : IDisposable
{
    private const int RecentCount = 3;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan RecentInterval = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private FileSystemWatcher? _watcher;

    /// <summary>백그라운드 스레드에서 호출된다.</summary>
    public event Action<TaskUpdate>? Updated;

    /// <summary>백그라운드 스레드에서 호출된다.</summary>
    public event Action<Exception>? ReadFailed;

    public void Start()
    {
        if (Directory.Exists(sessionsDirectory))
        {
            _watcher = new FileSystemWatcher(sessionsDirectory, "*.json");
            _watcher.Changed += (_, _) => Refresh();
            _watcher.Created += (_, _) => Refresh();
            _watcher.Deleted += (_, _) => Refresh();
            _watcher.Renamed += (_, _) => Refresh();
            _watcher.EnableRaisingEvents = true;
        }
        _ = Task.Run(RunAsync);
    }

    public void Refresh()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // 이미 확인이 예약되어 있다.
        }
    }

    private async Task RunAsync()
    {
        IReadOnlyList<RecentProject> recent = [];
        var (recentTime, recentKey) = (DateTimeOffset.MinValue, "");
        try
        {
            while (true)
            {
                try
                {
                    var now = DateTimeOffset.Now;
                    var (tasks, changed) = tracker.Update(now);
                    var directories = tasks.Select(t => t.Directory).Distinct().Order().ToList();
                    var key = string.Join('|', directories);
                    if (key != recentKey || now - recentTime > RecentInterval)
                    {
                        recent = projects.Read(directories, RecentCount);
                        (recentTime, recentKey) = (now, key);
                    }
                    Updated?.Invoke(new TaskUpdate(tasks, changed, recent));
                }
                catch (Exception e)
                {
                    // 세션 파일 형식이 바뀌어도 사용량 표시는 계속되어야 한다.
                    ReadFailed?.Invoke(e);
                }
                await Task.Delay(Debounce, _stop.Token);
                await _signal.WaitAsync(Interval, _stop.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _watcher?.Dispose();
    }
}
