using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>移植自 tests/main-apply-executor.test.ts。</summary>
public class MainApplyExecutorTests
{
    private sealed class FakeDriver : IApplyDriver
    {
        private readonly object _gate = new();
        private MouseProfile _current;
        private bool _corruptNextSettingsWrite;
        private bool _failSettingsWrite;
        private bool _failMacrosWrite;
        private int _reads;

        public FakeDriver(MouseProfile initial) => _current = initial.Clone();

        public List<MouseProfile> SettingsWrites { get; } = [];

        public List<MouseProfile> MacroWrites { get; } = [];

        public int Reads
        {
            get
            {
                lock (_gate)
                {
                    return _reads;
                }
            }
        }

        public MouseProfile Current
        {
            get
            {
                lock (_gate)
                {
                    return _current.Clone();
                }
            }
        }

        public void CorruptNextSettingsWrite() => _corruptNextSettingsWrite = true;

        public void FailSettingsWrite() => _failSettingsWrite = true;

        public void FailMacrosWrite() => _failMacrosWrite = true;

        public Task<MouseProfile> ReadDeviceProfileAsync()
        {
            lock (_gate)
            {
                _reads += 1;
                return Task.FromResult(_current.Clone());
            }
        }

        public Task<int> WriteDeviceSettingsAsync(MouseProfile next)
        {
            lock (_gate)
            {
                if (_failSettingsWrite)
                {
                    _failSettingsWrite = false;
                    throw new Tsg809Exception("配置写入后读回不一致");
                }

                SettingsWrites.Add(next.Clone());
                var stored = next.Clone();
                if (_corruptNextSettingsWrite)
                {
                    stored.Config.DpiIndex = 5;
                }

                stored.Macros = _current.Macros.Select(macro => macro.Clone()).ToList();
                _current = stored;
                _corruptNextSettingsWrite = false;
                return Task.FromResult(3);
            }
        }

        public Task<int> WriteMacrosAsync(MouseProfile next)
        {
            lock (_gate)
            {
                MacroWrites.Add(next.Clone());
                if (_failMacrosWrite)
                {
                    _failMacrosWrite = false;
                    throw new Tsg809Exception("宏写入命令发送失败");
                }

                _current.Macros = next.Macros.Select(macro => macro.Clone()).ToList();
                return Task.FromResult(4);
            }
        }
    }

    private static readonly IReadOnlyList<string> NoErrors = Array.Empty<string>();
    private static readonly IReadOnlyList<string> InvalidTargetErrors = new[] { "目标配置无效" };

    private static ApplyComparison Comparison(bool valid = true)
        => new(_ => valid ? NoErrors : InvalidTargetErrors, TsgProfileCompare.ProfilesEqual);

    [Fact]
    public async Task VerifiesSettingsAndSendsMacrosWithoutRequiringAMacroReadback()
    {
        var device = new FakeDriver(TsgTestHelpers.Profile("基线", 800));
        var target = TsgTestHelpers.Profile("目标", 1600);

        var result = await TsgApplyExecutor.ExecuteVerifiedApplyAsync(device, target, Comparison());

        Assert.True(result.Verified);
        Assert.Equal(7, result.CommandCount);
        Assert.Contains("设备不支持宏回读", result.Message);
        Assert.Equal(TsgJson.Serialize(target), TsgJson.Serialize(Assert.Single(device.SettingsWrites)));
        Assert.Equal(TsgJson.Serialize(target), TsgJson.Serialize(Assert.Single(device.MacroWrites)));
    }

