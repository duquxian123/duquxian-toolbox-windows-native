using DuquxianToolbox.Plugin.MouseTsg809.Core;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>移植自 tests/main-readback.test.ts。</summary>
public class MainReadbackTests
{
    private sealed class FakeClock
    {
        private long _current;

        public List<int> Waits { get; } = [];

        public long Now() => _current;

        public Task Sleep(int ms)
        {
            Waits.Add(ms);
            _current += ms;
            return Task.CompletedTask;
        }
    }

    private static ReadbackTiming Timing(FakeClock clock, int settleMs = 300, int pollMs = 120, int timeoutMs = 2000)
        => new()
        {
            SettleMs = settleMs,
            PollMs = pollMs,
            TimeoutMs = timeoutMs,
            Sleep = clock.Sleep,
            Now = clock.Now,
        };

    [Fact]
    public async Task WaitsForTheDeviceToSettleAndRetriesUntilTheReadbackMatches()
    {
        var clock = new FakeClock();
        string[] values = ["旧值", "旧值", "新值"];
        var reads = 0;

        var result = await TsgReadback.WaitForReadbackAsync(
            () => Task.FromResult(values[Math.Min(reads++, values.Length - 1)]),
            value => value == "新值",
            Timing(clock));

        Assert.Equal("新值", result.Value);
        Assert.True(result.Matched);
        Assert.Equal(3, result.Attempts);
        Assert.Equal(new[] { 300, 120, 120 }, clock.Waits);
    }

    [Fact]
    public async Task ReturnsImmediatelyAfterSettleWhenTheFirstReadbackAlreadyMatches()
    {
        var clock = new FakeClock();
        var reads = 0;

        var result = await TsgReadback.WaitForReadbackAsync(
            () => Task.FromResult(reads++ == 0 ? "新值" : "不应再读"),
            value => value == "新值",
            Timing(clock));

        Assert.Equal("新值", result.Value);
        Assert.True(result.Matched);
        Assert.Equal(1, result.Attempts);
        Assert.Equal(1, reads);
        Assert.Equal(new[] { 300 }, clock.Waits);
    }

    [Fact]
    public async Task StopsPollingWithAMismatchAfterTheTimeoutBudgetRunsOut()
    {
        var clock = new FakeClock();
        var reads = 0;

        var result = await TsgReadback.WaitForReadbackAsync(
            () => Task.FromResult($"旧值-{reads++}"),
            _ => false,
            Timing(clock, settleMs: 300, pollMs: 120, timeoutMs: 500));

        Assert.False(result.Matched);
        Assert.Equal(6, result.Attempts);
        Assert.Equal(new[] { 300, 120, 120, 120, 120, 20 }, clock.Waits);
    }
}
