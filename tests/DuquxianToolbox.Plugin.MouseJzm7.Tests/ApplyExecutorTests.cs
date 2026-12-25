namespace DuquxianToolbox.Plugin.MouseJzm7.Tests;

/// <summary>移植自 tests/apply-executor.test.ts；用假驱动验证回滚流程，与真实 HID 解耦。</summary>
public class ApplyExecutorTests
{
    private sealed class FakeDriver : IApplyDriver
    {
        private readonly Func<string, IApplyDevice> _open;

        public FakeDriver(Func<string, IApplyDevice> open) => _open = open;

        public Task<IApplyDevice> OpenAsync(string id) => Task.FromResult(_open(id));
    }

    private sealed class FakeDevice : IApplyDevice
    {
        private readonly Func<Task> _drain;
        private readonly Func<DeviceCommand, Action, Task> _execute;
        private readonly Func<Task> _close;

        public FakeDevice(Func<Task> drain, Func<DeviceCommand, Action, Task> execute, Func<Task> close)
        {
            _drain = drain;
            _execute = execute;
            _close = close;
        }

        public Task DrainAsync() => _drain();

        public Task ExecuteAsync(DeviceCommand command, Action markWriteAttempted) => _execute(command, markWriteAttempted);

        public Task CloseAsync() => _close();
    }

    private static void AssertSameCommands(IEnumerable<DeviceCommand> expected, IEnumerable<DeviceCommand> actual)
    {
        Assert.Equal(
            expected.Select(command => Jzm7Json.Serialize(command)).ToList(),
            actual.Select(command => Jzm7Json.Serialize(command)).ToList());
    }

    [Fact]
    public async Task ClosesTheFailedHandleAndRestoresThePreviousProfileOnce()
    {
        var target = Jzm7Protocol.CreateDefaultProfile(1);
        target.Name = "目标配置";
        target.RateIndex = 0;
        var rollback = Jzm7Protocol.CreateDefaultProfile(1);
        rollback.Name = "原配置";

        var events = new List<string>();
        var executed = new List<(int Run, DeviceCommand Command)>();
        int openCount = 0;

        var driver = new FakeDriver(_ =>
        {
            int run = ++openCount;
            int commandCount = 0;
            events.Add($"open:{run}");
            return new FakeDevice(
                drain: () =>
                {
                    events.Add($"drain:{run}");
                    return Task.CompletedTask;
                },
                execute: (command, markWriteAttempted) =>
                {
                    commandCount += 1;
                    executed.Add((run, command));
                    markWriteAttempted();
                    if (run == 1 && commandCount == 2)
                    {
                        throw new InvalidOperationException("写入中断");
                    }

                    return Task.CompletedTask;
                },
                close: () =>
                {
                    events.Add($"close:{run}");
                    return Task.CompletedTask;
                });
        });

        var error = await Assert.ThrowsAsync<ApplyException>(
            () => ApplyExecutor.ApplyProfileWithRollbackAsync(driver, "device-1", target, rollback));

        Assert.Equal("apply-rolled-back", error.Code);
        Assert.Contains("已恢复原配置", error.Message);
        Assert.Equal(2, openCount);
        Assert.True(events.IndexOf("close:1") < events.IndexOf("open:2"));
        Assert.Equal(2 + Jzm7Protocol.BuildApplyPlan(rollback).Count, executed.Count);
        AssertSameCommands(Jzm7Protocol.BuildApplyPlan(target).Take(2), executed.Take(2).Select(entry => entry.Command));
        AssertSameCommands(Jzm7Protocol.BuildApplyPlan(rollback), executed.Skip(2).Select(entry => entry.Command));
    }

    [Fact]
    public async Task ReportsApplyPartialWhenRestoringThePreviousProfileFails()
    {
        var target = Jzm7Protocol.CreateDefaultProfile(1);
        var rollback = Jzm7Protocol.CreateDefaultProfile(1);
        int openCount = 0;

        var driver = new FakeDriver(_ =>
        {
            int run = ++openCount;
            int commandCount = 0;
            return new FakeDevice(
                drain: () => Task.CompletedTask,
                execute: (_, markWriteAttempted) =>
                {
                    commandCount += 1;
                    markWriteAttempted();
                    if (run == 1 && commandCount == 2)
                    {
                        throw new InvalidOperationException("目标配置写入失败");
                    }

                    if (run == 2 && commandCount == 1)
                    {
                        throw new InvalidOperationException("原配置恢复失败");
                    }

                    return Task.CompletedTask;
                },
                close: () => Task.CompletedTask);
        });

        var error = await Assert.ThrowsAsync<ApplyException>(
            () => ApplyExecutor.ApplyProfileWithRollbackAsync(driver, "device-1", target, rollback));

        Assert.Equal("apply-partial", error.Code);
        Assert.Contains("部分参数可能已写入，请点击取消修改后重新应用", error.Message);
        Assert.Equal(2, openCount);
    }

    [Fact]
    public async Task ThrowsTheOriginalErrorWithoutRetryingWhenNoWriteWasAttempted()
    {
        var original = new InvalidOperationException("读取设备失败");
        int openCount = 0;
        int closeCount = 0;
        int executeCount = 0;
        var driver = new FakeDriver(_ =>
        {
            openCount += 1;
            return new FakeDevice(
                drain: () => throw original,
                execute: (_, _) =>
                {
                    executeCount += 1;
                    return Task.CompletedTask;
                },
                close: () =>
                {
                    closeCount += 1;
                    return Task.CompletedTask;
                });
        });

        var caught = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ApplyExecutor.ApplyProfileWithRollbackAsync(
                driver,
                "device-1",
                Jzm7Protocol.CreateDefaultProfile(1),
                Jzm7Protocol.CreateDefaultProfile(1)));

        Assert.Same(original, caught);
        Assert.Equal(1, openCount);
        Assert.Equal(1, closeCount);
        Assert.Equal(0, executeCount);
    }

    [Fact]
    public async Task DoesNotRetryTheWholeTargetProfileWhenNoRollbackProfileIsAvailable()
    {
        var failure = new InvalidOperationException("第二条命令失败");
        var executed = new List<DeviceCommand>();
        int openCount = 0;
        var driver = new FakeDriver(_ =>
        {
            openCount += 1;
            int commandCount = 0;
            return new FakeDevice(
                drain: () => Task.CompletedTask,
                execute: (command, markWriteAttempted) =>
                {
                    commandCount += 1;
                    markWriteAttempted();
                    executed.Add(command);
                    if (commandCount == 2)
                    {
                        throw failure;
                    }

                    return Task.CompletedTask;
                },
                close: () => Task.CompletedTask);
        });

        var caught = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ApplyExecutor.ApplyProfileOnceAsync(driver, "device-1", Jzm7Protocol.CreateDefaultProfile(1)));

        Assert.Same(failure, caught);
        Assert.Equal(1, openCount);
        Assert.Equal(2, executed.Count);
    }
}
