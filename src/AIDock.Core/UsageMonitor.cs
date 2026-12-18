namespace AIDock.Core;

/// <summary>파일 변경을 감지하면 바로, 놓친 변경에 대비해 10초마다 사용량을 다시 읽는다.</summary>
public sealed class UsageMonitor(
    IReadOnlyList<IUsageProvider> providers,
    Func<string, bool> isEnabled,
    string limitsDirectory) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
    
    // AI가 작업 중이면 로그가 계속 바뀐다. 아무리 자주 바뀌어도 이 간격보다 자주 읽지 않는다.
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<FileSystemWatcher> _watchers = [];

    private volatile bool _paused;

    /// <summary>true인 동안에는 기록을 읽지 않는다.</summary>
    public bool Paused { get => _paused; set => _paused = value; }

    /// <summary>백그라운드 스레드에서 호출된다.</summary>
    public event Action<IReadOnlyDictionary<string, UsageSnapshot>>? Updated;

    /// <summary>백그라운드 스레드에서 호출된다.</summary>
    public event Action<string, Exception>? ReadFailed;

    public void Start()
    {
        foreach (var directory in providers.Select(p => p.DataDirectory).Append(limitsDirectory).Where(Directory.Exists))
        {
            var watcher = new FileSystemWatcher(directory)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Changed += OnFileEvent;
            watcher.Created += OnFileEvent;
            watcher.Renamed += OnFileEvent;
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
        }
        _ = Task.Run(RunAsync);
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        // 앱 폴더에서는 한도 파일만 사용량과 관련이 있다.
        if (((FileSystemWatcher)sender).Path == limitsDirectory && e.Name != Path.GetFileName(AppPaths.ClaudeLimits))
            return;
        // SQLite는 읽기만 해도 -shm을 건드린다. 우리가 읽은 것 때문에 다시 읽는 반복을 막는다.
        if (e.Name?.EndsWith("-shm", StringComparison.OrdinalIgnoreCase) != true)
            Refresh();
    }

    public void Refresh()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // 이미 갱신이 예약되어 있다.
        }
    }

    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                if (!Paused)
                    ReadAll();
                await Task.Delay(Debounce, _stop.Token);
                await _signal.WaitAsync(Interval, _stop.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ReadAll()
    {
        var result = new Dictionary<string, UsageSnapshot>();
        foreach (var provider in providers.Where(p => isEnabled(p.Id)))
        {
            try
            {
                result[provider.Id] = provider.Read(DateTimeOffset.Now);
            }
            catch (Exception e)
            {
                // 한 AI의 기록 형식이 바뀌어도 나머지는 계속 표시한다.
                result[provider.Id] = UsageSnapshot.Error;
                ReadFailed?.Invoke(provider.Id, e);
            }
        }
        Updated?.Invoke(result);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _watchers.ForEach(w => w.Dispose());
    }
}
