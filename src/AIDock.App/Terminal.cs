using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using AIDock.Core;

namespace AIDock.App;

/// <summary>Claude Code 터미널을 새로 열거나, 이미 열려 있는 터미널을 앞으로 가져온다.</summary>
internal static class Terminal
{
    private const string WindowsTerminalClass = "CASCADIA_HOSTING_WINDOW_CLASS";
    private static readonly TimeSpan FindTimeout = TimeSpan.FromSeconds(4);

    /// <param name="arguments">claude에 넘길 인수</param>
    public static void Open(string directory, params string[] arguments)
    {
        try
        {
            // ;은 Windows Terminal에서 명령을 나누는 글자다.
            Start("wt.exe", ["-d", directory.Replace(";", "\\;"), "claude", .. arguments]);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Windows Terminal이 없는 PC
            Start("cmd.exe", ["/k", "claude", .. arguments]);
        }

        void Start(string file, string[] list)
        {
            var info = new ProcessStartInfo(file, list) { WorkingDirectory = directory, UseShellExecute = false };
            // 위젯이 Claude Code 안에서 실행됐더라도 새 터미널은 별개의 세션으로 시작해야 한다.
            foreach (var name in info.Environment.Keys.Where(k => k == "CLAUDECODE" || k.StartsWith("CLAUDE_CODE_")).ToList())
                info.Environment.Remove(name);
            Process.Start(info)?.Dispose();
        }
    }

    /// <summary>시간이 걸리므로 백그라운드 스레드에서 호출한다.</summary>
    /// <param name="title">알고 있는 탭 제목</param>
    /// <returns>앞으로 가져왔으면 true</returns>
    public static bool Activate(int processId, string? title)
    {
        if (title is { Length: > 0 })
        {
            // 제목 앞에는 상태 기호와 공백이 붙는다.
            var tabs = FindTabs(name => name == title || name.EndsWith(" " + title, StringComparison.Ordinal));
            if (tabs.Count == 1)
                return Select(tabs[0]);
        }
        return ActivateByMark(processId) || ActivateParentWindow(processId);
    }

    /// <summary>지금 앞에 있는 창이 이 제목의 터미널인지 확인한다.</summary>
    public static bool IsInFront(string? title)
    {
        if (string.IsNullOrEmpty(title))
            return false;
        var buffer = new char[512];
        var length = GetWindowText(GetForegroundWindow(), buffer, buffer.Length);
        return new string(buffer, 0, length).EndsWith(title, StringComparison.Ordinal);
    }

    // 제목이 겹치거나 알 수 없으면 제목을 잠깐 고유하게 바꿔 찾는다.
    private static bool ActivateByMark(int processId)
    {
        if (!BridgeFile.Extract(AppPaths.Bridge))
            return false;
        var mark = "AIDock-" + Guid.NewGuid().ToString("N");
        using var bridge = Process.Start(new ProcessStartInfo(AppPaths.Bridge, ["mark", processId.ToString(), mark])
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
        });
        if (bridge is null)
            return false;
        try
        {
            for (var watch = Stopwatch.StartNew(); watch.Elapsed < FindTimeout && !bridge.HasExited;)
            {
                if (FindTabs(name => name.Contains(mark)) is [var tab, ..])
                    return Select(tab);
                Thread.Sleep(50);
            }
            return false;
        }
        finally
        {
            try
            {
                bridge.StandardInput.Close();
            }
            catch (IOException)
            {
                // 터미널이 닫혀 보조 프로그램이 먼저 끝났다.
            }
        }
    }

    // 다른 프로그램 안에 있는 터미널이면 그 프로그램 창까지만 이동한다.
    private static bool ActivateParentWindow(int processId)
    {
        for (var depth = 0; depth < 8 && processId > 4; depth++)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                if (process.ProcessName is "explorer" or "WindowsTerminal")
                    return false;
                if (process.MainWindowHandle != 0)
                {
                    BringToFront(process.MainWindowHandle);
                    return true;
                }
                var information = new nint[6];
                if (NtQueryInformationProcess(process.Handle, 0, information, information.Length * nint.Size, out _) != 0)
                    return false;
                processId = (int)information[5];
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }
        return false;
    }

    private static List<(nint Window, AutomationElement Tab)> FindTabs(Func<string, bool> matches)
    {
        var result = new List<(nint, AutomationElement)>();
        var isTab = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem);
        for (nint window = 0; (window = FindWindowEx(0, window, WindowsTerminalClass, null)) != 0;)
        {
            try
            {
                foreach (AutomationElement tab in AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants, isTab))
                {
                    if (matches(tab.Current.Name))
                        result.Add((window, tab));
                }
            }
            catch (ElementNotAvailableException)
            {
                // 찾는 동안 창이나 탭이 닫혔다.
            }
        }
        return result;
    }

    private static bool Select((nint Window, AutomationElement Tab) found)
    {
        try
        {
            ((SelectionItemPattern)found.Tab.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException)
        {
            return false;
        }
        BringToFront(found.Window);
        return true;
    }

    private static void BringToFront(nint window)
    {
        const int restore = 9;
        if (IsIconic(window))
            ShowWindow(window, restore);
        if (SetForegroundWindow(window))
            return;
        // 알림을 눌렀을 때처럼 Windows가 막으면, 지금 앞에 있는 창의 입력에 잠시 연결해 다시 시도한다.
        var front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var current = GetCurrentThreadId();
        if (!AttachThreadInput(current, front, true))
            return;
        SetForegroundWindow(window);
        AttachThreadInput(current, front, false);
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string className, string? title);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, [Out] char[] text, int size);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32")] private static extern bool AttachThreadInput(uint thread, uint target, bool attach);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("ntdll")] private static extern int NtQueryInformationProcess(nint process, int kind, [Out] nint[] information, int size, out int length);
}
