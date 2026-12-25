namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>写入过程中可打开的一个设备句柄；测试用假实现替换。</summary>
public interface IApplyDevice
{
    Task DrainAsync();

    Task ExecuteAsync(DeviceCommand command, Action markWriteAttempted);

    Task CloseAsync();
}

/// <summary>打开设备的驱动抽象（真实实现走 HID 会话，测试可用假驱动验证回滚流程）。</summary>
public interface IApplyDriver
{
    Task<IApplyDevice> OpenAsync(string id);
}

/// <summary>带错误码的写入异常：apply-rolled-back（已回滚）、apply-partial（部分写入且回滚失败）。</summary>
public sealed class ApplyException : Exception
{
    public ApplyException(string message, string code) : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>把档案写入设备并在失败时回滚（移植自 main/apply-executor.ts）。</summary>
public static class ApplyExecutor
{
    public static async Task<ApplyResult> ApplyProfileWithRollbackAsync(
        IApplyDriver driver,
        string id,
        MouseProfile profile,
        MouseProfile? rollbackProfile = null)
    {
        bool writeAttempted = false;

        async Task<ApplyResult> RunAsync(MouseProfile target)
        {
            var device = await driver.OpenAsync(id).ConfigureAwait(false);
            try
            {
                await device.DrainAsync().ConfigureAwait(false);
                var plan = Jzm7Protocol.BuildApplyPlan(target);
                foreach (var command in plan)
                {
                    await device.ExecuteAsync(command, () => { writeAttempted = true; }).ConfigureAwait(false);
                }

                return new ApplyResult
                {
                    Message = $"{target.Name} 已写入并确认",
                    CommandCount = plan.Count,
                };
            }
            catch
            {
                try
                {
                    await device.CloseAsync().ConfigureAwait(false);
                }
                catch
                {
                    // 关闭失败不覆盖原始错误
                }

                throw;
            }
        }

        try
        {
            return await RunAsync(profile).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            if (!writeAttempted || rollbackProfile == null)
            {
                throw;
            }

            try
            {
                await RunAsync(rollbackProfile).ConfigureAwait(false);
            }
            catch (Exception rollbackError)
            {
                throw new ApplyException(
                    $"写入失败，恢复原配置也失败：{ErrorText.Of(error)}；{ErrorText.Of(rollbackError)}。部分参数可能已写入，请点击取消修改后重新应用",
                    "apply-partial");
            }

            throw new ApplyException(
                $"写入失败，已恢复原配置：{ErrorText.Of(error)}",
                "apply-rolled-back");
        }
    }

    public static Task<ApplyResult> ApplyProfileOnceAsync(IApplyDriver driver, string id, MouseProfile profile)
        => ApplyProfileWithRollbackAsync(driver, id, profile, null);
}
