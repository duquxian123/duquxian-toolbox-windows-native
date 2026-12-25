using System.Windows;
using DuquxianToolbox.Core;

namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>JZM7 鼠标驱动（Electron 插件 mouse_JZM7 的 WPF 移植版）。</summary>
public sealed class MouseJzm7Module : IToolModule
{
    public string Id => "mouse-jzm7";

    public string Title => "JZM7鼠标驱动";

    public string Glyph => "\uE962";

    public int Order => 20;

    public FrameworkElement CreateView(IToolContext context) => new Jzm7View(context);
}
