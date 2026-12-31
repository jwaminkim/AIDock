using System.Text.Encodings.Web;
using System.Text.Json;
using AIDock.Core;

namespace AIDock.Core.Tests;

public sealed class SessionHistoryTests : IDisposable
{
    private const string A = "11111111-1111-1111-1111-111111111111";
    private const string B = "22222222-2222-2222-2222-222222222222";

    // 임시 폴더에서 연 대화는 목록에서 빠지므로 항상 있는 다른 폴더를 쓴다.
    private static readonly string Work = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    private static readonly string Other = Environment.SystemDirectory;

    // Claude Code(Node.js)처럼 한글을 \u로 바꾸지 않고 그대로 적는다.
    private static readonly JsonSerializerOptions AsClaude = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string _root = Directory.CreateTempSubdirectory("AIDockTests").FullName;
    private readonly SessionHistory _history;

    public SessionHistoryTests() => _history = new SessionHistory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string id, params object[] lines) => WriteIn("project", id, lines);

    private void WriteIn(string project, string id, params object[] lines)
    {
        var folder = Path.Combine(_root, project);
        Directory.CreateDirectory(folder);
        File.AppendAllLines(Path.Combine(folder, id + ".jsonl"), lines.Select(l => JsonSerializer.Serialize(l, AsClaude)));
    }

    private static object Prompt(string text, string cwd, string branch = "main", bool meta = false) =>
        new { type = "user", cwd, gitBranch = branch, isSidechain = false, message = new { role = "user", content = text }, isMeta = meta };

    private static object Reply(string id, string text, string cwd) =>
        new { type = "assistant", cwd, gitBranch = "main", message = new { id, content = new object[] { new { type = "text", text } } } };

    private static object Thinking(string id, string text, string cwd) =>
        new { type = "assistant", cwd, message = new { id, content = new object[] { new { type = "thinking", thinking = text } } } };

    private static object ToolResult(string text, string cwd) =>
        new
        {
            type = "user", cwd,
            message = new { content = new object[] { new { type = "tool_result", content = new object[] { new { type = "text", text } } } } },
            toolUseResult = new { stdout = text },
        };

    private IReadOnlyList<SessionMatch> Search(string query, params string[] ids) =>
        _history.Search(query, ids.Length > 0 ? ids : [A, B], null, CancellationToken.None);

    [Fact]
    public void Lists_name_folder_branch_and_message_count()
    {
        Write(A,
            Prompt("첫 질문", Work, "dev"),
            Reply("m1", "답변 앞부분", Work),
            Reply("m1", "같은 답변의 뒷부분", Work),
            ToolResult("명령 결과", Work),
            Prompt("자동으로 붙은 글", Work, meta: true),
            new { type = "ai-title", aiTitle = "자동 제목", sessionId = A },
            new { type = "custom-title", customTitle = "직접 붙인 이름", sessionId = A });

        var session = Assert.Single(_history.Read());
        Assert.Equal(A, session.SessionId);
        Assert.Equal(Work, session.Directory);
        Assert.Equal("직접 붙인 이름", session.Title);
        Assert.Equal("main", session.Branch); // 마지막에 기록된 브랜치
        Assert.Equal(2, session.Messages);
    }

    [Fact]
    public void Uses_the_automatic_title_until_renamed()
    {
        Write(A, Prompt("질문", Work), new { type = "ai-title", aiTitle = "자동 제목" });
        Assert.Equal("자동 제목", Assert.Single(_history.Read()).Title);
        Write(B, Prompt("질문", Work, "HEAD"));
        var untitled = _history.Read().Single(s => s.SessionId == B);
        Assert.Null(untitled.Title);
        Assert.Null(untitled.Branch);
    }

    [Fact]
    public void Hides_empty_sessions_deleted_folders_and_other_files()
    {
        Write(A, new { type = "mode", mode = "normal" }, Thinking("m1", "생각만 함", Work));
        Write(B, Prompt("질문", @"Z:\지워진\폴더"));
        Write("not-a-session", Prompt("질문", Work));
        Assert.Empty(_history.Read());
    }

    [Fact]
    public void Reads_only_what_was_added()
    {
        Write(A, Prompt("질문", Work));
        Assert.Equal(1, Assert.Single(_history.Read()).Messages);
        Write(A, Reply("m1", "답", Work), new { type = "custom-title", customTitle = "새 이름" }, Prompt("다음 질문", Other, "fix"));
        var session = Assert.Single(_history.Read());
        Assert.Equal((3, "새 이름", "fix"), (session.Messages, session.Title, session.Branch));
        Assert.Equal(Work, session.Directory); // 처음 연 폴더 그대로
    }

    [Fact]
    public void Moved_session_opens_in_the_folder_it_is_stored_for()
    {
        var moved = new object[] { Prompt("옮기기 전", Work), Prompt("옮긴 뒤", Other) };
        WriteIn("old", A, Prompt("옮기기 전", Work));
        File.SetLastWriteTimeUtc(Path.Combine(_root, "old", A + ".jsonl"), DateTime.UtcNow.AddDays(-1));
        WriteIn(SessionHistory.ProjectFolderName(Other), A, moved);
        var session = Assert.Single(_history.Read());
        Assert.Equal((Other, 2), (session.Directory, session.Messages));
    }

    [Fact]
    public void Search_finds_prompts_and_replies_but_not_tool_output_or_thinking()
    {
        Write(A, Prompt("로그인 토큰이 만료되면 오류가 납니다", Work), Reply("m1", "Token Refresh를 고쳤습니다", Work));
        Write(B, Prompt("다른 질문", Work), ToolResult("토큰 만료 로그", Work), Thinking("m2", "토큰 만료를 생각함", Work),
            Prompt("토큰 만료 안내문", Work, meta: true));
        _history.Read();

        var match = Assert.Single(Search("만료"));
        Assert.Equal(A, match.SessionId);
        Assert.Equal(("로그인 토큰이 ", "만료", "되면 오류가 납니다"), (match.Before, match.Match, match.After));
        Assert.Equal("Refresh", Assert.Single(Search("refresh")).Match); // 대소문자 무시
        Assert.Empty(Search("만료", B));
    }

    [Fact]
    public void Search_finds_paths_and_quotes_written_with_escapes()
    {
        Write(A, Prompt("D:\\Project\\\"설정\" 파일을\n열어 줘", Work));
        _history.Read();
        Assert.Single(Search(@"D:\Project\""설정"""));
        Assert.Equal(" 파일을 열어 줘", Assert.Single(Search("\"설정\"")).After); // 줄바꿈은 빈칸으로
    }

    [Fact]
    public void Snippet_is_one_short_line()
    {
        Write(A, Prompt(new string('가', 100) + "찾는말" + new string('나', 100), Work));
        _history.Read();
        var match = Assert.Single(Search("찾는말"));
        Assert.Equal("…" + new string('가', 20), match.Before);
        Assert.Equal(new string('나', 40) + "…", match.After);
    }

    [Fact]
    public void Search_can_be_cancelled()
    {
        Write(A, Prompt("질문", Work));
        _history.Read();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => _history.Search("질문", [A], null, cancel.Token));
    }

    [Fact]
    public void Ago_counts_hours_today_and_dates_before()
    {
        var now = new DateTimeOffset(new DateTime(2026, 12, 31, 15, 0, 0, DateTimeKind.Local));
        Assert.Equal("방금", DisplayText.Ago(now.AddSeconds(-20), now));
        Assert.Equal("5분 전", DisplayText.Ago(now.AddMinutes(-5), now));
        Assert.Equal("3시간 전", DisplayText.Ago(now.AddHours(-3), now));
        Assert.Equal("어제", DisplayText.Ago(now.AddHours(-16), now));
        Assert.Equal("12/15", DisplayText.Ago(now.AddDays(-16), now));
    }
}
