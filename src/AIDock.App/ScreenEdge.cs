using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AIDock.App;

/// <summary>창이 모니터 밖이나 작업 표시줄 아래로 나가지 않게 한다.</summary>
internal static class ScreenEdge
{
    public static void Keep(Window window)
    {
        if (double.IsNaN(window.Left) || double.IsNaN(window.Top))
            return;
        if (PresentationSource.FromVisual(window)?.CompositionTarget is { } target)
        {
            const uint nearest = 2;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromWindow(new WindowInteropHelper(window).Handle, nearest), ref info))
            {
                var topLeft = target.TransformFromDevice.Transform(new Point(info.Work.Left, info.Work.Top));
                var bottomRight = target.TransformFromDevice.Transform(new Point(info.Work.Right, info.Work.Bottom));
                window.Left = Math.Max(topLeft.X, Math.Min(window.Left, bottomRight.X - window.ActualWidth));
                window.Top = Math.Max(topLeft.Y, Math.Min(window.Top, bottomRight.Y - window.ActualHeight));
                return;
            }
        }
        var (x, y) = (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop);
        window.Left = Math.Max(x, Math.Min(window.Left, x + SystemParameters.VirtualScreenWidth - window.Width));
        window.Top = Math.Max(y, Math.Min(window.Top, y + SystemParameters.VirtualScreenHeight - window.ActualHeight));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
