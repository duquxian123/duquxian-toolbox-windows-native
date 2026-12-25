using System.IO;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>
/// 对应 main/index.ts 的 IPC 处理与 main/client.ts 中 apply 的编排（枚举 → 读基线 → 写入 → 读回确认后才提交本地配置）。
/// 原 main-client.test.ts 中“worker 崩溃后重新拉起 worker 并自动恢复基线”的分支因不再有 worker 进程而不适用，
/// 这里改为覆盖进程内服务层的等价路径：本地回退数据、写入确认后提交、失败回滚与 apply-partial。
/// </summary>
public class ServiceTests : IDisposable
{
    private readonly List<string> _roots = [];

    private string TempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "tsg809-service-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _roots.Add(root);
        return root;
    }

    public void Dispose()
    {
        foreach (var root in _roots)
        {
            TsgTestHelpers.DeleteTempDirectory(root);
        }
    }

    [Fact]
    public async Task PassesLocalFallbacksToTheDeviceProfileReadSoSlot9KeepsItsMapping()
    {
        var root = TempRoot();
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        var service = await Tsg809Service.CreateAsync(root, fake, TsgTestOptions.Session());
        var local = service.GetProfile();
        local.Bindings[8] = TsgTestHelpers.KeyboardABinding(8);
        local.Macros = [TsgTestHelpers.Macro("macro-1", "复制", TsgTestHelpers.KeyboardStep("s1", 4, true, 0))];
        await service.SaveProfileAsync(local);

        var profile = await service.ReadDeviceProfileAsync();

        Assert.Equal("key.a", profile.Bindings[8].ActionId);
        Assert.Equal(16, profile.Bindings[8].Type);
        Assert.Equal(0, profile.Bindings[8].Code1);
        Assert.Equal(4, profile.Bindings[8].Code2);
        Assert.Equal("mouse.dpiCycle", profile.Bindings[5].ActionId);
        Assert.Equal("复制", Assert.Single(profile.Macros).Title);
        Assert.Equal(2, profile.Config.DpiIndex);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task ApplyWritesToTheDeviceVerifiesAndThenCommitsTheLocalProfile()
    {
        var root = TempRoot();
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        var service = await Tsg809Service.CreateAsync(root, fake, TsgTestOptions.Session());
        var target = service.GetProfile();
        target.Name = "目标配置";
        target.Config.DpiIndex = 4;
        target.Config.LightMode = 2;
        target.Config.DpiLevels = [400, 800, 1600, 3200, 6400, 12000];
        target.Bindings[5] = TsgTestHelpers.KeyboardABinding(5);
        target.Macros = [TsgTestHelpers.Macro("macro-1", "复制", TsgTestHelpers.KeyboardStep("s1", 4, true, 0))];

        var result = await service.ApplyProfileAsync(target);

        Assert.True(result.Verified);
        Assert.Contains("设备不支持宏回读", result.Message);
        Assert.Equal(6, result.CommandCount);
        Assert.Equal(4, fake.DeviceConfig.DpiIndex);
        Assert.Equal(2, fake.DeviceConfig.LightMode);
        Assert.Equal("key.a", fake.DeviceBindings[5].ActionId);
        Assert.Equal(1, fake.MacroCommitCount);

        var committed = service.GetProfile();
        Assert.Equal("目标配置", committed.Name);
        Assert.Equal(4, committed.Config.DpiIndex);
        Assert.Equal(2, committed.Config.LightMode);
        Assert.Equal("key.a", committed.Bindings[5].ActionId);
        Assert.Equal("复制", Assert.Single(committed.Macros).Title);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task ApplyRollsBackTheDeviceAndKeepsTheLocalProfileWhenReadbackFails()
    {
        var root = TempRoot();
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        fake.BreakBindingsWriteBackOnce = true;
        var service = await Tsg809Service.CreateAsync(root, fake, TsgTestOptions.Session());
        var before = service.GetProfile();
        var target = service.GetProfile();
        target.Name = "目标配置";
        target.Config.DpiIndex = 4;
        target.Bindings[5] = TsgTestHelpers.KeyboardABinding(5);

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => service.ApplyProfileAsync(target));

        Assert.Equal("apply-rolled-back", error.Code);
        Assert.Contains("按键写入后读回不一致", error.Message);
        var local = service.GetProfile();
        Assert.Equal(before.Name, local.Name);
        Assert.Equal(2, local.Config.DpiIndex);
        Assert.Equal("mouse.dpiCycle", local.Bindings[5].ActionId);
        Assert.Equal(2, fake.DeviceConfig.DpiIndex);
        Assert.Equal("mouse.dpiCycle", fake.DeviceBindings[5].ActionId);
        Assert.Equal(0, fake.MacroDataWriteCount);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task ApplyReportsPartialAndKeepsTheLocalProfileWhenReadbackNeverMatches()
    {
        var root = TempRoot();
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        fake.BreakConfigWriteBackAlways = true;
        var service = await Tsg809Service.CreateAsync(root, fake, TsgTestOptions.Session());
        var target = service.GetProfile();
        target.Name = "目标配置";
        target.Config.DpiIndex = 4;

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => service.ApplyProfileAsync(target));

        Assert.Equal("apply-partial", error.Code);
        Assert.Contains("恢复配置与按键基线也失败", error.Message);
        var local = service.GetProfile();
        Assert.Equal("TSG809 默认配置", local.Name);
        Assert.Equal(2, local.Config.DpiIndex);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }

    [Fact]
    public async Task ApplyAndRestoreRefuseUnknownModelDevicesBeforeOpeningThem()
    {
        var root = TempRoot();
        var fake = new FakeTsg809Device(product: "TSG809", serialNumber: "SN-U");
        var service = await Tsg809Service.CreateAsync(root, fake, TsgTestOptions.Session());
        var target = service.GetProfile();

        var applyError = await Assert.ThrowsAsync<Tsg809Exception>(() => service.ApplyProfileAsync(target));
        Assert.Contains("TSG809 型号未知，仅允许读取，已拒绝写入", applyError.Message);
        var restoreError = await Assert.ThrowsAsync<Tsg809Exception>(() => service.RestoreBaselineAsync(target));
        Assert.Contains("TSG809 型号未知，仅允许读取，已拒绝写入", restoreError.Message);
        Assert.Equal(0, fake.OpenCount);
        Assert.Equal(0, fake.CommandWriteCount);
    }

    [Fact]
    public async Task ApplyRejectsDpiAboveThe3311LimitAndLeavesTheDeviceUntouched()
    {
        var root = TempRoot();
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        var service = await Tsg809Service.CreateAsync(root, fake, TsgTestOptions.Session());
        var target = service.GetProfile();
        target.Config.DpiLevels = [400, 800, 1600, 3200, 6400, 26000];

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => service.ApplyProfileAsync(target));

        Assert.Contains("第 6 档 DPI 超过 3311 模型上限 24000", error.Message);
        Assert.Equal(0, fake.ConfigWriteCount);
        Assert.Equal(0, fake.BindingsWriteCount);
        Assert.Equal(0, fake.MacroDataWriteCount);
        Assert.Equal(0, fake.MacroCommitCount);
        Assert.Equal("TSG809 默认配置", service.GetProfile().Name);
    }

    [Fact]
    public async Task WorksGracefullyWithoutAnyDevice()
    {
        var root = TempRoot();
        var fake = new FakeTsg809Device();
        fake.ClearDevices();
        var service = await Tsg809Service.CreateAsync(root, fake, TsgTestOptions.Session());

        Assert.Empty(await service.EnumerateAsync());
        var status = await service.RefreshDeviceAsync();
        Assert.False(status.Connected);
        Assert.Null(status.Firmware);
        Assert.Null(status.Battery);
        Assert.Equal(Tsg809Model.Unknown, status.Model);

        var readError = await Assert.ThrowsAsync<Tsg809Exception>(() => service.ReadDeviceProfileAsync());
        Assert.Contains("未找到 TSG809 鼠标", readError.Message);
        var applyError = await Assert.ThrowsAsync<Tsg809Exception>(() => service.ApplyProfileAsync(service.GetProfile()));
        Assert.Contains("未找到 TSG809 鼠标", applyError.Message);

        await service.CloseAsync();
        Assert.Equal(0, fake.OpenCount);
    }

    [Fact]
    public async Task ReportsALocalSaveFailureAfterTheDeviceWasWrittenAndVerified()
    {
        var root = TempRoot();
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        var service = await Tsg809Service.CreateAsync(root, fake, TsgTestOptions.Session());
        var before = service.GetProfile();
        // 用同名目录占住配置文件路径，让提交本地配置时写盘失败。
        var profilePath = Path.Combine(root, "tsg809.json");
        File.Delete(profilePath);
        Directory.CreateDirectory(profilePath);
        var target = service.GetProfile();
        target.Name = "目标配置";
        target.Config.DpiIndex = 4;

        var error = await Assert.ThrowsAsync<Tsg809Exception>(() => service.ApplyProfileAsync(target));

        Assert.Contains("本地配置保存失败", error.Message);
        Assert.Equal(before.Name, service.GetProfile().Name);
        Assert.Equal(2, service.GetProfile().Config.DpiIndex);
        Assert.Equal(4, fake.DeviceConfig.DpiIndex);
    }

    [Fact]
    public async Task RefreshDeviceReportsStatusAndRestoreBaselineRewritesTheDevice()
    {
        var root = TempRoot();
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        var service = await Tsg809Service.CreateAsync(root, fake, TsgTestOptions.Session());

        var status = await service.RefreshDeviceAsync();

        Assert.True(status.Connected);
        Assert.Equal("SN-1", status.Id);
        Assert.Equal(Tsg809Model.M3311, status.Model);
        Assert.Equal("1.5.0", status.Firmware);
        Assert.Equal(87, status.Battery);
        Assert.True(status.Charging);
        Assert.Equal(64, status.RawConfig.Count);

        var baseline = service.GetProfile();
        baseline.Name = "设备基线";
        baseline.Config.DpiIndex = 3;
        baseline.Config.LightMode = 4;
        baseline.Macros = [TsgTestHelpers.Macro("macro-1", "粘贴", TsgTestHelpers.KeyboardStep("s1", 4, true, 0))];

        var restored = await service.RestoreBaselineAsync(baseline, "SN-1");

        Assert.True(restored.Verified);
        Assert.Contains("宏已按本地保存数据重新发送", restored.Message);
        Assert.Equal(6, restored.CommandCount);
        Assert.Equal(3, fake.DeviceConfig.DpiIndex);
        Assert.Equal(4, fake.DeviceConfig.LightMode);
        Assert.Equal(1, fake.MacroCommitCount);
        Assert.Equal(fake.OpenCount, fake.DisposeCount);
    }
}
