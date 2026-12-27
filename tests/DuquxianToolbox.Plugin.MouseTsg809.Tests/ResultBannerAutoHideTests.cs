using DuquxianToolbox.Plugin.MouseTsg809.Views;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>
/// 上方 ResultBanner 的显示策略：
/// 普通成功 / 失败只走底部气泡，不再显示上方结果条；
/// 唯一例外是写入部分失败（code 为 "apply-partial"）且 isError 为 true，此时保留上方错误条与「恢复设备基线」按钮。
/// code 使用 Ordinal 精确比较，不做大小写折叠或空白裁剪。
/// </summary>
public class Tsg809ResultBannerPolicyTests
{
    [Fact]
    public void ShowsBannerForPartialApplyError()
    {
        Assert.True(Tsg809ResultBannerPolicy.ShouldShow(isError: true, code: "apply-partial"));
    }

    [Theory]
    [InlineData("apply-partial")]
    [InlineData("apply-rolled-back")]
    [InlineData("apply-failed")]
    [InlineData("write-partial")]
    public void HiddenWhenNotError(string code)
    {
        Assert.False(Tsg809ResultBannerPolicy.ShouldShow(isError: false, code: code));
    }

    [Fact]
    public void HiddenWhenNotErrorAndCodeIsNull()
    {
        Assert.False(Tsg809ResultBannerPolicy.ShouldShow(isError: false, code: null));
    }

    [Fact]
    public void HiddenWhenErrorCodeIsNull()
    {
        Assert.False(Tsg809ResultBannerPolicy.ShouldShow(isError: true, code: null));
    }

    [Fact]
    public void HiddenWhenErrorCodeIsEmpty()
    {
        Assert.False(Tsg809ResultBannerPolicy.ShouldShow(isError: true, code: ""));
    }

    [Theory]
    [InlineData("apply-rolled-back")]
    [InlineData("apply-failed")]
    [InlineData("write-partial")]
    [InlineData("apply-partial-")]
    [InlineData("partial")]
    public void HiddenForOtherErrorCodes(string code)
    {
        Assert.False(Tsg809ResultBannerPolicy.ShouldShow(isError: true, code: code));
    }

    [Theory]
    [InlineData("APPLY-PARTIAL")]
    [InlineData("Apply-Partial")]
    [InlineData(" apply-partial ")]
    [InlineData("apply-partial ")]
    [InlineData(" apply-partial")]
    [InlineData("apply\u2011partial")]
    public void HiddenWhenCodeDiffersInCaseOrWhitespace(string code)
    {
        Assert.False(Tsg809ResultBannerPolicy.ShouldShow(isError: true, code: code));
    }
}
