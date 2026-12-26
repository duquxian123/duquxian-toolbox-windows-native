using System.Windows;
using DuquxianToolbox.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;
using DuquxianToolbox.Plugin.MouseTsg809.Views;

namespace DuquxianToolbox.Plugin.MouseTsg809;

/// <summary>TSG809 鼠标驱动（Electron 插件 mouse_TSG809 的 WPF 移植版）。</summary>
public sealed class MouseTsg809Module : IToolModule, IToolBackgroundProbe
{
    /// <summary>后台只读采样间隔。</summary>
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(60);

    private const int ProbeHeartbeatEvery = 10;
    private const int ProbeErrorLogEvery = 10;

    public string Id => "mouse-tsg809";

    public string Title => "TSG809鼠标驱动";

    public string Glyph => "\uE962";

    public int Order => 10;

    public FrameworkElement CreateView(IToolContext context) => new Tsg809View(context);

    /// <summary>
    /// 后台只读状态采样：启动立即采一次，之后每 60 秒调用一次 RefreshDeviceAsync()。
    /// 首次成功、状态变化时写 Info；状态无变化时每 10 次采样写一条心跳；相同错误连续出现时限流（首次与每 10 次）。
    /// 不调用任何写入接口，不修改设备或用户配置；退出时只关闭本次采样持有的 HID 会话。
    /// </summary>
    public async Task RunAsync(IToolContext context, CancellationToken cancellationToken)
    {
        var log = context.Log;
        Tsg809Service? service = null;
        try
        {
            service = await Tsg809Service.CreateAsync(
                context.DataDirectory,
                log: (message, error) =>
                {
                    // 只转发错误：RefreshDeviceAsync 每次成功都会写一条“设备状态已刷新”的普通信息，
                    // 后台采样自己按“启动 / 变化 / 心跳”降噪记录，避免每分钟重复刷屏。
                    if (error is not null)
                    {
                        log.Error(message, error);
                    }
                }).ConfigureAwait(false);

            ProbeStatusSnapshot? previous = null;
            var sampleCount = 0;
            var sameErrorCount = 0;
            string? lastErrorKey = null;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                sampleCount++;
                try
                {
                    var status = await service.RefreshDeviceAsync().ConfigureAwait(false);
                    var current = ProbeStatusSnapshot.FromStatus(status);
                    if (previous is null)
                    {
                        log.Info("TSG809 后台采样启动", BuildProbeData(status, current, sampleCount, previous: null));
                    }
                    else
                    {
                        var changedFields = current.Diff(previous);
                        if (changedFields.Count > 0)
                        {
                            var data = BuildProbeData(status, current, sampleCount, previous);
                            data["changedFields"] = changedFields;
                            log.Info("TSG809 后台状态变化", data);
                        }
                        else if (sampleCount % ProbeHeartbeatEvery == 0)
                        {
                            log.Info("TSG809 后台状态心跳", new
                            {
                                sampleCount,
                                connected = current.Connected,
                                deviceId = current.DeviceId,
                                model = current.Model,
                                battery = current.Battery,
                                charging = current.Charging,
                                firmware = current.Firmware,
                                rawSleepByte = current.RawSleepByte,
                                rawWakeByte = current.RawWakeByte,
                            });
                        }
                    }

                    previous = current;
                    lastErrorKey = null;
                    sameErrorCount = 0;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception error)
                {
                    var errorKey = $"{error.GetType().FullName}:{error.Message}";
                    if (!string.Equals(errorKey, lastErrorKey, StringComparison.Ordinal))
                    {
                        lastErrorKey = errorKey;
                        sameErrorCount = 0;
                    }

                    sameErrorCount++;
                    if (sameErrorCount == 1 || sameErrorCount % ProbeErrorLogEvery == 0)
                    {
                        log.Warn("TSG809 后台采样失败", new
                        {
                            sampleCount,
                            errorType = error.GetType().Name,
                            error = error.Message,
                            consecutiveCount = sameErrorCount,
                        }, error);
                    }
                }

                try
                {
                    await Task.Delay(ProbeInterval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 取消属于正常退出。
        }
        catch (Exception error)
        {
            // 后台任务不能把异常抛给主程序；初始化失败等只记录一条 Warn。
            log.Warn("TSG809 后台采样任务异常退出", error: error);
        }
        finally
        {
            if (service is not null)
            {
                try
                {
                    // 只关闭 HID 句柄，不调用 CloseAsync 里的 FlushAsync：采样服务只在启动时读过一次本地配置，
                    // 把它的旧内存状态写回磁盘会覆盖用户在界面里刚保存的最新配置。
                    await service.CloseSessionAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    log.Warn("TSG809 后台采样关闭会话失败", error: error);
                }
            }
        }
    }

    private static Dictionary<string, object?> BuildProbeData(
        MouseDeviceStatus status,
        ProbeStatusSnapshot snapshot,
        int sampleCount,
        ProbeStatusSnapshot? previous)
    {
        var data = new Dictionary<string, object?>
        {
            ["sampleCount"] = sampleCount,
            ["connected"] = snapshot.Connected,
            ["deviceId"] = snapshot.DeviceId,
            ["product"] = snapshot.Product,
            ["manufacturer"] = status.Manufacturer,
            ["model"] = snapshot.Model,
            ["battery"] = snapshot.Battery,
            ["charging"] = snapshot.Charging,
            ["firmware"] = snapshot.Firmware,
            ["rawSleepByte"] = snapshot.RawSleepByte,
            ["rawWakeByte"] = snapshot.RawWakeByte,
            ["rawConfigHex"] = snapshot.RawConfigHex,
            ["readAt"] = status.ReadAt,
        };
        if (previous is not null)
        {
            data["previousConnected"] = previous.Connected;
            data["previousModel"] = previous.Model;
            data["previousBattery"] = previous.Battery;
            data["previousCharging"] = previous.Charging;
            data["previousFirmware"] = previous.Firmware;
            data["previousRawSleepByte"] = previous.RawSleepByte;
            data["previousRawWakeByte"] = previous.RawWakeByte;
        }

        return data;
    }

    private sealed record ProbeStatusSnapshot(
        bool Connected,
        string DeviceId,
        string Product,
        string Model,
        int? Battery,
        bool? Charging,
        string? Firmware,
        int? RawSleepByte,
        int? RawWakeByte,
        string RawConfigHex)
    {
        public static ProbeStatusSnapshot FromStatus(MouseDeviceStatus status)
        {
            var raw = status.RawConfig;
            return new ProbeStatusSnapshot(
                status.Connected,
                status.Id ?? "",
                status.Product ?? "",
                status.Model.ToModelString(),
                status.Battery,
                status.Charging,
                status.Firmware,
                raw.Count > 52 ? raw[52] : (int?)null,
                raw.Count > 54 ? raw[54] : (int?)null,
                raw.Count > 0 ? Convert.ToHexString(raw.Select(value => (byte)value).ToArray()) : "");
        }

        public List<string> Diff(ProbeStatusSnapshot previous)
        {
            var changed = new List<string>();
            if (Connected != previous.Connected)
            {
                changed.Add("connected");
            }

            if (!string.Equals(DeviceId, previous.DeviceId, StringComparison.Ordinal))
            {
                changed.Add("deviceId");
            }

            if (!string.Equals(Product, previous.Product, StringComparison.Ordinal))
            {
                changed.Add("product");
            }

            if (!string.Equals(Model, previous.Model, StringComparison.Ordinal))
            {
                changed.Add("model");
            }

            if (Battery != previous.Battery)
            {
                changed.Add("battery");
            }

            if (Charging != previous.Charging)
            {
                changed.Add("charging");
            }

            if (!string.Equals(Firmware, previous.Firmware, StringComparison.Ordinal))
            {
                changed.Add("firmware");
            }

            if (RawSleepByte != previous.RawSleepByte)
            {
                changed.Add("rawSleepByte");
            }

            if (RawWakeByte != previous.RawWakeByte)
            {
                changed.Add("rawWakeByte");
            }

            if (!string.Equals(RawConfigHex, previous.RawConfigHex, StringComparison.Ordinal))
            {
                changed.Add("rawConfigHex");
            }

            return changed;
        }
    }
}
