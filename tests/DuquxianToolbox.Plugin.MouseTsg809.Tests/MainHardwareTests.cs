using DuquxianToolbox.Core.Hid;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>移植自 tests/main-hardware.test.ts。</summary>
public class MainHardwareTests
{
    private static HidDeviceInfo Device(
        string path = @"\\?\hid#vid_a8a5&pid_2255&mi_02",
        ushort vendorId = 0xa8a5,
        ushort productId = 0x2255,
        ushort usagePage = TsgHardware.VendorUsagePage,
        ushort usage = TsgHardware.VendorUsage,
        string? product = "TSG809 Receiver",
        string? manufacturer = "YJX",
        string? serialNumber = "TSG-SERIAL")
        => new(path, vendorId, productId, usagePage, usage, product, manufacturer, serialNumber);

    [Fact]
    public void AcceptsAllOfficialVendorsOn0xFF0116WithoutFixingPid()
    {
        Assert.True(TsgHardware.IsSupportedVendorInterface(Device()));
        Assert.True(TsgHardware.IsSupportedVendorInterface(Device(vendorId: 0xa8a4, productId: 0x3837)));
        Assert.True(TsgHardware.IsSupportedVendorInterface(Device(vendorId: 0x3837, productId: 0x0001)));
        Assert.True(TsgHardware.IsSupportedVendorInterface(Device(vendorId: 0xa8a5, productId: 0x0001)));
        Assert.False(TsgHardware.IsSupportedVendorInterface(Device(usagePage: 0x0001)));
        Assert.False(TsgHardware.IsSupportedVendorInterface(Device(usage: 0x02)));
    }

    [Fact]
    public void MapsOnlyKnownReceiverNamesToWritableModels()
    {
        Assert.Equal("3395", TsgHardware.ModelFromProductName("TSG809 Receiver").ToModelString());
        Assert.Equal("3311", TsgHardware.ModelFromProductName("USB Receiver").ToModelString());
        Assert.Equal("3311", TsgHardware.ModelFromProductName("USB Mouse").ToModelString());
        Assert.Equal("3311", TsgHardware.ModelFromProductName("USB_Receiver").ToModelString());
        Assert.Equal("unknown", TsgHardware.ModelFromProductName("TSG809").ToModelString());
        Assert.Equal("unknown", TsgHardware.ModelFromProductName("").ToModelString());
    }

    [Fact]
    public void AllowsUnknownModelNamesToConnectButKeepsThemUnclassified()
    {
        var candidate = TsgHardware.CandidateFromHid(Device(product: "TSG809", serialNumber: ""));
        Assert.NotNull(candidate);
        Assert.Equal(@"\\?\hid#vid_a8a5&pid_2255&mi_02", candidate!.Id);
        Assert.Equal("TSG809", candidate.Product);
        Assert.Equal(Tsg809Model.Unknown, candidate.Model);
        Assert.Null(candidate.SerialNumber);
    }

    [Fact]
    public void DropsNonWhitelistedDevicesAndOtherHidCollections()
    {
        var candidates = TsgHardware.CandidatesFromHid(
        [
            Device(),
            Device(usagePage: 0x0001, usage: 0x02),
            Device(vendorId: 0x1234),
        ]);
        Assert.Single(candidates);
    }
}
