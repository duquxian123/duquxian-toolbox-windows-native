using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace DuquxianToolbox.App.Services;

/// <summary>
/// 任务栏通知区域（托盘）图标。关闭主窗口后程序留在这里：
/// 左键点击图标恢复窗口，右键弹出菜单（打开主界面 / 退出）。
/// 通过 Shell_NotifyIcon 原生接口实现，不依赖 WinForms。
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int TrayCallbackMessage = 0x8000 + 0x51; // WM_APP + 81
    private const string TrayWindowTitle = "DuquxianToolboxTrayWindow";

    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;

    private const int NimAdd = 0x00000000;
    private const int NimModify = 0x00000001;
    private const int NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;

    private const string TooltipText = "独去闲工具箱";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(int dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly uint _taskbarCreatedMessage;
    private readonly Action _openWindow;
    private readonly Action _exitApplication;
    private readonly HwndSource _source;
    private readonly ContextMenu _menu;

    private IntPtr _hwnd;
    private IntPtr _iconLarge;
    private IntPtr _iconSmall;
    private bool _hintShown;
    private bool _disposed;

    /// <summary>图标是否已成功加入通知区域；失败时关闭窗口仍按普通退出处理，避免窗口藏起来找不回。</summary>
    public bool IsAvailable { get; private set; }

    public TrayIconService(Action openWindow, Action exitApplication)
    {
        _openWindow = openWindow;
        _exitApplication = exitApplication;
        _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");
        _menu = BuildMenu();

        var parameters = new HwndSourceParameters(TrayWindowTitle)
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = 0,
        };
        _source = new HwndSource(parameters);
        _hwnd = _source.Handle;
        _source.AddHook(WndProc);

        IsAvailable = AddIcon();
    }

    /// <summary>第一次关闭到托盘时提示一次，之后不再打扰。</summary>
    public void NotifyMinimizedOnce()
    {
        if (!IsAvailable || _hintShown || _disposed)
        {
            return;
        }

        _hintShown = true;
        var data = CreateData();
        data.uFlags = NifInfo;
        data.szInfoTitle = TooltipText;
        data.szInfo = "已最小化到通知区域，右键图标可退出";
        data.dwInfoFlags = NiifInfo;
        data.uTimeoutOrVersion = 5000;
        Shell_NotifyIconW(NimModify, ref data);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hwnd != IntPtr.Zero)
        {
            var data = CreateData();
            Shell_NotifyIconW(NimDelete, ref data);
        }

        if (_menu.IsOpen)
        {
            _menu.IsOpen = false;
        }

        _source.RemoveHook(WndProc);
        _source.Dispose();

        if (_iconSmall != IntPtr.Zero)
        {
            DestroyIcon(_iconSmall);
        }

        if (_iconLarge != IntPtr.Zero)
        {
            DestroyIcon(_iconLarge);
        }

        _iconSmall = IntPtr.Zero;
        _iconLarge = IntPtr.Zero;
        _hwnd = IntPtr.Zero;
        IsAvailable = false;
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu
        {
            Style = (Style)Application.Current.FindResource("TrayContextMenuStyle"),
            Placement = PlacementMode.MousePoint,
            StaysOpen = false,
        };

        var itemStyle = (Style)Application.Current.FindResource("TrayMenuItemStyle");
        var openItem = new MenuItem { Header = "打开主界面", Style = itemStyle };
        openItem.Click += (_, _) => _openWindow();
        var exitItem = new MenuItem { Header = "退出", Style = itemStyle };
        exitItem.Click += (_, _) =>
        {
            _menu.IsOpen = false;
            _exitApplication();
        };

        menu.Items.Add(openItem);
        menu.Items.Add(exitItem);
        return menu;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMessage != 0 && (uint)msg == _taskbarCreatedMessage)
        {
            // 资源管理器重启后重新挂上托盘图标
            IsAvailable = AddIcon();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg != TrayCallbackMessage)
        {
            return IntPtr.Zero;
        }

        var mouseMessage = (int)lParam.ToInt64() & 0xFFFF;
        switch (mouseMessage)
        {
            case WmLButtonUp:
            case WmLButtonDblClk:
                _openWindow();
                handled = true;
                break;
            case WmRButtonUp:
            case WmContextMenu:
                ShowMenu();
                handled = true;
                break;
        }

        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        if (_disposed)
        {
            return;
        }

        // 先让托盘消息窗口到前台，点击别处时菜单才会正常收起
        SetForegroundWindow(_hwnd);
        _menu.Placement = PlacementMode.MousePoint;
        _menu.IsOpen = false;
        _menu.IsOpen = true;
    }

    private bool AddIcon()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return false;
        }

        if (_iconSmall == IntPtr.Zero && _iconLarge == IntPtr.Zero)
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                ExtractIconExW(exe, 0, out _iconLarge, out _iconSmall, 1);
            }
        }

        var icon = _iconSmall != IntPtr.Zero ? _iconSmall : _iconLarge;
        var data = CreateData();
        data.uFlags = NifMessage | NifTip | (icon != IntPtr.Zero ? NifIcon : 0u);
        data.uCallbackMessage = (uint)TrayCallbackMessage;
        data.hIcon = icon;
        data.szTip = TooltipText;
        return Shell_NotifyIconW(NimAdd, ref data);
    }

    private NotifyIconData CreateData() => new()
    {
        cbSize = Marshal.SizeOf<NotifyIconData>(),
        hWnd = _hwnd,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };
}
