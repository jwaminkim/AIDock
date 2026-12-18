using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using AIDock.Core;

namespace AIDock.App;

/// <param name="Tasks">작업 표시를 껐으면 null</param>
/// <param name="Recent">최근 프로젝트 표시를 껐으면 null</param>
public sealed record WidgetView(
    IReadOnlyList<CardView> Cards, TasksView? Tasks, IReadOnlyList<RecentView>? Recent,
    bool Collapsed, bool TasksExpanded, bool RecentExpanded, bool UsageExpanded)
{
    public bool Equals(WidgetView? other) => other is not null
        && (Collapsed, TasksExpanded, RecentExpanded, UsageExpanded)
            == (other.Collapsed, other.TasksExpanded, other.RecentExpanded, other.UsageExpanded)
        && Cards.SequenceEqual(other.Cards)
        && Equals(Tasks, other.Tasks)
        && (Recent is null ? other.Recent is null : other.Recent is not null && Recent.SequenceEqual(other.Recent));

    public override int GetHashCode() => HashCode.Combine(Cards.Count, Collapsed);
}

public enum WidgetSection { Tasks, Recent, Usage }

public enum TaskCommand { Go, Reopen, Hide }

public enum ProjectCommand { Continue, New, Pick }

public partial class WidgetWindow : Window
{
    private const double EdgeGap = 12;

    // 제목 줄과 창 그림자 여백
    private const double ChromeHeight = 64;

    private WidgetView? _view;
    private bool _runningExpanded;
    private bool _openExpanded;

    public event Action? SettingsRequested;
    public event Action? FoldRequested;
    public event Action<WidgetSection>? SectionToggled;
    public event Action<TaskCommand, TaskView>? TaskRequested;
    public event Action<ProjectCommand, RecentView>? ProjectRequested;

    /// <summary>사용자가 창을 끌어 옮긴 뒤 호출된다.</summary>
    public event Action? Moved;

    /// <summary>사용자가 투명도 슬라이더를 움직이면 불투명도(%)로 호출된다.</summary>
    public event Action<int>? OpacityChanged;

    private bool _settingOpacity;

    // 투명할 때 마우스가 제목 줄 위에 있는지 확인하는 타이머
    private readonly DispatcherTimer _passTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private bool _passing;

