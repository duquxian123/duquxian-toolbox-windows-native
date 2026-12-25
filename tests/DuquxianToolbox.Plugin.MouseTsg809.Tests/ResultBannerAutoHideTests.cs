using DuquxianToolbox.Plugin.MouseTsg809.Views;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>
/// 「写入成功」结果提示条的自动消失规则：只有写入成功的 Success 结果会在 10 秒无操作后关闭；
/// 读取成功、恢复基线成功、Info 提示与所有错误都保持常驻，直到手动点 ×。
/// </summary>
public class ResultBannerAutoHideTests
{
    [Fact]
    public void DelayIsTenSeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), ResultBannerAutoHide.Delay);
    }

    [Fact]
    public void AppliesOnlyToWriteSuccessResult()
    {
        Assert.True(ResultBannerAutoHide.Applies(isSuccess: true, ResultBannerAutoHide.Title));
        Assert.Equal("写入成功", ResultBannerAutoHide.Title);
    }

    [Theory]
    [InlineData(true, "已读取设备配置")]
    [InlineData(true, "设备基线已恢复")]
    [InlineData(true, "已恢复设备基线")]
    [InlineData(true, "写入成功 · 部分写入")]
    [InlineData(false, "写入成功")]
    [InlineData(false, "写入失败")]
    [InlineData(false, "写入失败 · 部分写入")]
    [InlineData(false, "写入失败 · 已回滚")]
    public void DoesNotApplyToOtherResults(bool isSuccess, string title)
    {
        Assert.False(ResultBannerAutoHide.Applies(isSuccess, title));
    }
}
