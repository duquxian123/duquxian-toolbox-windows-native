using System.IO;
using DuquxianToolbox.Core;

namespace DuquxianToolbox.Plugin.Organizer.Tests;

public class OrganizerModuleTests
{
    [Fact]
    public void Module_exposes_contract_metadata()
    {
        var module = new OrganizerModule();
        IToolModule contract = module;

        Assert.Equal("media-organizer", contract.Id);
        Assert.Equal("媒体整理", contract.Title);
        Assert.Equal("\uE91B", contract.Glyph);
        Assert.Equal(30, contract.Order);
    }

    [Theory]
    [InlineData("a.jpg", true)]
    [InlineData("a.JPEG", true)]
    [InlineData("a.tiff", true)]
    [InlineData("a.mp4", true)]
    [InlineData("a.m4v", true)]
    [InlineData("a.avi", true)]
    [InlineData(".jpg", false)]
    [InlineData("a.jpg.txt", false)]
    [InlineData("", false)]
    public void GetExtension_matches_node_extname_semantics(string fileName, bool isMedia)
    {
        Assert.Equal(isMedia, OrganizerCore.IsMediaFile(fileName));
    }

    [Fact]
    public void Preview_rows_classify_status_without_changing_plan()
    {
        var local = new DateTime(2024, 5, 1, 12, 30, 0, DateTimeKind.Local);
        DateTimeOffset takenAt = new DateTimeOffset(local).ToUniversalTime();

        OrganizerPlanItem Make(string fileName, string targetName, OrganizerTimeSource source) => new()
        {
            FileName = fileName,
            SourcePath = Path.Combine("C:\\src", fileName),
            TakenAt = takenAt,
            TimeSource = source,
            Year = "2024",
            TargetName = targetName,
            TargetPath = Path.Combine("C:\\out", "2024", targetName),
        };

        OrganizerPlanRow ready = OrganizerPlanRow.Create(Make("a.jpg", "2024-05-01.jpg", OrganizerTimeSource.Captured), null);
        OrganizerPlanRow renamed = OrganizerPlanRow.Create(Make("b.jpg", "2024-05-01-2.jpg", OrganizerTimeSource.Captured), null);
        OrganizerPlanRow estimated = OrganizerPlanRow.Create(Make("c.mp4", "2024-05-01.mp4", OrganizerTimeSource.File), null);
        OrganizerPlanRow blocked = OrganizerPlanRow.Create(Make("d.jpg", "2024-05-01.jpg", OrganizerTimeSource.Captured), "年份目录「2024」被同名文件占用，移动将失败");

        Assert.Equal(OrganizerItemStatus.Ready, ready.Status);
        Assert.Equal("2024-05-01 12:30", ready.TakenAtText);
        Assert.Equal("2024\\2024-05-01.jpg", ready.TargetText);
        Assert.True(ready.IsCaptured);
        Assert.Equal(OrganizerItemStatus.Renamed, renamed.Status);
        Assert.Equal(OrganizerItemStatus.Estimated, estimated.Status);
        Assert.False(estimated.IsCaptured);
        Assert.Equal(OrganizerItemStatus.Blocked, blocked.Status);
        Assert.Equal("异常", blocked.StatusText);
        Assert.Contains("被同名文件占用", blocked.StatusDetail);
    }
}
