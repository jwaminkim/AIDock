using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace AIDock.App;

/// <summary>트레이 아이콘과 메뉴. Windows Forms를 함께 싣지 않으려고 Win32 API를 직접 쓴다.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const int TrayMessage = 0x8001;
    private const int LeftButtonUp = 0x0202, RightButtonUp = 0x0205, BalloonClick = 0x0405;
    private const uint Add = 0, Modify = 1, Delete = 2;
    private const uint HasMessage = 1, HasIcon = 2, HasTip = 4, HasInfo = 0x10;
    private const int ApplicationIcon = 32512;
    private const uint RightButton = 0x0002, ReturnCommand = 0x0100;

    private readonly Func<bool> _isWidgetVisible;
    private readonly Action _toggleWidget;
    private readonly Action _openSettings;
    private readonly Action _exit;
    private readonly HwndSource _window;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private NotifyIconData _data;
    private Action? _balloonClicked;

    public TrayIcon(Func<bool> isWidgetVisible, Action toggleWidget, Action openSettings, Action exit)
    {
        (_isWidgetVisible, _toggleWidget, _openSettings, _exit) = (isWidgetVisible, toggleWidget, openSettings, exit);

        // 트레이 알림을 받기만 하는 보이지 않는 창
        _window = new HwndSource(new HwndSourceParameters("AIDock.Tray") { WindowStyle = 0, Width = 0, Height = 0 });
        _window.AddHook(OnMessage);
        _data = new NotifyIconData
        {
            Size = Marshal.SizeOf<NotifyIconData>(),
            Window = _window.Handle,
            Flags = HasMessage | HasIcon | HasTip,
            CallbackMessage = TrayMessage,
            // exe에 들어 있는 앱 아이콘(ApplicationIcon)을 작은 아이콘 크기로 읽는다.
            Icon = LoadImage(GetModuleHandle(null), ApplicationIcon, 1, GetSystemMetrics(49), GetSystemMetrics(50), 0),
            Tip = "AIDock",
        };
        Shell_NotifyIcon(Add, ref _data);
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == TrayMessage)
        {
            handled = true;
            if ((int)lParam == LeftButtonUp)
                Run(_toggleWidget);
            else if ((int)lParam == RightButtonUp)
                ShowMenu();
            else if ((int)lParam == BalloonClick && _balloonClicked is { } clicked)
                Run(clicked);
        }
        else if (message == _taskbarCreated)
        {
            // 탐색기가 다시 시작되면 아이콘이 사라지므로 다시 등록한다.
            Shell_NotifyIcon(Add, ref _data);
        }
        return 0;
    }

    /// <summary>Windows 알림을 띄운다. 새 알림이 오면 이전 알림의 동작은 사라진다.</summary>
    public void Notify(string title, string text, Action? clicked = null)
    {
        const uint respectQuietTime = 0x80;
        _balloonClicked = clicked;
        var data = _data with { Flags = HasInfo, InfoTitle = Cut(title, 63), Info = Cut(text, 255), InfoFlags = respectQuietTime };
        Shell_NotifyIcon(Modify, ref data);
    }

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    private void ShowMenu()
    {
        Action[] actions = [_toggleWidget, _openSettings, _exit];
        string[] names = [_isWidgetVisible() ? "위젯 숨기기" : "위젯 보이기", "설정", "종료"];
        var menu = CreatePopupMenu();
        for (var i = 0; i < names.Length; i++)
            AppendMenu(menu, 0, i + 1, names[i]);

        // 앞 창으로 만들어야 메뉴 바깥을 눌렀을 때 메뉴가 닫힌다.
        SetForegroundWindow(_window.Handle);
        GetCursorPos(out var point);
        var selected = TrackPopupMenuEx(menu, RightButton | ReturnCommand, point.X, point.Y, _window.Handle, 0);
        DestroyMenu(menu);
        if (selected > 0)
            Run(actions[selected - 1]);
    }

    // 메시지 처리가 끝난 뒤 실행해야 종료할 때 이 창을 안전하게 없앨 수 있다.
    private void Run(Action action) => _window.Dispatcher.BeginInvoke(action);

    public void Dispose()
    {
        Shell_NotifyIcon(Delete, ref _data);
        DestroyIcon(_data.Icon);
        _window.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "LoadImageW")] private static extern nint LoadImage(nint module, nint name, uint type, int width, int height, uint flags);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32")] private static extern nint CreatePopupMenu();
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nint id, string text);
    [DllImport("user32")] private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint area);
    [DllImport("user32")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern bool GetCursorPos(out Point point);
}
