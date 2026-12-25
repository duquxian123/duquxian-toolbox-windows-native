using System.Windows;
using DuquxianToolbox.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Views;

namespace DuquxianToolbox.Plugin.MouseTsg809;

/// <summary>TSG809 鼠标驱动（Electron 插件 mouse_TSG809 的 WPF 移植版）。</summary>
public sealed class MouseTsg809Module : IToolModule
{
    public string Id => "mouse-tsg809";

    public string Title => "TSG809鼠标驱动";

    public string Glyph => "\uE962";

    public int Order => 10;

    public FrameworkElement CreateView(IToolContext context) => new Tsg809View(context);
}
