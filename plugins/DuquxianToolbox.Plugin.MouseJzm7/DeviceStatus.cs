namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>未连接时的默认设备状态（移植自 shared/device-status.ts）。</summary>
public static class DeviceStatus
{
    public static MouseDeviceStatus CreateDisconnected(long? readAt = null) => new()
    {
        Connected = false,
        Id = null,
        Product = "JZ M7 Receiver",
        Manufacturer = "ITON Corp.",
        SerialNumber = null,
        Battery = null,
        WorkMode = null,
        DpiIndex = null,
        Firmware = null,
        Raw = Array.Empty<byte>(),
        ReadAt = readAt ?? Jzm7Json.NowMs(),
    };
}
