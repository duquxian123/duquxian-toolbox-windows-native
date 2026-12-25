using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>TSG809 可绑定动作表（对应 Electron 版 shared/actions.ts）。</summary>
public static class TsgActions
{
    private static KeyAction A(string id, string label, string group, int type, int code1, int code2 = 0, int code3 = 0)
        => new(id, label, group, type, code1, code2, code3);

    private static readonly (string Id, string Label, int Usage)[] KeyboardHidKeys = BuildKeyboardHidKeys();

    private static (string, string, int)[] BuildKeyboardHidKeys()
    {
        var list = new List<(string, string, int)>();
        for (var index = 0; index < 26; index++)
        {
            var letter = ((char)('A' + index)).ToString();
            list.Add(($"key.{letter.ToLowerInvariant()}", letter, 4 + index));
        }

        list.AddRange(
        [
            ("key.1", "1", 30),
            ("key.2", "2", 31),
            ("key.3", "3", 32),
            ("key.4", "4", 33),
            ("key.5", "5", 34),
            ("key.6", "6", 35),
            ("key.7", "7", 36),
            ("key.8", "8", 37),
            ("key.9", "9", 38),
            ("key.0", "0", 39),
            ("key.enter", "Enter", 40),
            ("key.esc", "Esc", 41),
            ("key.backspace", "Backspace", 42),
            ("key.tab", "Tab", 43),
            ("key.space", "空格", 44),
            ("key.f1", "F1", 58),
            ("key.f2", "F2", 59),
            ("key.f3", "F3", 60),
            ("key.f4", "F4", 61),
            ("key.f5", "F5", 62),
            ("key.f6", "F6", 63),
            ("key.f7", "F7", 64),
            ("key.f8", "F8", 65),
            ("key.f9", "F9", 66),
            ("key.f10", "F10", 67),
            ("key.f11", "F11", 68),
            ("key.f12", "F12", 69),
            ("key.insert", "Insert", 73),
            ("key.home", "Home", 74),
            ("key.pageUp", "Page Up", 75),
            ("key.delete", "Delete", 76),
            ("key.end", "End", 77),
            ("key.pageDown", "Page Down", 78),
            ("key.right", "方向右", 79),
            ("key.left", "方向左", 80),
            ("key.down", "方向下", 81),
            ("key.up", "方向上", 82),
            ("key.leftCtrl", "左 Ctrl", 224),
            ("key.leftShift", "左 Shift", 225),
            ("key.leftAlt", "左 Alt", 226),
            ("key.leftWin", "左 Win", 227),
            ("key.rightCtrl", "右 Ctrl", 228),
            ("key.rightShift", "右 Shift", 229),
            ("key.rightAlt", "右 Alt", 230),
            ("key.rightWin", "右 Win", 231),
        ]);

        return list.ToArray();
    }

    public static readonly IReadOnlyList<KeyAction> All = Build();

