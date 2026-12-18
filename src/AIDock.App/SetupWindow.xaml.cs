using System.Windows;
using System.Windows.Input;

namespace AIDock.App;

public sealed class ProviderOption
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Detail { get; init; }
    public required string State { get; init; }
    public bool IsDetected { get; init; }
    public bool IsSupported { get; init; } = true;
    public bool IsSelected { get; set; }
}

public sealed record TaskOptions(bool Tasks, bool NotifyWaiting, bool NotifyDone, bool NotifyStopped, bool Recent);

public partial class SetupWindow : Window
{
    private readonly IReadOnlyList<ProviderOption> _options;
    private readonly Func<bool, string?> _finish;

    /// <summary>AI 선택이 바뀔 때마다 선택된 ID 목록으로 호출된다.</summary>
    public event Action<List<string>>? SelectionChanged;

    /// <summary>작업 표시 설정이 바뀔 때마다 호출된다.</summary>
    public event Action<TaskOptions>? TaskOptionsChanged;

    /// <param name="finish">완료를 눌렀을 때 Claude 한도 표시 여부로 호출된다. 문제가 있으면 안내문을, 없으면 null을 반환한다.</param>
    /// <param name="firstRun">처음 실행이면 닫기 단추를 없애 완료로만 닫히게 하고 맨 앞에 띄운다.</param>
    public SetupWindow(IReadOnlyList<ProviderOption> options, bool claudeLimits, TaskOptions tasks, Func<bool, string?> finish,
        bool firstRun = false)
    {
        InitializeComponent();
        if (firstRun)
        {
            CloseButton.Visibility = Visibility.Collapsed;
            CloseButton.IsCancel = false;
            Topmost = true;
        }
        Scroll.MaxHeight = SystemParameters.WorkArea.Height - 64;
        (Tasks.IsChecked, NotifyWaiting.IsChecked, NotifyDone.IsChecked, NotifyStopped.IsChecked, Recent.IsChecked) =
            (tasks.Tasks, tasks.NotifyWaiting, tasks.NotifyDone, tasks.NotifyStopped, tasks.Recent);
        Notifications.IsEnabled = tasks.Tasks;
        _options = options;
        _finish = finish;
        Options.ItemsSource = options;
        ClaudeLimits.IsChecked = claudeLimits;
        UpdateClaudeLimits();
    }

    private bool IsClaudeSelected => _options.Any(o => o is { Id: "claude", IsSelected: true });

    private void UpdateClaudeLimits() => ClaudeLimits.IsEnabled = IsClaudeSelected;

    private void OnOptionClick(object sender, RoutedEventArgs e)
    {
        UpdateClaudeLimits();
        SelectionChanged?.Invoke(_options.Where(o => o.IsSelected).Select(o => o.Id).ToList());
    }

    private void OnTaskOptionClick(object sender, RoutedEventArgs e)
    {
        Notifications.IsEnabled = Tasks.IsChecked == true;
        TaskOptionsChanged?.Invoke(new TaskOptions(Tasks.IsChecked == true, NotifyWaiting.IsChecked == true,
            NotifyDone.IsChecked == true, NotifyStopped.IsChecked == true, Recent.IsChecked == true));
    }

    private void OnDoneClick(object sender, RoutedEventArgs e)
    {
        if (_finish(IsClaudeSelected && ClaudeLimits.IsChecked == true) is not { } problem)
        {
            Close();
            return;
        }
        // 적용하지 못한 이유를 보여주고, 체크를 풀어 다시 완료를 누르면 닫히게 한다.
        ClaudeLimits.IsChecked = false;
        Message.Text = problem;
        Message.Visibility = Visibility.Visible;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnTitleMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 끌기 전에 버튼을 이미 뗐으면(터치패드 탭 등) Windows가 끌기를 거부한다.
        if (e.ButtonState != MouseButtonState.Pressed)
            return;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 끌지 않고 끝낸다.
        }
    }
}