    [Fact]
    public async Task VerifiesApplyWhenOnlySlot9DiffersFromTheDefaultMouseLightReadback()
    {
        var defaults = TsgProtocol.CreateDefaultState().Profile.Bindings;
        var target = TsgTestHelpers.Profile("目标", 1600);
        target.Bindings = defaults.Select(binding => binding.Clone()).ToList();
        target.Bindings[8] = TsgTestHelpers.KeyboardABinding(8);

        var readback = TsgTestHelpers.Profile("读回", 1600);
        readback.Bindings = defaults.Select(binding => binding.Clone()).ToList();

        var settingsWrites = 0;
        var macroWrites = 0;
        var reads = 0;
        var driver = new DelegateDriver(
            async () =>
            {
                reads += 1;
                await Task.CompletedTask;
                return readback.Clone();
            },
            () =>
            {
                settingsWrites += 1;
                return Task.FromResult(3);
            },
            () =>
            {
                macroWrites += 1;
                return Task.FromResult(4);
            });

        var result = await TsgApplyExecutor.ExecuteVerifiedApplyAsync(driver, target, Comparison());

        Assert.True(result.Verified);
        Assert.Equal(7, result.CommandCount);
        Assert.Equal(1, settingsWrites);
        Assert.Equal(1, macroWrites);
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task UsesTheProvidedBaselineAndOnlyReadsOnceForFinalVerification()
    {
        var baseline = TsgTestHelpers.Profile("基线", 800);
        var target = TsgTestHelpers.Profile("目标", 1600);
        var device = new FakeDriver(target);

        await TsgApplyExecutor.ExecuteVerifiedApplyAsync(device, target, Comparison(), baseline);

        Assert.Equal(1, device.Reads);
        Assert.Equal(TsgJson.Serialize(target), TsgJson.Serialize(Assert.Single(device.SettingsWrites)));
    }

    [Fact]
    public async Task KeepsBaselineRawFlagBitsWhenTheTargetDoesNotCarryThem()
    {
        var baseline = TsgTestHelpers.Profile("基线", 800);
        baseline.Config.RawWakeupFlags = 0x51;
        baseline.Config.RawHighspeedFlags = 0x03;
        var target = TsgTestHelpers.Profile("目标", 1600);
        var device = new FakeDriver(baseline);

        await TsgApplyExecutor.ExecuteVerifiedApplyAsync(device, target, Comparison(), baseline);

        var written = Assert.Single(device.SettingsWrites);
        Assert.Equal(0x51, written.Config.RawWakeupFlags);
        Assert.Equal(0x03, written.Config.RawHighspeedFlags);
        Assert.Equal(1600, written.Config.DpiLevels[0]);
    }

    [Fact]
    public async Task PrefersRawFlagBitsAlreadyCarriedByTheTargetDraft()
    {
        var baseline = TsgTestHelpers.Profile("基线", 800);
        baseline.Config.RawWakeupFlags = 0x51;
        var target = TsgTestHelpers.Profile("目标", 1600);
        target.Config.RawWakeupFlags = 0x50;
        var device = new FakeDriver(baseline);

        await TsgApplyExecutor.ExecuteVerifiedApplyAsync(device, target, Comparison(), baseline);

        var written = Assert.Single(device.SettingsWrites);
        Assert.Equal(0x50, written.Config.RawWakeupFlags);
    }

    [Fact]
    public async Task ValidatesAfterReadingTheBaselineAndNeverWritesInvalidProfiles()
    {
        var device = new FakeDriver(TsgTestHelpers.Profile("基线", 800));

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() =>
            TsgApplyExecutor.ExecuteVerifiedApplyAsync(device, TsgTestHelpers.Profile("目标", 1600), Comparison(valid: false)));

        Assert.Contains("目标配置无效", error.Message);
        Assert.Empty(device.SettingsWrites);
        Assert.Empty(device.MacroWrites);
    }

    [Fact]
    public async Task RestoresSettingsOnlyWhenSettingsWriteFails()
    {
        var baseline = TsgTestHelpers.Profile("基线", 800);
        var device = new FakeDriver(baseline);
        device.FailSettingsWrite();

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() =>
            TsgApplyExecutor.ExecuteVerifiedApplyAsync(device, TsgTestHelpers.Profile("目标", 1600), Comparison()));

