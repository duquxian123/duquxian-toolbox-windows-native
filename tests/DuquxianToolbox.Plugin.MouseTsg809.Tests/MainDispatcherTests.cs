using System.Text.Json.Nodes;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>移植自 tests/main-worker-handler.test.ts（worker 进程已去掉，命令分发逻辑保留在 Tsg809Dispatcher 中）。</summary>
public class MainDispatcherTests
{
    private sealed class FakeOperations : ITsg809SessionOperations
    {
        public List<string> Calls { get; } = [];

        public List<MouseDeviceCandidate> Devices { get; } = [];

        public string? LastStatusId { get; private set; }

        public (string? Id, IReadOnlyList<MouseMacro>? Macros, IReadOnlyList<KeyBinding>? Bindings)? LastRead { get; private set; }

        public (string Id, MouseProfile Profile, MouseProfile Baseline)? LastApply { get; private set; }

        public (string Id, MouseProfile Profile)? LastRestore { get; private set; }

        public int CloseCount { get; private set; }

        public Task<List<MouseDeviceCandidate>> EnumerateAsync()
        {
            Calls.Add("enumerate");
            return Task.FromResult(Devices.ToList());
        }

        public Task<MouseDeviceStatus> ReadStatusAsync(string? id)
        {
            Calls.Add("status");
            LastStatusId = id;
            return Task.FromResult(TsgHardware.CreateDisconnectedStatus(0));
        }

        public Task<MouseProfile> ReadDeviceProfileAsync(
            string? id,
            IReadOnlyList<MouseMacro>? fallbackMacros,
            IReadOnlyList<KeyBinding>? fallbackBindings)
        {
            Calls.Add("read-device-profile");
            LastRead = (id, fallbackMacros, fallbackBindings);
            return Task.FromResult(TsgTestHelpers.Profile("设备", 800));
        }

        public Task<ApplyResult> ApplyProfileAsync(string id, MouseProfile profile, MouseProfile baseline)
        {
            Calls.Add("apply");
            LastApply = (id, profile, baseline);
            return Task.FromResult(new ApplyResult("ok", 3, true));
        }

        public Task<ApplyResult> RestoreProfileAsync(string id, MouseProfile baseline)
        {
            Calls.Add("restore");
            LastRestore = (id, baseline);
            return Task.FromResult(new ApplyResult("restored", 3, true));
        }

        public Task CloseAsync()
        {
            Calls.Add("close");
            CloseCount += 1;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void ExposesOnlyTheExpectedCommands()
    {
        Assert.Equal(
            new[] { "enumerate", "status", "read-device-profile", "apply", "restore", "close" },
            Tsg809Dispatcher.Commands);
    }

    [Fact]
    public async Task PassesBaselineAndTargetProfilesToApply()
    {
        var ops = new FakeOperations();
        var handler = Tsg809Dispatcher.CreateHandler(ops);
        var target = TsgTestHelpers.Profile("目标", 800);
        var baseline = TsgTestHelpers.Profile("基线", 800);

        await handler(new Tsg809Command
        {
            Cmd = "apply",
            Id = JsonValue.Create("mouse-1"),
            Profile = TsgJson.ToNode(target),
            Baseline = TsgJson.ToNode(baseline),
        });

        var call = ops.LastApply!.Value;
        Assert.Equal("mouse-1", call.Id);
        Assert.Equal(TsgJson.Serialize(target), TsgJson.Serialize(call.Profile));
        Assert.Equal(TsgJson.Serialize(baseline), TsgJson.Serialize(call.Baseline));
        Assert.Equal(new[] { "apply" }, ops.Calls);
    }

    [Fact]
    public async Task PassesLocalFallbackMacrosAndBindingsWhenReadingTheDeviceProfile()
    {
        var ops = new FakeOperations();
        var handler = Tsg809Dispatcher.CreateHandler(ops);
        var fallbackMacros = TsgTestHelpers.Profile("本地", 800).Macros;
        List<KeyBinding> fallbackBindings = [TsgTestHelpers.KeyboardABinding(8)];

        await handler(new Tsg809Command
        {
            Cmd = "read-device-profile",
            Id = JsonValue.Create("mouse-1"),
            FallbackMacros = TsgJson.ToNode(fallbackMacros),
            FallbackBindings = TsgJson.ToNode(fallbackBindings),
        });

        var call = ops.LastRead!.Value;
        Assert.Equal("mouse-1", call.Id);
        Assert.NotNull(call.Macros);
        Assert.Empty(call.Macros!);
        Assert.NotNull(call.Bindings);
        Assert.Equal(TsgJson.Serialize(fallbackBindings), TsgJson.Serialize(call.Bindings!));
    }

    [Fact]
    public async Task RejectsInvalidLocalFallbackBindingsBeforeReadingTheDevice()
    {
        var ops = new FakeOperations();
        var handler = Tsg809Dispatcher.CreateHandler(ops);

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => handler(new Tsg809Command
        {
            Cmd = "read-device-profile",
            Id = JsonValue.Create("mouse-1"),
            FallbackBindings = JsonValue.Create("bad"),
        }));

        Assert.Contains("本地按键数据无效", error.Message);
        Assert.Empty(ops.Calls);
    }

