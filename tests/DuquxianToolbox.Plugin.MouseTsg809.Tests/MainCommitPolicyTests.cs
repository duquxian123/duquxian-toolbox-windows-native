using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>移植自 tests/main-commit-policy.test.ts。</summary>
public class MainCommitPolicyTests
{
    [Fact]
    public async Task CommitsOnlyAfterAVerifiedDeviceWrite()
    {
        var events = new List<string>();
        var result = await TsgCommitPolicy.ApplyVerifiedThenCommitAsync(
            () =>
            {
                events.Add("apply");
                return Task.FromResult(new ApplyResult("ok", 4, Verified: true));
            },
            () =>
            {
                events.Add("commit");
                return Task.CompletedTask;
            });

        Assert.True(result.Verified);
        Assert.Equal(new[] { "apply", "commit" }, events);
    }

    [Fact]
    public async Task DoesNotCommitWhenTheWriteFails()
    {
        var committed = false;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TsgCommitPolicy.ApplyVerifiedThenCommitAsync(
                () => throw new InvalidOperationException("写入失败"),
                () =>
                {
                    committed = true;
                    return Task.CompletedTask;
                }));

        Assert.Contains("写入失败", error.Message);
        Assert.False(committed);
    }

    [Fact]
    public async Task DoesNotCommitAnUnverifiedResult()
    {
        var committed = false;
        var error = await Assert.ThrowsAsync<Tsg809Exception>(() =>
            TsgCommitPolicy.ApplyVerifiedThenCommitAsync(
                () => Task.FromResult(new ApplyResult("未确认", 1, Verified: false)),
                () =>
                {
                    committed = true;
                    return Task.CompletedTask;
                }));

        Assert.Contains("不能视为成功", error.Message);
        Assert.False(committed);
    }

    [Fact]
    public async Task MarksLocalPersistenceFailuresSeparatelyFromHardwareFailures()
    {
        var cause = new InvalidOperationException("disk full");
        var error = await Assert.ThrowsAsync<LocalCommitError>(() =>
            TsgCommitPolicy.ApplyVerifiedThenCommitAsync(
                () => Task.FromResult(new ApplyResult("ok", 1, Verified: true)),
                () => throw cause));

        Assert.Same(cause, error.Cause);
    }
}
