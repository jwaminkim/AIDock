using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AIDock.Core;

namespace AIDock.App;

public partial class App : Application
{
    private const string InstanceName = @"Local\AIDock.AiUsage";

    private static readonly (string Name, string Detail)[] ComingSoon =
        [("Gemini CLI", "아직 지원하지 않음"), ("Copilot CLI", "아직 지원하지 않음"), ("Cursor", "아직 지원하지 않음")];

    private readonly ClaudeProvider _claude = new(AppPaths.ClaudeConfig, AppPaths.ClaudeLimits);
    private readonly ClaudeTaskTracker _tracker = new(AppPaths.ClaudeSessions, AppPaths.Tasks);
    private readonly SessionHistory _history = new(AppPaths.ClaudeProjects);
    private readonly HashSet<string> _loggedErrors = [];

    // 이미 알린 작업. 같은 작업이 다시 기다리면 시각이 달라져 새로 알린다.
    private readonly HashSet<(string Id, DateTimeOffset Since)> _notified = [];
    private IReadOnlyList<IUsageProvider> _providers = [];
    private IReadOnlyDictionary<string, UsageSnapshot> _snapshots = new Dictionary<string, UsageSnapshot>();
    private AppSettings _settings = new();
    private EventWaitHandle? _showSignal;
    private UsageMonitor? _monitor;
    private TaskMonitor? _taskMonitor;
    private IReadOnlyList<ClaudeTask> _tasks = [];
    private IReadOnlyList<RecentProject> _recent = [];
    private (string Id, DateTimeOffset Time) _lastReopened;
    private TrayIcon? _tray;
    private WidgetWindow? _widget;
    private SetupWindow? _setup;
    private SessionPickerWindow? _picker;
    private bool _releasedAfterFirstRead;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        // 이미 실행 중이면 그쪽 위젯을 보이게 하고 끝낸다.
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName, out var isFirst);
        if (!isFirst)
        {
            _showSignal.Set();
            Shutdown();
            return;
        }
        ThreadPool.RegisterWaitForSingleObject(_showSignal,
            (_, _) => Dispatcher.BeginInvoke(() => SetWidgetVisible(true)), null, Timeout.Infinite, executeOnlyOnce: false);

        // 가끔 바뀌는 작은 창이라 그래픽카드를 쓰지 않는 편이 메모리를 덜 쓴다.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        Directory.CreateDirectory(AppPaths.AppData);
        var renamed = MoveLegacyData();
        _settings = AppSettings.Load(AppPaths.Settings);
        _claude.LimitsEnabled = _settings.ClaudeLimits;
        _providers = [_claude, new CodexProvider(AppPaths.CodexHome), new OpenCodeProvider(AppPaths.OpenCodeData)];

        _widget = new WidgetWindow();
        // 위젯은 숨기기만 한다. 다른 프로그램이 닫기를 보내 실제로 닫혔으면, 창 없이 남지 않게 앱도 끝낸다.
        _widget.Closed += (_, _) => Shutdown();
        _widget.SettingsRequested += ShowSetup;
        _widget.FoldRequested += () =>
        {
            _settings.Collapsed = !_settings.Collapsed;
            SaveSettings();
            Render();
        };
        _widget.SectionToggled += section =>
        {
            switch (section)
            {
                case WidgetSection.Tasks: _settings.TasksExpanded = !_settings.TasksExpanded; break;
                case WidgetSection.Recent: _settings.RecentExpanded = !_settings.RecentExpanded; break;
                default: _settings.UsageExpanded = !_settings.UsageExpanded; break;
            }
            SaveSettings();
            Render();
        };
        _widget.TaskRequested += (command, view) => RunTaskCommand(command, view.Id);
        _widget.ProjectRequested += (command, view) =>
        {
            if (command == ProjectCommand.Pick)
                ShowSessions(view.FullPath);
            else
                OpenTerminal(view.FullPath, command == ProjectCommand.Continue ? ["--continue"] : []);
        };
        _widget.AllSessionsRequested += () => ShowSessions(null);
        _widget.Moved += () =>
        {
            (_settings.Left, _settings.Top) = (_widget.Left, _widget.Top);
            SaveSettings();
        };
        _widget.PlaceAt(_settings.Left, _settings.Top);
        _widget.SetOpacityPercent(_settings.WidgetOpacity);
        // 끄는 동안 계속 바뀌므로 멈춘 뒤 한 번만 저장한다.
        var saveOpacity = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        saveOpacity.Tick += (_, _) =>
        {
            saveOpacity.Stop();
            SaveSettings();
        };
        _widget.OpacityChanged += percent =>
        {
            _settings.WidgetOpacity = percent;
            saveOpacity.Stop();
            saveOpacity.Start();
        };

        _tray = new TrayIcon(() => _widget.IsVisible, () => SetWidgetVisible(!_widget.IsVisible), ShowSetup, Shutdown);

        _monitor = new UsageMonitor(_providers, id => _settings.Enabled.Contains(id), AppPaths.AppData);
        _monitor.Updated += snapshots => Dispatcher.BeginInvoke(() =>
        {
            _snapshots = snapshots;
            Render();
            if (!_releasedAfterFirstRead)
            {
                _releasedAfterFirstRead = true;
                ReleaseMemory();
            }
        });
        _monitor.ReadFailed += (id, error) => Dispatcher.BeginInvoke(() => LogError(id, error));

        // 숨겨 둔 동안에는 읽지 않고, 다시 보이면 바로 읽는다.
        _widget.IsVisibleChanged += (_, _) =>
        {
            _monitor.Paused = !_widget.IsVisible;
            _monitor.Refresh();
        };

        Render();
        // 처음 실행이면 빈 위젯 대신 설정 창만 띄우고, 완료를 누른 뒤 위젯을 보인다.
        if (_settings.SetupDone)
            _widget.Show();
        _monitor.Start();
        UpdateTaskMonitor();

        if (_settings.ClaudeLimits)
            RefreshBridge();
        if (renamed)
            FinishLegacyMove();
        if (!_settings.SetupDone)
            ShowSetup();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 투명도를 바꾼 직후 종료해도 저장되게 한다.
        if (_widget is not null)
            SaveSettings();
        _monitor?.Dispose();
        _taskMonitor?.Dispose();
        _tray?.Dispose();
        base.OnExit(e);
    }

    private void Render()
    {
        var now = DateTimeOffset.Now;
        var cards = _providers.Where(p => _settings.Enabled.Contains(p.Id))
            .Select(p => CardView.From(p, _snapshots.GetValueOrDefault(p.Id), now)).ToList();
        var recent = _recent.Select(p => new RecentView(TasksView.FolderName(p.Directory),
            DisplayText.LastUsed(p.LastUsed, now), DisplayText.ShortPath(p.Directory), p.Directory)).ToList();
        _widget!.Render(new WidgetView(cards,
            _settings.Tasks && _tracker.IsDetected ? TasksView.From(_tasks, now) : null,
            _settings.Recent ? recent : null,
            _settings.Collapsed, _settings.TasksExpanded, _settings.RecentExpanded, _settings.UsageExpanded));
    }

    // 알림이 필요하므로 위젯을 숨겨도 작업 상태는 계속 확인한다.
    private void UpdateTaskMonitor()
    {
        _taskMonitor?.Dispose();
        _taskMonitor = null;
        if (!_settings.Tasks && !_settings.Recent)
            return;
        _taskMonitor = new TaskMonitor(_tracker, new RecentProjects(AppPaths.ClaudeProjects), AppPaths.ClaudeSessions);
        _taskMonitor.Updated += update => Dispatcher.BeginInvoke(() => OnTasksUpdated(update));
        _taskMonitor.ReadFailed += error => Dispatcher.BeginInvoke(() => LogError("tasks", error));
        _taskMonitor.Start();
    }

    private void OnTasksUpdated(TaskUpdate update)
    {
        (_tasks, _recent) = (update.Tasks, update.Recent);
        if (_settings.Tasks)
        {
            foreach (var task in update.Changed.Where(t => t.State is TaskState.Done or TaskState.Stopped))
            {
                if (task.State == TaskState.Stopped)
                    Notify(task, _settings.NotifyStopped, "터미널이 꺼져 작업이 중단되었습니다. 누르면 다시 엽니다.");
                // 보고 있는 터미널에서 끝난 작업은 이미 확인한 것이다.
                else if (Terminal.IsInFront(_tracker.FindTerminalTitle(task.ProcessId)))
                    _tasks = _tracker.MarkSeen(task.SessionId);
                else
                    Notify(task, _settings.NotifyDone, "작업이 끝났습니다");
            }

            // 바로 답하는 경우에는 알리지 않도록 잠시 기다린다.
            var waitedSince = DateTimeOffset.Now.AddSeconds(-5);
            _notified.RemoveWhere(n => !_tasks.Any(t => t.SessionId == n.Id && t.Since == n.Since));
            foreach (var task in _tasks.Where(t => t.IsWaiting && t.Since <= waitedSince))
            {
                if (_notified.Add((task.SessionId, task.Since)) && !Terminal.IsInFront(_tracker.FindTerminalTitle(task.ProcessId)))
                    Notify(task, _settings.NotifyWaiting, task.State == TaskState.WaitingApproval ? "승인을 기다리고 있습니다" : "답변을 기다리고 있습니다");
            }
        }
        Render();
    }

    private void Notify(ClaudeTask task, bool enabled, string text)
    {
        if (enabled)
            _tray!.Notify(TasksView.FolderName(task.Directory), $"{text}\n{task.Directory}",
                () => RunTaskCommand(task.State == TaskState.Stopped ? TaskCommand.Reopen : TaskCommand.Go, task.SessionId));
    }

    private async void RunTaskCommand(TaskCommand command, string sessionId)
    {
        if (_tasks.FirstOrDefault(t => t.SessionId == sessionId) is not { } task)
            return;
        switch (command)
        {
            case TaskCommand.Hide:
                _tasks = _tracker.Hide(sessionId);
                Render();
                break;
            case TaskCommand.Reopen when !task.IsLive:
                Resume(task.Directory, sessionId);
                break;
            case TaskCommand.Go when task.IsLive:
                var title = _tracker.FindTerminalTitle(task.ProcessId);
                var found = false;
                try
                {
                    found = await Task.Run(() => Terminal.Activate(task.ProcessId, title));
                }
                catch (Exception e)
                {
                    LogError("terminal", e);
                }
                if (!found)
                {
                    _tray!.Notify(TasksView.FolderName(task.Directory), "터미널 창을 찾지 못했습니다");
                    return;
                }
                _tasks = _tracker.MarkSeen(sessionId);
                Render();
                break;
        }
    }

    private void Resume(string directory, string sessionId)
    {
        // 새 세션이 목록에 나타나기 전에 두 번 누르면 같은 대화가 두 번 열린다.
        if (_lastReopened.Id == sessionId && DateTimeOffset.Now - _lastReopened.Time < TimeSpan.FromSeconds(10))
            return;
        _lastReopened = (sessionId, DateTimeOffset.Now);
        OpenTerminal(directory, "--resume", sessionId);
    }

    /// <param name="folder">이 폴더의 대화만 보인다. null이면 모두</param>
    private void ShowSessions(string? folder)
    {
        if (_picker is not null)
        {
            _picker.ShowFolder(folder);
            return;
        }
        _picker = new SessionPickerWindow(_history,
            () => _tasks.Where(t => t.IsLive).Select(t => t.SessionId).ToHashSet(StringComparer.OrdinalIgnoreCase), folder);
        _picker.OpenRequested += session =>
        {
            if (session.IsLive)
                RunTaskCommand(TaskCommand.Go, session.Id);
            else
                Resume(session.Directory, session.Id);
        };
        _picker.ReadFailed += e => LogError("history", e);
        _picker.Closed += (_, _) =>
        {
            _picker = null;
            ReleaseMemory();
        };
        // 위젯 왼쪽에 띄우고, 자리가 없으면 오른쪽에 띄운다.
        const double shadow = 12;
        var left = _widget!.Left - _picker.Width + shadow;
        _picker.Left = left >= SystemParameters.VirtualScreenLeft ? left : _widget.Left + _widget.ActualWidth - shadow;
        _picker.Top = _widget.Top;
        _picker.Show();
        _picker.Activate();
    }

    private void OpenTerminal(string directory, params string[] arguments)
    {
        try
        {
            Terminal.Open(directory, arguments);
        }
        catch (Exception e)
        {
            LogError("terminal", e);
            _tray!.Notify(TasksView.FolderName(directory), "터미널을 열지 못했습니다. 폴더가 있는지 확인하세요.");
        }
    }

    // 첫 로그 읽기와 설정 창은 메모리를 잠깐 많이 쓴다. 그 뒤로는 할당이 적어 저절로 정리되지 않으므로 직접 돌려준다.
    private void ReleaseMemory() => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
        () => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true));

    private void SetWidgetVisible(bool visible)
    {
        if (visible)
            _widget!.Show();
        else
            _widget!.Hide();
    }

    private void ShowSetup()
    {
        if (_setup is not null)
        {
            _setup.Activate();
            return;
        }

        var options = _providers.Select(p => new ProviderOption
        {
            Id = p.Id,
            Name = p.Name,
            Detail = p.DataDirectory,
            State = p.IsDetected ? "감지됨" : "기록 없음",
            IsDetected = p.IsDetected,
            IsSelected = _settings.Enabled.Contains(p.Id),
        }).Concat(ComingSoon.Select(c => new ProviderOption
        {
            Id = "", Name = c.Name, Detail = c.Detail, State = "준비 중", IsSupported = false,
        })).ToList();

        _setup = new SetupWindow(options, !_settings.SetupDone || _settings.ClaudeLimits,
            new TaskOptions(_settings.Tasks, _settings.NotifyWaiting, _settings.NotifyDone, _settings.NotifyStopped, _settings.Recent), FinishSetup,
            firstRun: !_settings.SetupDone);
        _setup.TaskOptionsChanged += o =>
        {
            var restart = o.Tasks != _settings.Tasks || o.Recent != _settings.Recent;
            (_settings.Tasks, _settings.NotifyWaiting, _settings.NotifyDone, _settings.NotifyStopped, _settings.Recent) =
                (o.Tasks, o.NotifyWaiting, o.NotifyDone, o.NotifyStopped, o.Recent);
            SaveSettings();
            if (restart)
                UpdateTaskMonitor();
            Render();
        };
        _setup.SelectionChanged += selected =>
        {
            // 감시 스레드가 읽는 중일 수 있으므로 목록을 고치지 않고 새 목록으로 바꾼다.
            _settings.Enabled = selected;
            SaveSettings();
            Render();
            _monitor!.Refresh();
        };
        _setup.Closed += (_, _) =>
        {
            _setup = null;
            // 처음 설정을 완료하지 않고 닫았어도(Alt+F4 등) 위젯은 보인다. 다음 실행 때 설정 창이 다시 뜬다.
            SetWidgetVisible(true);
            ReleaseMemory();
        };
        _setup.Show();
        _setup.Activate();
    }

    private string? FinishSetup(bool claudeLimits)
    {
        string? problem;
        try
        {
            problem = claudeLimits ? EnableClaudeLimits() : DisableClaudeLimits();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogError("statusLine", e);
            problem = "Claude Code 설정 파일을 바꾸지 못했습니다. 파일이 열려 있거나 쓰기가 막혀 있는지 확인하세요.";
        }
        _settings.ClaudeLimits = _claude.LimitsEnabled = claudeLimits && problem is null;
        _settings.SetupDone = true;
        SaveSettings();
        _monitor!.Refresh();
        return problem;
    }

    private static StatusLineInstaller Installer =>
        new(Path.Combine(AppPaths.ClaudeConfig, "settings.json"), AppPaths.Bridge);

    private static string? EnableClaudeLimits()
    {
        if (!BridgeFile.Extract(AppPaths.Bridge))
            return "이 실행 파일에는 한도 표시용 보조 프로그램이 들어 있지 않습니다. 배포용 exe로 실행하세요.";
        return Installer.Install() switch
        {
            StatusLineResult.OtherStatusLineExists =>
                "Claude Code에 이미 다른 statusLine이 설정되어 있어 그대로 두었습니다. 한도는 표시되지 않고 사용한 토큰만 표시됩니다.",
            StatusLineResult.UnreadableSettings =>
                "Claude Code 설정 파일(settings.json)의 형식을 읽을 수 없어 바꾸지 않았습니다.",
            _ => null,
        };
    }

    private static string? DisableClaudeLimits() => Installer.Uninstall() == StatusLineResult.UnreadableSettings
        ? "Claude Code 설정 파일(settings.json)의 형식을 읽을 수 없어 statusLine을 제거하지 못했습니다. 직접 확인하세요."
        : null;

    // 새 버전의 앱을 실행하면 보조 프로그램도 함께 새 버전으로 바꾼다.
    // 예전 이름(DesktopPet)의 저장 폴더가 있으면 설정을 가져온다.
    private bool MoveLegacyData()
    {
        try
        {
            return LegacyData.CopyTo(LegacyData.OldAppData, AppPaths.AppData);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogError("legacy", e);
            return false;
        }
    }

    // 새 보조 프로그램을 푼 뒤 Claude Code의 statusLine을 새 경로로 바꾸고 예전 폴더를 지운다.
    private void FinishLegacyMove()
    {
        try
        {
            if (_settings.ClaudeLimits && File.Exists(AppPaths.Bridge))
                Installer.ReplaceFrom(Path.Combine(LegacyData.OldAppData, "ClaudeBridge.exe"));
            Directory.Delete(LegacyData.OldAppData, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 보조 프로그램이 실행 중이면 지우지 못한다. 설정은 이미 옮겼으므로 남은 폴더는 무시해도 된다.
            LogError("legacy", e);
        }
    }

    private void RefreshBridge()
    {
        try
        {
            BridgeFile.Extract(AppPaths.Bridge);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Claude Code가 실행 중인 순간이면 바꿀 수 없다. 기존 파일을 계속 쓰고 다음 실행 때 다시 시도한다.
            LogError("ClaudeBridge", e);
        }
    }

    private void SaveSettings()
    {
        try
        {
            _settings.Save(AppPaths.Settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogError("settings", e);
        }
    }

    // 같은 오류가 10초마다 쌓이지 않도록 종류별로 한 번만 기록한다. 로그 줄 내용은 남기지 않는다.
    private void LogError(string source, Exception error)
    {
        if (!_loggedErrors.Add($"{source}|{error.GetType().Name}"))
            return;
        try
        {
            File.AppendAllText(AppPaths.ErrorLog, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] {error}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError("app", e.Exception);
        MessageBox.Show($"예상하지 못한 오류로 종료합니다.\n자세한 내용: {AppPaths.ErrorLog}", "AIDock",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
        Shutdown(1);
    }
}
