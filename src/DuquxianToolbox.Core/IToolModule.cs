using System.Windows;

namespace DuquxianToolbox.Core;

/// <summary>
/// 工具箱模块契约。实现此接口并在类型上提供公共无参构造函数，即可被工具箱自动发现：
/// 写在工具箱本体里的实现会作为内置工具加载；编译成 DLL 后内嵌进主程序资源（自带插件）或放进程序目录的 Plugins 文件夹（外部插件）都会作为插件加载。
/// </summary>
public interface IToolModule
{
    /// <summary>唯一标识（小写字母、数字、连字符），用于存放该工具的设置/数据。</summary>
    string Id { get; }

    /// <summary>显示名称，出现在侧边栏和页面标题上。</summary>
    string Title { get; }

    /// <summary>Segoe Fluent Icons 字体的图标字形，例如 "\uE8A5"。系统缺少该字体时会回退到 Segoe MDL2 Assets。</summary>
    string Glyph { get; }

    /// <summary>全局排序权重，越小越靠前（不再有分组）。</summary>
    int Order { get; }

    /// <summary>
    /// 创建工具的界面元素。工具箱会在第一次打开该工具时在 UI 线程上调用一次并缓存结果。
    /// </summary>
    FrameworkElement CreateView(IToolContext context);
}
