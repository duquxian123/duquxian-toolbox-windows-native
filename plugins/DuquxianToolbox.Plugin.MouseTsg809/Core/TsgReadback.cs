namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

public sealed class ReadbackTiming
{
    public int SettleMs { get; init; } = 300;
    public int PollMs { get; init; } = 120;
    public int TimeoutMs { get; init; } = 2000;
    public Func<int, Task>? Sleep { get; init; }
    public Func<long>? Now { get; init; }
}

public sealed record ReadbackResult<T>(T Value, bool Matched, int Attempts);

/// <summary>写入后读回轮询（移植自 main/readback.ts）。</summary>
public static class TsgReadback
{
    public static async Task<ReadbackResult<T>> WaitForReadbackAsync<T>(
        Func<Task<T>> read,
        Func<T, bool> matches,
        ReadbackTiming? timing = null)
    {
        timing ??= new ReadbackTiming();
        var sleep = timing.Sleep ?? (ms => Task.Delay(ms));
        var now = timing.Now ?? (() => Environment.TickCount64);

        if (timing.SettleMs > 0)
        {
            await sleep(timing.SettleMs);
        }

        var deadline = now() + timing.TimeoutMs;
        var attempts = 0;
        var value = await read();
        attempts += 1;
        while (!matches(value))
        {
            var remaining = deadline - now();
            if (remaining <= 0)
            {
                break;
            }

            await sleep((int)Math.Min(timing.PollMs, remaining));
            value = await read();
            attempts += 1;
        }

        return new ReadbackResult<T>(value, matches(value), attempts);
    }
}