    public WidgetWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) => KeepOnScreen();
        _passTimer.Tick += (_, _) => UpdatePassThrough();
        IsVisibleChanged += (_, _) => UpdatePassThrough();
    }

    private bool IsTranslucent => OpacitySlider.Value < 100;

    /// <summary>
    /// 투명도가 100%보다 낮으면 제목 줄을 뺀 나머지에서 클릭이 뒤 화면으로 가게 한다.
    /// 마우스가 제목 줄 위에 있거나 슬라이더를 끄는 중이면 클릭을 받는다.
    /// </summary>
    private void UpdatePassThrough()
    {
        var active = IsVisible && IsTranslucent;
        if (active != _passTimer.IsEnabled)
        {
            if (active)
                _passTimer.Start();
            else
                _passTimer.Stop();
        }
        SetPassing(active && Mouse.Captured is null && !IsCursorOnTitleBar());
    }

    private bool IsCursorOnTitleBar()
    {
        if (!GetCursorPos(out var cursor) || PresentationSource.FromVisual(TitleBar) is null)
            return false;
        var point = TitleBar.PointFromScreen(new Point(cursor.X, cursor.Y));
        return point.X >= 0 && point.Y >= 0 && point.X < TitleBar.ActualWidth && point.Y < TitleBar.ActualHeight;
    }

    private void SetPassing(bool on)
    {
        if (on == _passing)
            return;
        const int exStyle = -20, transparent = 0x20;
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var style = GetWindowLong(handle, exStyle);
        SetWindowLong(handle, exStyle, on ? style | transparent : style & ~transparent);
        _passing = on;
    }

    /// <summary>불투명도(%)를 슬라이더와 창에 적용한다. OpacityChanged는 부르지 않는다.</summary>
    public void SetOpacityPercent(int percent)
    {
        _settingOpacity = true;
        OpacitySlider.Value = Math.Clamp(percent, 20, 100);
        _settingOpacity = false;
        ApplyOpacity();
    }

    private void ApplyOpacity()
    {
        var percent = (int)OpacitySlider.Value;
        Opacity = percent / 100.0;
        OpacityText.Text = percent + "%";
        UpdatePassThrough();
    }

    private void OnOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityText is null)
            return; // 초기화 중
        ApplyOpacity();
        if (!_settingOpacity)
            OpacityChanged?.Invoke((int)OpacitySlider.Value);
    }

    private void OnOpacityWheel(object sender, MouseWheelEventArgs e)
    {
        OpacitySlider.Value += e.Delta > 0 ? OpacitySlider.SmallChange : -OpacitySlider.SmallChange;
        e.Handled = true; // 위젯 목록이 함께 스크롤되지 않게 한다.
    }

    public void Render(WidgetView view)
    {
        // 바뀐 내용이 없으면 화면을 다시 만들지 않는다.
        if (view.Equals(_view))
            return;
        _view = view;

        Scroll.MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height - ChromeHeight);
        FoldButton.Content = view.Collapsed ? "\uE70D" : "\uE70E";
        FoldButton.ToolTip = view.Collapsed ? "펼치기" : "접기";
        AutomationProperties.SetName(FoldButton, view.Collapsed ? "펼치기" : "접기");

        Show(MiniTasks, view.Collapsed && view.Tasks is not null);
        MiniSummary.ItemsSource = view.Tasks?.Summary;
        Show(MiniNone, view.Tasks?.Summary.Count == 0);

        Show(TasksPanel, !view.Collapsed && view.Tasks is not null);
        if (view.Tasks is { } tasks)
        {
            TasksSummary.ItemsSource = tasks.Summary;
            SetExpanded(TasksHeader, TasksBody, view.TasksExpanded);
            Attention.ItemsSource = tasks.Attention;
            SetList(RunningButton, Running, tasks.Running, "작업 중", _runningExpanded);
            SetList(OpenButton, OpenTasks, tasks.Open, "열려 있음", _openExpanded);
            Show(NoTasks, tasks.IsEmpty);
        }

        Show(RecentPanel, !view.Collapsed && view.Recent is { Count: > 0 });
        RecentItems.ItemsSource = view.Recent;
        SetExpanded(RecentHeader, RecentBody, view.RecentExpanded);

        // 다른 구역이 없으면 사용량만 있는 기존 모습 그대로 보여준다.
        var hasSections = view.Tasks is not null || view.Recent is { Count: > 0 };
        Show(UsageHeader, !view.Collapsed && hasSections);
        SetExpanded(UsageHeader, UsageBody, view.Collapsed || !hasSections || view.UsageExpanded);
        Items.ItemTemplate = (DataTemplate)FindResource(view.Collapsed ? "Mini" : "Card");
        Items.ItemsSource = view.Cards;
        Show(Empty, view.Cards.Count == 0);
    }

    private static void Show(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private static void SetExpanded(Button header, UIElement body, bool expanded)
    {
        header.Tag = expanded ? "\uE70E" : "\uE70D";
        AutomationProperties.SetItemStatus(header, expanded ? "펼쳐짐" : "접힘");
        Show(body, expanded);
    }

    private static void SetList(Button button, ItemsControl list, IReadOnlyList<TaskView> tasks, string name, bool expanded)
    {
        button.Content = $"{name} {tasks.Count}개";
        Show(button, tasks.Count > 0);
        SetExpanded(button, list, expanded && tasks.Count > 0);
        list.ItemsSource = expanded ? tasks : null;
    }

    public void PlaceAt(double? left, double? top)
    {
        var area = SystemParameters.WorkArea;
        Left = left ?? area.Right - Width - EdgeGap;
        Top = top ?? area.Top + EdgeGap;
        KeepOnScreen();
    }

    // 모니터를 빼거나 해상도가 바뀌어도 창을 잃어버리지 않게 한다. 내용이 늘어나도 작업 표시줄에 가리지 않게 한다.
    private void KeepOnScreen()
    {
        if (double.IsNaN(Left) || double.IsNaN(Top))
            return;
        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
        {
            const uint nearest = 2;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromWindow(new WindowInteropHelper(this).Handle, nearest), ref info))
            {
                var topLeft = target.TransformFromDevice.Transform(new Point(info.Work.Left, info.Work.Top));
                var bottomRight = target.TransformFromDevice.Transform(new Point(info.Work.Right, info.Work.Bottom));
                Left = Math.Max(topLeft.X, Math.Min(Left, bottomRight.X - ActualWidth));
                Top = Math.Max(topLeft.Y, Math.Min(Top, bottomRight.Y - ActualHeight));
                return;
            }
        }
        var (x, y) = (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop);
        Left = Math.Max(x, Math.Min(Left, x + SystemParameters.VirtualScreenWidth - Width));
        Top = Math.Max(y, Math.Min(Top, y + SystemParameters.VirtualScreenHeight - ActualHeight));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32")] private static extern bool GetCursorPos(out CursorPoint point);

    private struct CursorPoint
    {
        public int X;
        public int Y;
    }
    [DllImport("user32")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    // Alt+F4로 닫아도 트레이에서 다시 열 수 있게 숨기기만 한다. 앱 종료 중에는 WPF가 취소를 무시한다.
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
        base.OnClosing(e);
    }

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
            return;
        }
        KeepOnScreen();
        Moved?.Invoke();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private void OnFoldClick(object sender, RoutedEventArgs e) => FoldRequested?.Invoke();

    private void OnSectionClick(object sender, RoutedEventArgs e) => SectionToggled?.Invoke(
        sender == TasksHeader ? WidgetSection.Tasks : sender == RecentHeader ? WidgetSection.Recent : WidgetSection.Usage);

    private void OnListClick(object sender, RoutedEventArgs e)
    {
        if (sender == RunningButton)
            _runningExpanded = !_runningExpanded;
        else
            _openExpanded = !_openExpanded;
        var view = _view!;
        _view = null;
        Render(view);
    }

    private void OnTaskClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        TaskRequested?.Invoke((TaskCommand)button.CommandParameter, (TaskView)button.DataContext);
    }

    private void OnProjectClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        ProjectRequested?.Invoke((ProjectCommand)button.CommandParameter, (RecentView)button.DataContext);
    }
}
