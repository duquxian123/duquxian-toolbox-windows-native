using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DuquxianToolbox.App.Services;

/// <summary>
/// Windows 11 窗口材质（Mica）与深色标题栏支持。在 Windows 10 或调用失败时返回 false，窗口回退为纯色背景。
/// </summary>
internal static class WindowBackdrop
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaSystemBackdropType = 38;

    private const int BackdropNone = 1;
    private const int BackdropMica = 2;
    private const int CornerDoNotRound = 1;
    private const int CornerRound = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    /// <summary>
    /// 尝试为窗口启用 Mica 效果。必须在窗口句柄创建后（SourceInitialized 及之后）调用。
    /// </summary>
    public static bool Apply(Window window, bool dark, bool forceRefresh = false)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var darkValue = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkValue, sizeof(int));

        var corner = window.WindowState == WindowState.Maximized ? CornerDoNotRound : CornerRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

        var border = dark ? 0x33FFFFFF : 0x1A000000;
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref border, sizeof(int));

        if (forceRefresh)
        {
            // 切换深浅色后先撤掉再重新设置材质，确保 Mica 的色调随深色模式即时刷新
            var none = BackdropNone;
            _ = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref none, sizeof(int));
        }

        var mica = BackdropMica;
        var hr = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref mica, sizeof(int));
        if (hr != 0)
        {
            return false;
        }

        // 把 DWM 边框（也就是 Mica 材质）延伸到整个窗口：配合 WindowChrome.GlassFrameThickness=-1，
        // WPF 才会以带透明度的方式合成到 DWM 背景上，而不是画出不透明的黑色底
        var full = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        _ = DwmExtendFrameIntoClientArea(hwnd, ref full);
        return true;
    }

    /// <summary>最大化时使用直角（与系统标准窗口一致），还原后恢复圆角。</summary>
    public static void UpdateCornerPreference(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var corner = window.WindowState == WindowState.Maximized ? CornerDoNotRound : CornerRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
    }
}
