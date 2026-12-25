using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

public interface IApplyDriver
{
    Task<MouseProfile> ReadDeviceProfileAsync();
    Task<int> WriteDeviceSettingsAsync(MouseProfile profile);
    Task<int> WriteMacrosAsync(MouseProfile profile);
}

public sealed record ApplyComparison(
    Func<MouseProfile, IReadOnlyList<string>> Validate,
    Func<MouseProfile, MouseProfile, bool> Equal);

/// <summary>带读回确认与失败回滚的设备写入流程（移植自 main/apply-executor.ts）。</summary>
public static class TsgApplyExecutor
{
    private static string ErrorMessage(Exception error) => error.Message;

    private static MouseProfile WithPreservedRawFlags(MouseProfile target, MouseProfile baseline)
    {
        var rawHighspeedFlags = target.Config.RawHighspeedFlags ?? baseline.Config.RawHighspeedFlags;
        var rawWakeupFlags = target.Config.RawWakeupFlags ?? baseline.Config.RawWakeupFlags;
        if (rawHighspeedFlags == target.Config.RawHighspeedFlags && rawWakeupFlags == target.Config.RawWakeupFlags)
        {
            return target;
        }

        var copy = target.Clone();
        copy.Config.RawHighspeedFlags = rawHighspeedFlags;
        copy.Config.RawWakeupFlags = rawWakeupFlags;
        return copy;
    }

    private static async Task<Exception> RollbackDeviceSettingsAsync(
        IApplyDriver driver,
        MouseProfile baseline,
        ApplyComparison comparison,
        Exception originalError,
        bool macrosMayBePartial)
    {
        try
        {
            await driver.WriteDeviceSettingsAsync(baseline);
            var restored = await driver.ReadDeviceProfileAsync();
            if (!comparison.Equal(baseline, restored))
            {
                throw new Tsg809Exception("恢复后读回内容与设备基线不一致");
            }
        }
        catch (Exception restoreError)
        {
            return new Tsg809Exception(
                $"写入失败，恢复配置与按键基线也失败：{ErrorMessage(originalError)}；{ErrorMessage(restoreError)}。部分设置可能已写入，请重新连接并应用完整配置",
                "apply-partial");
        }

        if (macrosMayBePartial)
        {
            return new Tsg809Exception(
                $"写入失败，已恢复配置与按键基线，但宏区可能只写入了一部分：{ErrorMessage(originalError)}。请重新应用完整配置",
                "apply-partial");
        }

        return new Tsg809Exception(
            $"写入失败，已恢复配置与按键基线（宏未改动）：{ErrorMessage(originalError)}",
            "apply-rolled-back");
    }

    public static async Task<ApplyResult> ExecuteVerifiedApplyAsync(
        IApplyDriver driver,
        MouseProfile target,
        ApplyComparison comparison,
        MouseProfile? knownBaseline = null)
    {
        var baseline = knownBaseline ?? await driver.ReadDeviceProfileAsync();
        var validationErrors = comparison.Validate(target);
        if (validationErrors.Count > 0)
        {
            throw new Tsg809Exception(string.Join("\n", validationErrors));
        }

        int settingsCommands;
        try
        {
            settingsCommands = await driver.WriteDeviceSettingsAsync(WithPreservedRawFlags(target, baseline));
        }
        catch (Exception error)
        {
            throw await RollbackDeviceSettingsAsync(driver, baseline, comparison, error, macrosMayBePartial: false);
        }

        int macroCommands;
        try
        {
            macroCommands = await driver.WriteMacrosAsync(target);
            var readback = await driver.ReadDeviceProfileAsync();
            if (!comparison.Equal(target, readback))
            {
                throw new Tsg809Exception("写入后读回内容与目标配置不一致");
            }
        }
        catch (Exception error)
        {
            throw await RollbackDeviceSettingsAsync(driver, baseline, comparison, error, macrosMayBePartial: true);
        }

        return new ApplyResult(
            $"{target.Name} 已写入并读回确认配置与按键；宏已发送（设备不支持宏回读）",
            settingsCommands + macroCommands,
            Verified: true);
    }

    public static async Task<ApplyResult> ExecuteVerifiedRestoreAsync(
        IApplyDriver driver,
        MouseProfile baseline,
        ApplyComparison comparison)
    {
        var commandCount = 0;
        try
        {
            commandCount += await driver.WriteDeviceSettingsAsync(baseline);
            var readback = await driver.ReadDeviceProfileAsync();
            if (!comparison.Equal(baseline, readback))
            {
                throw new Tsg809Exception("恢复后读回内容与设备基线不一致");
            }
        }
        catch (Exception error)
        {
            throw new Tsg809Exception($"恢复设备配置与按键基线失败：{ErrorMessage(error)}", "apply-partial");
        }

        try
        {
            commandCount += await driver.WriteMacrosAsync(baseline);
        }
        catch (Exception error)
        {
            throw new Tsg809Exception($"设备配置与按键已恢复，但宏基线恢复失败：{ErrorMessage(error)}", "apply-partial");
        }

        return new ApplyResult(
            "设备配置与按键已恢复并读回确认；宏已按本地保存数据重新发送（设备不支持宏回读）",
            commandCount,
            Verified: true);
    }
}