    private static IReadOnlyList<KeyAction> Build()
    {
        var list = new List<KeyAction>
        {
            A("mouse.left", "鼠标左键", "鼠标", 32, 1),
            A("mouse.right", "鼠标右键", "鼠标", 32, 2),
            A("mouse.middle", "鼠标中键", "鼠标", 32, 4),
            A("mouse.backward", "后退", "鼠标", 32, 8),
            A("mouse.forward", "前进", "鼠标", 32, 16),
            A("mouse.scrollUp", "滚轮上", "鼠标", 33, 56, 1),
            A("mouse.scrollDown", "滚轮下", "鼠标", 33, 56, 255),
            A("mouse.dpiCycle", "DPI 切换", "鼠标", 33, 85),
            A("mouse.light", "灯光切换", "鼠标", 33, 170),
            A("mouse.fireKey", "火力键", "鼠标", 33, 97),
            A("mouse.dpiPlus", "DPI +", "鼠标", 240, 1, 1),
            A("mouse.dpiMinus", "DPI -", "鼠标", 240, 1, 2),
            A("mouse.disabled", "禁用", "鼠标", 32, 0),

            A("keyboard.ctrlC", "Ctrl+C 复制", "键盘", 16, 1, 6),
            A("keyboard.ctrlX", "Ctrl+X 剪切", "键盘", 16, 1, 27),
            A("keyboard.ctrlV", "Ctrl+V 粘贴", "键盘", 16, 1, 25),
            A("keyboard.ctrlZ", "Ctrl+Z 撤销", "键盘", 16, 1, 29),
            A("keyboard.ctrlY", "Ctrl+Y 重做", "键盘", 16, 1, 28),
            A("keyboard.ctrlA", "Ctrl+A 全选", "键盘", 16, 1, 4),
            A("keyboard.ctrlS", "Ctrl+S 保存", "键盘", 16, 1, 22),
            A("keyboard.altTab", "Alt+Tab 切换窗口", "键盘", 16, 4, 43),
            A("keyboard.altF4", "Alt+F4 关闭窗口", "键盘", 16, 4, 61),
            A("keyboard.altLeft", "Alt+Left 后退", "键盘", 16, 4, 80),
            A("keyboard.altRight", "Alt+Right 前进", "键盘", 16, 4, 79),
            A("keyboard.winD", "Win+D 显示桌面", "键盘", 16, 8, 7),
            A("keyboard.winE", "Win+E 文件资源管理器", "键盘", 16, 8, 8),
            A("keyboard.winL", "Win+L 锁屏", "键盘", 16, 8, 15),
        };

        foreach (var (id, label, usage) in KeyboardHidKeys)
        {
            list.Add(A(id, label, "键盘", 16, 0, usage));
        }

        list.AddRange(
        [
            A("media.playPause", "播放/暂停", "多媒体", 48, 205),
            A("media.stop", "停止播放", "多媒体", 48, 183),
            A("media.previous", "上一曲", "多媒体", 48, 182),
            A("media.next", "下一曲", "多媒体", 48, 181),
            A("media.mute", "静音", "多媒体", 48, 226),
            A("media.volumeUp", "音量 +", "多媒体", 48, 233),
            A("media.volumeDown", "音量 -", "多媒体", 48, 234),
            A("media.player", "媒体播放器", "多媒体", 48, 131, 1),

            A("system.brightnessUp", "屏幕亮度 +", "系统", 48, 111),
            A("system.brightnessDown", "屏幕亮度 -", "系统", 48, 112),
            A("system.browserHome", "浏览器主页", "系统", 48, 35, 2),
            A("system.browserRefresh", "浏览器刷新", "系统", 48, 39, 2),
            A("system.browserStop", "浏览器停止", "系统", 48, 38, 2),
            A("system.browserBack", "浏览器后退", "系统", 48, 36, 2),
            A("system.browserForward", "浏览器前进", "系统", 48, 37, 2),
            A("system.browserFavorite", "浏览器收藏", "系统", 48, 42, 2),
            A("system.browserSearch", "浏览器搜索", "系统", 48, 33, 2),
            A("system.calculator", "计算器", "系统", 48, 146, 1),
            A("system.myComputer", "我的电脑", "系统", 48, 148, 1),
            A("system.mail", "邮件", "系统", 48, 138, 1),
        ]);

        return list;
    }

    private static readonly Dictionary<string, KeyAction> ById = All.ToDictionary(action => action.Id, StringComparer.Ordinal);

    public static IReadOnlyCollection<string> Groups { get; } = ["鼠标", "键盘", "多媒体", "系统"];

    public static KeyAction? FindById(string? id)
        => id is not null && ById.TryGetValue(id, out var action) ? action : null;

    public static KeyAction? Find(int type, int code1, int code2, int code3)
    {
        foreach (var item in All)
        {
            if (item.Type == type && item.Code1 == code1 && item.Code2 == code2 && item.Code3 == code3)
            {
                return item;
            }
        }

        return null;
    }

    public static IReadOnlyList<KeyAction> InGroup(string group)
        => All.Where(action => action.Group == group).ToList();

    public static KeyAction Disabled => FindById("mouse.disabled") ?? All[0];
}
