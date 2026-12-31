using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIDock.Core;

/// <param name="Title">/rename으로 붙인 이름, 없으면 Claude가 붙인 제목. 둘 다 없으면 null</param>
/// <param name="Messages">주고받은 메시지 수. 도구 실행 결과는 세지 않는다.</param>
public sealed record PastSession(
    string SessionId, string Directory, string? Title, string? Branch, int Messages, DateTimeOffset LastUsed);

/// <summary>내용 검색에서 찾은 곳. 찾은 단어 앞뒤로 한 줄만 담는다.</summary>
public sealed record SessionMatch(string SessionId, string Before, string Match, string After);

/// <summary>
/// Claude Code가 남긴 projects\&lt;폴더&gt;\&lt;세션&gt;.jsonl로 지난 대화 목록을 만든다.
/// 이름, 폴더, 브랜치, 메시지 수만 메모리에 두고 저장하지 않는다. 대화 내용은 Search 중에만 읽고 버린다.
/// 공식 문서에 없는 형식이라 모르는 줄은 건너뛴다.
/// </summary>
public sealed partial class SessionHistory(string projectsDirectory)
{
    private const int SnippetBefore = 20;
    private const int SnippetAfter = 40;

    private static readonly JavaScriptEncoder RawText = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    private static ParallelOptions Options(CancellationToken token = default) => new()
    {
        CancellationToken = token,
        MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
    };

