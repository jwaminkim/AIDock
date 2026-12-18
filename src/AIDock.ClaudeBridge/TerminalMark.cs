using System.Runtime.InteropServices;

/// <summary>
/// 탭을 찾을 수 있도록 터미널 제목을 잠깐 고유한 글자로 바꾼다.
/// 터미널에 연결된 프로그램은 그 탭이 닫힐 때 함께 종료되므로, 위젯이 아니라 이 보조 프로그램이 맡는다.
/// </summary>
internal static class TerminalMark
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(6);

    /// <summary>표준 입력이 닫힐 때까지 제목을 유지한 뒤 되돌린다.</summary>
    public static void Hold(uint processId, string mark)
    {
        FreeConsole();
        if (!AttachConsole(processId))
            return;
        var buffer = new char[1024];
        var length = GetConsoleTitle(buffer, buffer.Length);
        var original = new string(buffer, 0, (int)length);

        var finished = Task.Run(() => Console.OpenStandardInput().ReadByte());
        var until = DateTime.UtcNow + Longest;
        // 작업 중인 Claude Code는 제목을 계속 다시 쓰므로 짧은 간격으로 덮어쓴다.
        while (!finished.Wait(10) && DateTime.UtcNow < until)
            SetConsoleTitle(mark);
        SetConsoleTitle(original);
    }

    [DllImport("kernel32")] private static extern bool FreeConsole();
    [DllImport("kernel32")] private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern uint GetConsoleTitle([Out] char[] title, int size);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool SetConsoleTitle(string title);
}
