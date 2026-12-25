using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>
/// 移植自原 main/hid-session.ts 行为（原版没有独立的 vitest 文件，这里用内存假设备覆盖会话的读取、写入、
/// 读回校验与回滚路径；对应 main-client.test.ts 中与硬件交互相关的部分）。
/// </summary>
public class SessionTests
{
    private static Tsg809HidSession NewSession(FakeTsg809Device fake) => new(fake, TsgTestOptions.Session());

    [Fact]
    public async Task EnumerateKeepsOnlySupportedVendorInterfaces()
    {
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        fake.AddUnrelatedDevice();
        var session = NewSession(fake);

        var candidates = await session.EnumerateAsync();

        var candidate = Assert.Single(candidates);
        Assert.Equal("SN-1", candidate.Id);
        Assert.Equal("USB Receiver", candidate.Product);
        Assert.Equal(Tsg809Model.M3311, candidate.Model);
    }

    [Fact]
    public async Task ReadStatusReportsVersionBatteryAndRawConfigAndClosesTheHandle()
    {
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        var session = NewSession(fake);

        var status = await session.ReadStatusAsync();

        Assert.True(status.Connected);
        Assert.Equal("SN-1", status.Id);
        Assert.Equal("USB Receiver", status.Product);
        Assert.Equal(Tsg809Model.M3311, status.Model);
        Assert.Equal("1.5.0", status.Firmware);
        Assert.Equal(87, status.Battery);
        Assert.True(status.Charging);
        Assert.Equal(64, status.RawConfig.Count);
        Assert.Equal(0xaa, status.RawConfig[0]);
        Assert.Equal(0x0e, status.RawConfig[1]);
        Assert.Equal(1, fake.OpenCount);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task ReadStatusWithoutADeviceReturnsADisconnectedStatus()
    {
        var fake = new FakeTsg809Device();
        fake.ClearDevices();
        var session = NewSession(fake);

        var status = await session.ReadStatusAsync();

        Assert.False(status.Connected);
        Assert.Null(status.Id);
        Assert.Null(status.Firmware);
        Assert.Equal(Tsg809Model.Unknown, status.Model);
        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => session.ReadDeviceProfileAsync());
        Assert.Contains("未找到 TSG809 鼠标，请确认设备已连接", error.Message);
    }

    [Fact]
    public async Task OpenFailureIncludesTheOriginalError()
    {
        var fake = new FakeTsg809Device { FailOpen = true };
        var session = NewSession(fake);

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => session.ReadStatusAsync());