    /// <summary>최근에 쓴 대화부터. 바뀐 파일만 이어서 읽는다.</summary>
    public IReadOnlyList<PastSession> Read()
    {
        lock (_lock)
        {
            if (!Directory.Exists(projectsDirectory))
                return [];
            // 보조 작업(subagents)은 세션 폴더 아래에 따로 있어 여기에 나오지 않는다.
            var files = Directory.EnumerateDirectories(projectsDirectory)
                .SelectMany(d => Directory.EnumerateFiles(d, "*.jsonl"))
                .Where(f => Guid.TryParse(Path.GetFileNameWithoutExtension(f), out _))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var gone in _entries.Keys.Where(k => !files.Contains(k)).ToList())
                _entries.Remove(gone);
            foreach (var file in files)
            {
                if (!_entries.ContainsKey(file))
                    _entries[file] = new Entry(file);
            }

            Parallel.ForEach(_entries.Values, Options(), entry => LogFiles.IgnoreBusy(entry.Update));

            var temporary = Normalize(Path.GetTempPath());
            return _entries.Values
                .Where(e => e is { Messages: > 0, IsSidechain: false, Directory: not null }
                    && !Normalize(e.Directory).StartsWith(temporary, StringComparison.OrdinalIgnoreCase)
                    && Directory.Exists(e.Directory))
                // 폴더 이름을 바꾸면 같은 대화가 두 폴더에 남는다. 최근 것만 보인다.
                .GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.MaxBy(e => e.LastUsed)!)
                .Select(e => new PastSession(e.Id, e.Directory!, e.CustomTitle ?? e.AiTitle, e.Branch, e.Messages, e.LastUsed))
                .OrderByDescending(s => s.LastUsed)
                .ToList();
        }
    }

    /// <summary>
    /// 내가 쓴 질문과 Claude의 답변 글에서 찾는다. 도구 실행 결과, 생각 과정, 자동으로 붙은 글은 찾지 않는다.
    /// 읽은 내용은 결과 한 줄 말고는 남기지 않는다.
    /// </summary>
    /// <param name="progress">끝낸 대화 수</param>
    public IReadOnlyList<SessionMatch> Search(string query, IReadOnlyCollection<string> sessionIds,
        IProgress<int>? progress, CancellationToken token)
    {
        query = query.Trim();
        if (query.Length == 0)
            return [];
        List<Entry> targets;
        lock (_lock)
        {
            var wanted = sessionIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            // 목록과 같이 두 폴더에 남은 대화는 최근 것에서만 찾는다.
            targets = _entries.Values.Where(e => wanted.Contains(e.Id))
                .GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.MaxBy(e => e.LastUsed)!)
                .ToList();
        }

        // 파일에는 JSON 문자열로 적혀 있으므로 같은 방식으로 바꿔서 먼저 거른다. 한글은 그대로 적힌다.
        var needle = Encoding.UTF8.GetBytes(JsonEncodedText.Encode(query, RawText).ToString());
        var found = new ConcurrentBag<SessionMatch>();
        var done = 0;
        Parallel.ForEach(targets, Options(token), entry =>
        {
            SessionMatch? match = null;
            LogFiles.IgnoreBusy(() => match = Find(entry, query, needle, token));
            if (match is not null)
                found.Add(match);
            progress?.Report(Interlocked.Increment(ref done));
        });
        token.ThrowIfCancellationRequested();
        return found.ToList();
    }

    private static SessionMatch? Find(Entry entry, string query, byte[] needle, CancellationToken token)
    {
        using var stream = Open(entry.Path);
        SessionMatch? match = null;
        var texts = new List<string>();
        JsonlTail.ReadLines(stream, line =>
        {
            if (token.IsCancellationRequested)
                return false;
            if (!ContainsIgnoreAsciiCase(line.Span, needle))
                return true;
            texts.Clear();
            var info = Parse(line.Span, texts);
            if (!info.IsPrompt && !info.IsReply)
                return true;
            foreach (var text in texts)
            {
                var index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (index >= 0)
                {
                    match = Snippet(entry.Id, text, index, query.Length);
                    return false;
                }
            }
            return true;
        }, includeLastLine: true);
        return match;
    }

    internal static SessionMatch Snippet(string id, string text, int index, int length)
    {
        var start = Math.Max(0, index - SnippetBefore);
        var end = Math.Min(text.Length, index + length + SnippetAfter);
        // 글자 하나를 반으로 자르지 않는다.
        if (start > 0 && char.IsLowSurrogate(text[start]))
            start--;
        if (end < text.Length && char.IsLowSurrogate(text[end]))
            end++;
        return new SessionMatch(id,
            (start > 0 ? "…" : "") + OneLine(text[start..index]).TrimStart(),
            OneLine(text.Substring(index, length)),
            OneLine(text[(index + length)..end]).TrimEnd() + (end < text.Length ? "…" : ""));
    }

    /// <summary>Claude Code가 대화를 저장하는 폴더 이름. 영문자와 숫자 말고는 모두 -로 바꾼다.</summary>
    public static string ProjectFolderName(string directory) => NotWord().Replace(directory, "-");

    [GeneratedRegex("[^a-zA-Z0-9]")]
    private static partial Regex NotWord();

    private static string OneLine(string text) => Spaces().Replace(text, " ");

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    internal static bool ContainsIgnoreAsciiCase(ReadOnlySpan<byte> text, ReadOnlySpan<byte> word)
    {
        if (word.IsEmpty)
            return true;
        var (lower, upper) = (Lower(word[0]), Upper(word[0]));
        for (var i = 0; i <= text.Length - word.Length; i++)
        {
            var next = text[i..].IndexOfAny(lower, upper);
            if (next < 0)
                return false;
            i += next;
            if (i > text.Length - word.Length)
                return false;
            var same = true;
            for (var j = 1; j < word.Length && same; j++)
                same = Lower(text[i + j]) == Lower(word[j]);
            if (same)
                return true;
        }
        return false;
    }

    private static byte Lower(byte b) => b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;

    private static byte Upper(byte b) => b is >= (byte)'a' and <= (byte)'z' ? (byte)(b - 32) : b;

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);

    private enum Kind { Other, User, Assistant, CustomTitle, AiTitle }

    private struct LineInfo
    {
        public Kind Kind;
        public bool IsMeta, IsSidechain, IsToolResult, IsSummary, HasText;
        public string? Cwd, Branch, Title, MessageId;

        /// <summary>사용자가 직접 쓴 질문</summary>
        public readonly bool IsPrompt => Kind == Kind.User && HasText && !IsMeta && !IsToolResult && !IsSummary;

        /// <summary>Claude가 쓴 답변 글</summary>
        public readonly bool IsReply => Kind == Kind.Assistant && HasText;
    }

    /// <param name="texts">null이 아니면 질문과 답변 글을 담는다.</param>
    private static LineInfo Parse(ReadOnlySpan<byte> line, List<string>? texts)
    {
        var info = new LineInfo();
        try
        {
            var reader = new Utf8JsonReader(line);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return default;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("type"u8))
                {
                    reader.Read();
                    info.Kind = reader.ValueTextEquals("user"u8) ? Kind.User
                        : reader.ValueTextEquals("assistant"u8) ? Kind.Assistant
                        : reader.ValueTextEquals("custom-title"u8) ? Kind.CustomTitle
                        : reader.ValueTextEquals("ai-title"u8) ? Kind.AiTitle
                        : Kind.Other;
                }
                else if (reader.ValueTextEquals("isMeta"u8))
                    info.IsMeta = ReadTrue(ref reader);
                else if (reader.ValueTextEquals("isSidechain"u8))
                    info.IsSidechain = ReadTrue(ref reader);
                else if (reader.ValueTextEquals("isCompactSummary"u8))
                    info.IsSummary = ReadTrue(ref reader);
                else if (reader.ValueTextEquals("toolUseResult"u8))
                {
                    info.IsToolResult = true;
                    reader.Read();
                    reader.Skip();
                }
                else if (reader.ValueTextEquals("cwd"u8))
                    info.Cwd = ReadText(ref reader);
                else if (reader.ValueTextEquals("gitBranch"u8))
                    info.Branch = ReadText(ref reader);
                else if (reader.ValueTextEquals("customTitle"u8) || reader.ValueTextEquals("aiTitle"u8))
                    info.Title = ReadText(ref reader);
                else if (reader.ValueTextEquals("message"u8))
                {
                    reader.Read();
                    ReadMessage(ref reader, ref info, texts);
                }
                else
                {
                    reader.Read();
                    reader.Skip();
                }
            }
        }
        // 값의 종류가 예상과 다르면 ValueTextEquals가 InvalidOperationException을 던진다.
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return default;
        }
        return info;
    }

    private static void ReadMessage(ref Utf8JsonReader reader, ref LineInfo info, List<string>? texts)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return;
        }
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("id"u8))
                info.MessageId = ReadText(ref reader);
            else if (reader.ValueTextEquals("content"u8))
            {
                reader.Read();
                if (reader.TokenType == JsonTokenType.String)
                    AddText(ref reader, ref info, texts);
                else if (reader.TokenType == JsonTokenType.StartArray)
                {
                    // 글 조각만 읽는다. 도구 결과(content), 도구 입력(input), 생각 과정(thinking)은 건너뛴다.
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (reader.TokenType != JsonTokenType.StartObject)
                        {
                            reader.Skip();
                            continue;
                        }
                        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                        {
                            var isText = reader.ValueTextEquals("text"u8);
                            reader.Read();
                            if (isText && reader.TokenType == JsonTokenType.String)
                                AddText(ref reader, ref info, texts);
                            else
                                reader.Skip();
                        }
                    }
                }
                else
                    reader.Skip();
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }
    }

    private static void AddText(ref Utf8JsonReader reader, ref LineInfo info, List<string>? texts)
    {
        info.HasText = true;
        texts?.Add(reader.GetString()!);
    }

    private static bool ReadTrue(ref Utf8JsonReader reader)
    {
        reader.Read();
        reader.Skip();
        return reader.TokenType == JsonTokenType.True;
    }

    private static string? ReadText(ref Utf8JsonReader reader)
    {
        reader.Read();
        if (reader.TokenType == JsonTokenType.String)
            return reader.GetString() is { Length: > 0 } text ? text : null;
        reader.Skip();
        return null;
    }

    /// <summary>대화 파일 하나의 요약. 지난번에 읽은 곳부터 이어서 읽는다.</summary>
    private sealed class Entry(string path)
    {
        private long _offset;
        private long _length = -1;
        private string? _lastReply;
        private bool _directoryMatches;
        private readonly string _folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path)!);

        public string Path { get; } = path;
        public string Id { get; } = System.IO.Path.GetFileNameWithoutExtension(path);
        public string? Directory { get; private set; }
        public string? Branch { get; private set; }
        public string? CustomTitle { get; private set; }
        public string? AiTitle { get; private set; }
        public int Messages { get; private set; }
        public bool IsSidechain { get; private set; }
        public DateTimeOffset LastUsed { get; private set; }

        public void Update()
        {
            var file = new FileInfo(Path);
            if (!file.Exists || file.Length == _length)
                return;
            using var stream = Open(Path);
            if (stream.Length < _offset)
                Reset();
            stream.Position = _offset;
            _offset += JsonlTail.ReadLines(stream, line => Apply(Parse(line.Span, null)), includeLastLine: false);
            _length = stream.Length;
            LastUsed = file.LastWriteTimeUtc;
        }

        private void Reset()
        {
            (_offset, _lastReply, _directoryMatches, Directory, Branch, CustomTitle, AiTitle, Messages, IsSidechain) =
                (0, null, false, null, null, null, null, 0, false);
        }

        private void Apply(LineInfo line)
        {
            switch (line.Kind)
            {
                case Kind.CustomTitle:
                    CustomTitle = line.Title ?? CustomTitle;
                    return;
                case Kind.AiTitle:
                    AiTitle = line.Title ?? AiTitle;
                    return;
                case Kind.User or Kind.Assistant:
                    break;
                default:
                    return;
            }
            // Claude Code는 지금 폴더에 맞는 저장 폴더에서 대화를 찾으므로 그 폴더에서 열어야 이어진다.
            // 맞는 폴더가 없으면 처음 연 폴더를 쓴다.
            if (line.Cwd is { } cwd && (Directory is null || !_directoryMatches))
            {
                var matches = ProjectFolderName(cwd).Equals(_folder, StringComparison.OrdinalIgnoreCase);
                if (Directory is null || matches)
                    (Directory, _directoryMatches) = (cwd, matches);
            }
            // Git 폴더가 아니거나 브랜치가 없으면 HEAD로 적힌다.
            if (line.Branch is { } branch && branch != "HEAD")
                Branch = branch;
            if (line.IsSidechain && Messages == 0)
                IsSidechain = true;
            if (line.IsPrompt)
                Messages++;
            // 답변 하나가 여러 줄로 나뉘어 기록되므로 메시지 번호가 바뀔 때만 센다.
            else if (line.IsReply && line.MessageId != _lastReply)
            {
                Messages++;
                _lastReply = line.MessageId;
            }
        }
    }
}
