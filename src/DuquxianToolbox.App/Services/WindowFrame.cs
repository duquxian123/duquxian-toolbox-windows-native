using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DuquxianToolbox.App.Services;

/// <summary>
/// 自绘标题栏的无边框窗口（WindowStyle=None + WindowChrome + 玻璃边框）在最大化时，
/// 系统默认会把窗口铺满整个显示器（盖住任务栏）。这里拦截 WM_GETMINMAXINFO，
/// 把最大化区域对齐到当前显示器的工作区，并在四周保留一圈不可见的缩放边框（与系统标准窗口一致）。
/// </summary>
internal static class WindowFrame
{
    private const int WmGetMinMaxInfo = 0x0024;

    private const uint MonitorDefaultToNearest = 2;

    // GetSystemMetrics / GetSystemMetricsForDpi 的索引
    private const int SmCxSizeFrame = 32;
    private const int SmCySizeFrame = 33;
    private const int SmCxPaddedBorder = 92;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved;
        public Point MaxSize;
        public Point MaxPosition;
        public Point MinTrackSize;
        public Point MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>在窗口句柄创建之后（SourceInitialized 及之后）调用，挂上窗口消息钩子。</summary>
    public static void Attach(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmGetMinMaxInfo || lParam == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            return IntPtr.Zero;
        }

        var dpi = GetDpiForWindow(hwnd);
        var borderX = FrameMetric(SmCxSizeFrame, dpi) + FrameMetric(SmCxPaddedBorder, dpi);
        var borderY = FrameMetric(SmCySizeFrame, dpi) + FrameMetric(SmCxPaddedBorder, dpi);

        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        // ptMaxPosition 相对于显示器左上角；最大化矩形 = 工作区向四周各扩出一圈不可见缩放边框，
        // 内容由 WindowChrome 自动内缩，所以任务栏不会被盖住，边缘也不会留缝。
        mmi.MaxPosition.X = info.Work.Left - info.Monitor.Left - borderX;
        mmi.MaxPosition.Y = info.Work.Top - info.Monitor.Top - borderY;
        mmi.MaxSize.X = (info.Work.Right - info.Work.Left) + (borderX * 2);
        mmi.MaxSize.Y = (info.Work.Bottom - info.Work.Top) + (borderY * 2);
        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: false);

        handled = true;
        return IntPtr.Zero;
    }

    private static int FrameMetric(int index, uint dpi)
    {
        return dpi > 0 ? GetSystemMetricsForDpi(index, dpi) : GetSystemMetrics(index);
    }
}