    [Fact]
    public async Task TreatsExplicitNullFallbacksAsInvalidLocalDataLikeTheOriginalHandler()
    {
        var ops = new FakeOperations();
        var handler = Tsg809Dispatcher.CreateHandler(ops);

        // 原版只有 undefined 才视为“未提供”；显式 null 会报本地数据无效。
        var macroError = await Assert.ThrowsAsync<Tsg809Exception>(() => handler(new Tsg809Command
        {
            Cmd = "read-device-profile",
            Id = JsonValue.Create("mouse-1"),
            FallbackMacros = null,
        }));
        Assert.Contains("本地宏数据无效", macroError.Message);

        var bindingError = await Assert.ThrowsAsync<Tsg809Exception>(() => handler(new Tsg809Command
        {
            Cmd = "read-device-profile",
            Id = JsonValue.Create("mouse-1"),
            FallbackBindings = null,
        }));
        Assert.Contains("本地按键数据无效", bindingError.Message);
        Assert.Empty(ops.Calls);
    }

    [Fact]
    public async Task OmitsFallbacksWhenTheyWereNotProvided()
    {
        var ops = new FakeOperations();
        var handler = Tsg809Dispatcher.CreateHandler(ops);

        await handler(new Tsg809Command
        {
            Cmd = "read-device-profile",
            Id = JsonValue.Create("mouse-1"),
        });

        var call = ops.LastRead!.Value;
        Assert.Equal("mouse-1", call.Id);
        Assert.Null(call.Macros);
        Assert.Null(call.Bindings);
    }

    [Fact]
    public async Task RejectsMalformedApplyPayloadsBeforeTouchingOperations()
    {
        var ops = new FakeOperations();
        var handler = Tsg809Dispatcher.CreateHandler(ops);

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => handler(new Tsg809Command
        {
            Cmd = "apply",
            Id = JsonValue.Create("mouse-1"),
            Profile = TsgJson.ToNode(TsgTestHelpers.Profile("目标", 800)),
        }));

        Assert.Contains("设备基线无效", error.Message);
        Assert.Empty(ops.Calls);
    }

    [Fact]
    public async Task ClosesHandlesAndRejectsUnknownRequests()
    {
        var ops = new FakeOperations();
        var handler = Tsg809Dispatcher.CreateHandler(ops);

        var closeResult = await handler(new Tsg809Command { Cmd = "close" });
        Assert.Equal(new CloseResult(true), closeResult);
        Assert.Equal(1, ops.CloseCount);

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => handler(new Tsg809Command { Cmd = "diagnostic" }));
        Assert.Contains("未知的 TSG809 请求", error.Message);
    }
}