        Assert.Contains("无法打开 TSG809 厂商通道。请先关闭原厂驱动后重试：拒绝访问", error.Message);
    }

    [Fact]
    public async Task ReadDeviceProfileUsesLocalFallbacksForSlot9AndAlignsMacroBindings()
    {
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        // 设备槽位 3 报告为“宏槽位 1”（type 112, code1 1）。
        fake.SetStoredBinding(2, 112, 1, 0, 0);
        var session = NewSession(fake);
        List<MouseMacro> fallbackMacros =
        [
            TsgTestHelpers.Macro("m0", "一", TsgTestHelpers.KeyboardStep("s0", 4, true)),
            TsgTestHelpers.Macro("m1", "二", TsgTestHelpers.KeyboardStep("s1", 4, true)),
        ];
        List<KeyBinding> fallbackBindings = [TsgTestHelpers.KeyboardABinding(8)];

        var profile = await session.ReadDeviceProfileAsync("SN-1", fallbackMacros, fallbackBindings);

        var slot3 = profile.Bindings[2];
        Assert.Equal(112, slot3.Type);
        Assert.Equal(1, slot3.Code1);
        Assert.Equal("macro:m1", slot3.ActionId);
        Assert.Equal("m1", slot3.MacroId);
        Assert.Equal("key.a", profile.Bindings[8].ActionId);
        Assert.Equal(16, profile.Bindings[8].Type);
        Assert.Equal(4, profile.Bindings[8].Code2);
        Assert.Equal(2, profile.Macros.Count);
        Assert.Equal("一", profile.Macros[0].Title);
        Assert.Equal("二", profile.Macros[1].Title);
        Assert.Equal(2, profile.Config.DpiIndex);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task ReadDeviceProfileSubstitutesDefaultBindingsAndUsesBlankConfigFallback()
    {
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        fake.ReturnBlankConfigFrames = true;
        var session = NewSession(fake);

        var profile = await session.ReadDeviceProfileAsync("SN-1");

        var defaults = TsgProtocol.CreateDefaultState().Profile;
        Assert.Equal(TsgJson.Serialize(defaults.Config), TsgJson.Serialize(profile.Config));
        Assert.Equal("mouse.dpiCycle", profile.Bindings[5].ActionId);
        Assert.Equal("mouse.scrollUp", profile.Bindings[6].ActionId);
        Assert.Equal("mouse.scrollDown", profile.Bindings[7].ActionId);
        Assert.Equal("mouse.light", profile.Bindings[8].ActionId);
        Assert.Empty(profile.Macros);
    }

    [Fact]
    public async Task ApplyWritesSettingsAndMacrosThenVerifiesReadback()
    {
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        var session = NewSession(fake);
        var profile = TsgTestHelpers.CloneDefaultProfile();
        profile.Name = "目标";
        profile.Config.DpiIndex = 4;
        profile.Config.LightMode = 3;
        profile.Config.ReportRateIndex = 1;
        profile.Config.DpiLevels = [400, 800, 1600, 3200, 6400, 12000];
        profile.Config.SleepMinutes = 25;
        profile.Config.GameMode = true;
        profile.Bindings[5] = TsgTestHelpers.KeyboardABinding(5);
        profile.Bindings[8] = TsgTestHelpers.KeyboardABinding(8);
        profile.Macros = [TsgTestHelpers.Macro("macro-1", "复制", TsgTestHelpers.KeyboardStep("s1", 4, true, 0))];

        var baseline = await session.ReadDeviceProfileAsync("SN-1");
        var result = await session.ApplyProfileAsync("SN-1", profile, baseline);

        Assert.True(result.Verified);
        Assert.Contains("设备不支持宏回读", result.Message);
        // 3 条设置命令（灯光、配置、按键）+ 2 条宏数据块 + 1 条宏提交。
        Assert.Equal(6, result.CommandCount);
        Assert.Equal(4, fake.DeviceConfig.DpiIndex);
        Assert.Equal(3, fake.DeviceConfig.LightMode);
        Assert.Equal(1, fake.DeviceConfig.ReportRateIndex);
        Assert.Equal(25, fake.DeviceConfig.SleepMinutes);
        Assert.True(fake.DeviceConfig.GameMode);
        Assert.Equal(400, fake.DeviceConfig.DpiLevels[0]);
        Assert.Equal("key.a", fake.DeviceBindings[5].ActionId);
        // 假设备与真实设备一致：槽位 9 读回恒为零（解析时回退为默认的 mouse.light），但写入仍被读回校验忽略。
        Assert.Equal("mouse.light", fake.DeviceBindings[8].ActionId);
        Assert.Equal(2, fake.MacroDataWriteCount);
        Assert.Equal(1, fake.MacroCommitCount);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task ApplyRollsBackSettingsAndBindingsWhenBindingsReadbackMismatches()
    {
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        fake.BreakBindingsWriteBackOnce = true;
        var session = NewSession(fake);
        var baseline = await session.ReadDeviceProfileAsync("SN-1");
        var target = TsgTestHelpers.CloneDefaultProfile();
        target.Name = "目标";
        target.Config.DpiIndex = 4;
        target.Bindings[5] = TsgTestHelpers.KeyboardABinding(5);

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => session.ApplyProfileAsync("SN-1", target, baseline));

        Assert.Equal("apply-rolled-back", error.Code);
        Assert.Contains("按键写入后读回不一致", error.Message);
        Assert.Equal(2, fake.BindingsWriteCount);
        Assert.Equal(2, fake.ConfigWriteCount);
        Assert.Equal(2, fake.DeviceConfig.DpiIndex);
        Assert.Equal("mouse.dpiCycle", fake.DeviceBindings[5].ActionId);
        Assert.Equal(0, fake.MacroDataWriteCount);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task ApplyReportsPartialWhenConfigReadbackNeverMatches()
    {
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        fake.BreakConfigWriteBackAlways = true;
        var session = NewSession(fake);
        var baseline = await session.ReadDeviceProfileAsync("SN-1");
        var target = TsgTestHelpers.CloneDefaultProfile();
        target.Name = "目标";
        target.Config.DpiIndex = 4;

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => session.ApplyProfileAsync("SN-1", target, baseline));

        Assert.Equal("apply-partial", error.Code);
        Assert.Contains("恢复配置与按键基线也失败", error.Message);
        Assert.Contains("配置写入后读回不一致", error.Message);
        Assert.Equal(0, fake.BindingsWriteCount);
        Assert.Equal(0, fake.MacroDataWriteCount);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task StrictConfigReadbackRejectsABlankConfigFrame()
    {
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        fake.ReturnBlankConfigFrames = true;
        var session = NewSession(fake);
        var baseline = await session.ReadDeviceProfileAsync("SN-1");
        var target = TsgTestHelpers.CloneDefaultProfile();
        target.Name = "目标";
        target.Config.DpiIndex = 4;

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => session.ApplyProfileAsync("SN-1", target, baseline));

        Assert.Equal("apply-partial", error.Code);
        Assert.Contains("设备返回空白配置", error.Message);
        Assert.Equal(0, fake.MacroDataWriteCount);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task UnknownModelAllowsReadsButRefusesWrites()
    {
        var fake = new FakeTsg809Device(product: "TSG809", serialNumber: "SN-U");
        var session = NewSession(fake);

        var profile = await session.ReadDeviceProfileAsync();

        Assert.Equal(2, profile.Config.DpiIndex);
        var applyError = await Assert.ThrowsAsync<Tsg809Exception>(() => session.ApplyProfileAsync("SN-U", profile, profile));
        Assert.Contains("TSG809 型号未知，仅允许读取，已拒绝写入", applyError.Message);
        var restoreError = await Assert.ThrowsAsync<Tsg809Exception>(() => session.RestoreProfileAsync("SN-U", profile));
        Assert.Contains("TSG809 型号未知，仅允许读取，已拒绝写入", restoreError.Message);
        Assert.Equal(0, fake.ConfigWriteCount);
        Assert.Equal(0, fake.BindingsWriteCount);
        Assert.Equal(0, fake.MacroDataWriteCount);
        Assert.Equal(0, fake.MacroCommitCount);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task Model3311RejectsDpiAbove24000BeforeAnyWrite()
    {
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        var session = NewSession(fake);
        var baseline = await session.ReadDeviceProfileAsync("SN-1");
        var target = TsgTestHelpers.CloneDefaultProfile();
        target.Config.DpiLevels = [400, 800, 1600, 3200, 6400, 26000];

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => session.ApplyProfileAsync("SN-1", target, baseline));

        Assert.Contains("第 6 档 DPI 超过 3311 模型上限 24000", error.Message);
        Assert.Equal(0, fake.ConfigWriteCount);
        Assert.Equal(0, fake.BindingsWriteCount);
        Assert.Equal(0, fake.MacroDataWriteCount);
        Assert.Equal(0, fake.MacroCommitCount);
    }

    [Fact]
    public async Task RestoreBaselineRewritesVerifiedSettingsAndResendsMacros()
    {
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        var session = NewSession(fake);
        var baseline = TsgTestHelpers.CloneDefaultProfile();
        baseline.Name = "基线";
        baseline.Config.LightMode = 4;
        baseline.Config.DpiIndex = 3;
        baseline.Macros = [TsgTestHelpers.Macro("macro-1", "复制", TsgTestHelpers.KeyboardStep("s1", 4, true, 0))];

        var result = await session.RestoreProfileAsync("SN-1", baseline);

        Assert.True(result.Verified);
        Assert.Contains("宏已按本地保存数据重新发送", result.Message);
        Assert.Equal(6, result.CommandCount);
        Assert.Equal(4, fake.DeviceConfig.LightMode);
        Assert.Equal(3, fake.DeviceConfig.DpiIndex);
        Assert.Equal(2, fake.MacroDataWriteCount);
        Assert.Equal(1, fake.MacroCommitCount);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task CloseAllDisposesTrackedHandlesAndIsIdempotent()
    {
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        var session = NewSession(fake);

        var status = await session.ReadStatusAsync();
        await session.CloseAllAsync();
        await session.CloseAllAsync();

        Assert.True(status.Connected);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }
}
