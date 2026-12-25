using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>硬件写入已通过读回确认，但本地 JSON 提交失败（移植自 main/commit-policy.ts）。</summary>
public sealed class LocalCommitError : Exception
{
    public Exception? Cause { get; }

    public LocalCommitError(Exception cause)
        : base("本地配置提交失败", cause)
    {
        Cause = cause;
    }
}

public static class TsgCommitPolicy
{
    /// <summary>只有设备写入通过读回确认后才提交本地配置。</summary>
    public static async Task<ApplyResult> ApplyVerifiedThenCommitAsync(Func<Task<ApplyResult>> apply, Func<Task> commit)
    {
        var result = await apply();
        if (!result.Verified)
        {
            throw new Tsg809Exception("设备未确认写入结果，不能视为成功");
        }

        try
        {
            await commit();
        }
        catch (Exception error)
        {
            throw new LocalCommitError(error);
        }

        return result;
    }
}
