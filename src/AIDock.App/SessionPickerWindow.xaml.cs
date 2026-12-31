using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AIDock.Core;

namespace AIDock.App;

/// <param name="Before">내용 검색에서 찾은 곳의 앞부분. 내용으로 찾지 않았으면 빈 문자열</param>
public sealed record SessionView(
    string Id, string Directory, string Title, string Meta, bool IsLive, string Path, string FullPath,
    string Before, string Match, string After)
{
    public bool HasSnippet => Match.Length > 0;
    public string Action => IsLive ? "이동" : "열기";
    public string ActionTip => IsLive ? "열려 있는 터미널로 이동합니다" : "새 터미널에서 이 대화를 이어서 엽니다";

    // 화면 읽기 프로그램이 읽는 이름
    public override string ToString() => $"{Title}, {(IsLive ? "실행 중, " : "")}{Meta}, {FullPath}";
}

/// <summary>지난 대화를 골라서 바로 연다. 창을 닫으면 찾은 내용은 모두 버린다.</summary>
public partial class SessionPickerWindow : Window
{
    private const string NoTitle = "제목 없음";

    private readonly SessionHistory _history;
    private readonly Func<IReadOnlySet<string>> _liveSessions;
    private IReadOnlyList<PastSession> _sessions = [];
    private string? _folder;
    private bool _loading = true;
    private bool _failed;

    // 내용 검색 결과. 검색어가 바뀌면 버린다.
    private Dictionary<string, SessionMatch>? _matches;
    private string _matchedQuery = "";
    private CancellationTokenSource? _search;
    private string? _searchStatus;

    public event Action<SessionView>? OpenRequested;

    /// <summary>대화 파일을 읽지 못했을 때 호출된다.</summary>
    public event Action<Exception>? ReadFailed;

    /// <param name="liveSessions">터미널에서 열려 있는 세션</param>
    /// <param name="folder">이 폴더의 대화만 보인다. null이면 모두</param>
    public SessionPickerWindow(SessionHistory history, Func<IReadOnlySet<string>> liveSessions, string? folder)
    {
        InitializeComponent();
        (_history, _liveSessions, _folder) = (history, liveSessions, folder);
        Scroll.MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 280, 200, 520);
        SizeChanged += (_, _) => ScreenEdge.Keep(this);
        Loaded += async (_, _) =>
        {
            Query.Focus();
            await LoadAsync();
        };
        Render();
    }

    /// <summary>열려 있는 창에서 다른 폴더를 보인다.</summary>
    public void ShowFolder(string? folder)
    {
        _folder = folder;
        Query.Clear();
        _ = LoadAsync();
        Activate();
        Query.Focus();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        Render();
        try
        {
            _sessions = await Task.Run(_history.Read);
            _failed = false;
        }
        catch (Exception e)
        {
            // 대화 파일 형식이 바뀌어도 앱은 계속 써야 한다.
            ReadFailed?.Invoke(e);
            _failed = true;
        }
        _loading = false;
        Render();
    }

    private string CurrentQuery => Query.Text.Trim();

    private bool IsInFolder(PastSession session) => _folder is null || string.Equals(
        System.IO.Path.TrimEndingDirectorySeparator(session.Directory),
        System.IO.Path.TrimEndingDirectorySeparator(_folder), StringComparison.OrdinalIgnoreCase);

    private void Render()
    {
        var query = CurrentQuery;
        Hint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Chip.Visibility = _folder is null ? Visibility.Collapsed : Visibility.Visible;
        ChipText.Text = _folder is null ? "" : "폴더: " + DisplayText.ShortPath(_folder, 56);

        var deep = Deep.IsChecked == true && _matches is not null && _matchedQuery == query;
        var live = _liveSessions();
        var now = DateTimeOffset.Now;
        var views = new List<SessionView>();
        foreach (var session in _sessions.Where(IsInFolder))
        {
            var title = session.Title ?? NoTitle;
            SessionMatch? match = null;
            var shown = query.Length == 0
                || title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || session.Directory.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (deep && _matches!.TryGetValue(session.SessionId, out match));
            if (!shown)
                continue;
            if (deep)
                _matches!.TryGetValue(session.SessionId, out match);
            var meta = $"{DisplayText.Ago(session.LastUsed, now)} · 메시지 {session.Messages}개"
                + (session.Branch is { } branch ? " · " + branch : "");
            views.Add(new SessionView(session.SessionId, session.Directory, title, meta, live.Contains(session.SessionId),
                DisplayText.ShortPath(session.Directory, 60), session.Directory,
                match?.Before ?? "", match?.Match ?? "", match?.After ?? ""));
        }
        Items.ItemsSource = views;

        Status.Text = _loading ? "대화 목록을 불러오는 중…"
            : _failed ? "대화 기록을 읽지 못했습니다. Claude Code 업데이트로 형식이 바뀌었을 수 있습니다."
            : _searchStatus is { } searching ? searching
            : (views.Count == 0 ? "찾는 대화가 없습니다" : $"{views.Count}개 대화")
              + (query.Length == 0 ? ""
                  : $" (\"{query}\" 검색{(deep ? ", 내용 포함" : Deep.IsChecked == true ? ", Enter를 누르면 내용에서도 찾습니다" : "")})");
    }

    private void StopSearch()
    {
        _search?.Cancel();
        _search = null;
        _searchStatus = null;
        _matches = null;
    }

    private async void StartSearch()
    {
        var query = CurrentQuery;
        StopSearch();
        if (query.Length == 0 || _loading)
            return;
        using var cancel = new CancellationTokenSource();
        _search = cancel;
        var ids = _sessions.Where(IsInFolder).Select(s => s.SessionId).ToList();
        var progress = new Progress<int>(done =>
        {
            if (_search == cancel)
            {
                _searchStatus = $"내용에서 찾는 중… {done}/{ids.Count}";
                Render();
            }
        });
        _searchStatus = "내용에서 찾는 중…";
        Render();
        try
        {
            var found = await Task.Run(() => _history.Search(query, ids, progress, cancel.Token));
            if (_search != cancel)
                return;
            _matches = found.ToDictionary(m => m.SessionId, StringComparer.OrdinalIgnoreCase);
            _matchedQuery = query;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e)
        {
            ReadFailed?.Invoke(e);
        }
        if (_search == cancel)
        {
            _search = null;
            _searchStatus = null;
            Render();
        }
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        StopSearch();
        Render();
    }

    private void OnQueryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        if (Deep.IsChecked == true)
            StartSearch();
    }

    private void OnDeepClick(object sender, RoutedEventArgs e)
    {
        StopSearch();
        Render();
        Query.Focus();
    }

    private void OnChipClick(object sender, RoutedEventArgs e)
    {
        _folder = null;
        StopSearch();
        Render();
        Query.Focus();
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        OpenRequested?.Invoke((SessionView)((Button)sender).DataContext);
        Close();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        StopSearch();
        _sessions = [];
        Items.ItemsSource = null;
        base.OnClosed(e);
    }

    private void OnTitleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
            return;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }
}
