using System.Windows;
using DuquxianToolbox.Core;

namespace DuquxianToolbox.Plugin.Organizer;

/// <summary>「媒体整理」插件模块：按拍摄时间把照片和视频移动到年份子目录并重命名为年月日。</summary>
public sealed class OrganizerModule : IToolModule
{
    public string Id => "media-organizer";

    public string Title => "媒体整理";

    public string Glyph => "\uE91B";

    public int Order => 30;

    public FrameworkElement CreateView(IToolContext context) => new OrganizerView(context);
}