        Assert.Equal("apply-rolled-back", error.Code);
        Assert.Equal(TsgJson.Serialize(baseline), TsgJson.Serialize(Assert.Single(device.SettingsWrites)));
        Assert.Empty(device.MacroWrites);
        Assert.Equal(TsgJson.Serialize(baseline), TsgJson.Serialize(device.Current));
    }

    [Fact]
    public async Task ReportsApplyPartialWhenRestoringSettingsAfterAMacroFailure()
    {
        var baseline = TsgTestHelpers.Profile("基线", 800);
        var device = new FakeDriver(baseline);
        device.FailMacrosWrite();

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() =>
            TsgApplyExecutor.ExecuteVerifiedApplyAsync(device, TsgTestHelpers.Profile("目标", 1600), Comparison()));

        Assert.Equal("apply-partial", error.Code);
        Assert.Equal(
            new[] { TsgJson.Serialize(TsgTestHelpers.Profile("目标", 1600)), TsgJson.Serialize(baseline) },
            device.SettingsWrites.Select(TsgJson.Serialize));
        Assert.Single(device.MacroWrites);
        Assert.Equal(TsgJson.Serialize(baseline.Config), TsgJson.Serialize(device.Current.Config));
    }

    [Fact]
    public async Task ReportsApplyPartialWhenReadbackFailsAfterMacrosWereSent()
    {
        var device = new FakeDriver(TsgTestHelpers.Profile("基线", 800));
        device.CorruptNextSettingsWrite();

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() =>
            TsgApplyExecutor.ExecuteVerifiedApplyAsync(device, TsgTestHelpers.Profile("目标", 1600), Comparison()));

        Assert.Equal("apply-partial", error.Code);
        Assert.Single(device.MacroWrites);
        Assert.Equal(2, device.SettingsWrites.Count);
    }

    [Fact]
    public async Task ReportsApplyPartialWhenRestoringTheSettingsBaselineCannotBeVerified()
    {
        var baseline = TsgTestHelpers.Profile("基线", 800);
        var writes = 0;
        var failing = new DelegateDriver(
            async () =>
            {
                await Task.CompletedTask;
                return TsgTestHelpers.Profile("不一致", 1200);
            },
            () =>
            {
                writes += 1;
                if (writes == 1)
                {
                    throw new Tsg809Exception("配置写入后读回不一致");
                }

                return Task.FromResult(3);
            },
            () => Task.FromResult(4));

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() =>
            TsgApplyExecutor.ExecuteVerifiedApplyAsync(failing, TsgTestHelpers.Profile("目标", 1600), Comparison(), baseline));

        Assert.Equal("apply-partial", error.Code);
        Assert.Equal(2, writes);
    }

    [Fact]
    public async Task RestoresVerifiedSettingsAndSkipsMacroRewriteWhenReadbackMismatches()
    {
        var baseline = TsgTestHelpers.Profile("基线", 800);
        var writes = 0;
        var macroWrites = 0;
        var driver = new DelegateDriver(
            async () =>
            {
                await Task.CompletedTask;
                return TsgTestHelpers.Profile("写坏的结果", 1200);
            },
            () =>
            {
                writes += 1;
                return Task.FromResult(3);
            },
            () =>
            {
                macroWrites += 1;
                return Task.FromResult(4);
            });

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() =>
            TsgApplyExecutor.ExecuteVerifiedRestoreAsync(driver, baseline, Comparison()));

        Assert.Equal("apply-partial", error.Code);
        Assert.Equal(1, writes);
        Assert.Equal(0, macroWrites);
    }

    [Fact]
    public async Task RestoresBaselineMacrosAlongWithVerifiedSettings()
    {
        var baseline = TsgTestHelpers.WithMacros(TsgTestHelpers.Profile("基线", 800), "复制", "粘贴");
        var device = new FakeDriver(TsgTestHelpers.WithMacros(TsgTestHelpers.Profile("目标", 1600), "目标宏"));

        var result = await TsgApplyExecutor.ExecuteVerifiedRestoreAsync(device, baseline, Comparison());

        Assert.True(result.Verified);
        Assert.Equal(7, result.CommandCount);
        Assert.Contains("宏已按本地保存数据重新发送", result.Message);
        Assert.Equal(TsgJson.Serialize(baseline), TsgJson.Serialize(Assert.Single(device.SettingsWrites)));
        Assert.Equal(TsgJson.Serialize(baseline), TsgJson.Serialize(Assert.Single(device.MacroWrites)));
        Assert.Equal(TsgJson.Serialize(baseline.Macros), TsgJson.Serialize(device.Current.Macros));
    }

    [Fact]
    public async Task ReportsApplyPartialWhenRestoringBaselineMacrosFailsAfterSettings()
    {
        var baseline = TsgTestHelpers.WithMacros(TsgTestHelpers.Profile("基线", 800), "复制");
        var device = new FakeDriver(TsgTestHelpers.WithMacros(TsgTestHelpers.Profile("目标", 1600), "目标宏"));
        device.FailMacrosWrite();

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() =>
            TsgApplyExecutor.ExecuteVerifiedRestoreAsync(device, baseline, Comparison()));

        Assert.Equal("apply-partial", error.Code);
        Assert.Contains("宏基线恢复失败", error.Message);
        Assert.Equal(TsgJson.Serialize(baseline), TsgJson.Serialize(Assert.Single(device.SettingsWrites)));
        Assert.Equal(TsgJson.Serialize(baseline), TsgJson.Serialize(Assert.Single(device.MacroWrites)));
    }

    [Fact]
    public async Task ReportsApplyPartialWithoutWritingMacrosWhenSettingsRestoreFails()
    {
        var baseline = TsgTestHelpers.WithMacros(TsgTestHelpers.Profile("基线", 800), "复制");
        var device = new FakeDriver(TsgTestHelpers.Profile("目标", 1600));
        device.FailSettingsWrite();

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() =>
            TsgApplyExecutor.ExecuteVerifiedRestoreAsync(device, baseline, Comparison()));

        Assert.Equal("apply-partial", error.Code);
        Assert.Contains("恢复设备配置与按键基线失败", error.Message);
        Assert.Empty(device.MacroWrites);
    }

    private sealed class DelegateDriver(
        Func<Task<MouseProfile>> read,
        Func<Task<int>> writeSettings,
        Func<Task<int>> writeMacros) : IApplyDriver
    {
        public Task<MouseProfile> ReadDeviceProfileAsync() => read();

        public Task<int> WriteDeviceSettingsAsync(MouseProfile profile) => writeSettings();

        public Task<int> WriteMacrosAsync(MouseProfile profile) => writeMacros();
    }
}
