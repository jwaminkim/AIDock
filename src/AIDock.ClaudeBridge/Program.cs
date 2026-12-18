using System.Text;
using AIDock.Core;

if (args is ["mark", var process, var mark])
{
    TerminalMark.Hold(uint.Parse(process), mark);
    return;
}

// Claude Code의 statusLine 명령. 입력 JSON에서 한도만 저장하고 한 줄로 보여준다.
// 실패해도 Claude Code 화면을 방해하지 않도록 항상 조용히 끝낸다.
try
{
    Console.OutputEncoding = new UTF8Encoding(false);
    using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
    var now = DateTimeOffset.Now;
    var incoming = ClaudeLimitStore.ParseStatusLine(input.ReadToEnd(), now);
    if (incoming.Count > 0)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "claude-limits.json");
        var merged = ClaudeLimitStore.Merge(ClaudeLimitStore.Read(path), incoming);
        Console.WriteLine(string.Join(" | ", merged.Where(w => !w.IsExpired(now))
            .Select(w => $"{w.Name} {DisplayText.Used(w)}, {DisplayText.Reset(w.ResetsAt!.Value, now)}")));
        ClaudeLimitStore.Write(path, merged);
    }
}
catch (Exception)
{
}
