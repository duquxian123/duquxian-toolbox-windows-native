using System.Text.RegularExpressions;
using DuquxianToolbox.Core.Hid;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>TSG809 HID 设备匹配与型号识别（移植自 main/hardware.ts）。</summary>
public static class TsgHardware
{
    public const ushort VendorUsagePage = 0xff01;
    public const ushort VendorUsage = 0x10;

    public static readonly IReadOnlySet<ushort> SupportedVendors = new HashSet<ushort>
    {
        0xa8a4,
        0xa8a5,
        0x3837,
    };

    public static bool IsSupportedVendorInterface(HidDeviceInfo device)
        => SupportedVendors.Contains(device.VendorId)
           && device.UsagePage == VendorUsagePage
           && device.Usage == VendorUsage;

    public static Tsg809Model ModelFromProductName(string? productName)
    {
        var lowered = (productName ?? "").ToLowerInvariant();
        var normalized = Regex.Replace(lowered, "[_-]+", " ");
        normalized = Regex.Replace(normalized, @"\s+", " ").Trim();
        if (normalized.Contains("tsg809 receiver", StringComparison.Ordinal))
        {
            return Tsg809Model.M3395;
        }

        if (normalized.Contains("usb receiver", StringComparison.Ordinal)
            || normalized.Contains("usb mouse", StringComparison.Ordinal))
        {
            return Tsg809Model.M3311;
        }

        return Tsg809Model.Unknown;
    }

    public static string DeviceIdFromHid(HidDeviceInfo device)
    {
        var serial = device.SerialNumber?.Trim();
        return !string.IsNullOrEmpty(serial) ? serial : device.Path ?? "";
    }

    public static MouseDeviceCandidate? CandidateFromHid(HidDeviceInfo device)
    {
        if (!IsSupportedVendorInterface(device) || device.Path is null)
        {
            return null;
        }

        return new MouseDeviceCandidate
        {
            Id = DeviceIdFromHid(device),
            Product = string.IsNullOrEmpty(device.Product) ? "TSG809" : device.Product,
            Manufacturer = string.IsNullOrEmpty(device.Manufacturer) ? "YJX" : device.Manufacturer,
            SerialNumber = string.IsNullOrEmpty(device.SerialNumber) ? null : device.SerialNumber,
            VendorId = device.VendorId,
            ProductId = device.ProductId,
            Model = ModelFromProductName(device.Product),
        };
    }

    public static List<MouseDeviceCandidate> CandidatesFromHid(IEnumerable<HidDeviceInfo> devices)
    {
        var result = new List<MouseDeviceCandidate>();
        foreach (var device in devices)
        {
            var candidate = CandidateFromHid(device);
            if (candidate is not null)
            {
                result.Add(candidate);
            }
        }

        return result;
    }

    public static MouseDeviceStatus CreateDisconnectedStatus(long readAt) => new()
    {
        Connected = false,
        Id = null,
        Product = "",
        Manufacturer = "",
        SerialNumber = null,
        Model = Tsg809Model.Unknown,
        Battery = null,
        Charging = null,
        Firmware = null,
        RawConfig = [],
        RawBindings = [],
        RawMacros = [],
        ReadAt = readAt,
    };

    public static MouseDeviceStatus CreateDisconnectedStatus()
        => CreateDisconnectedStatus(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
}
