using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DuquxianToolbox.Core.Hid;

/// <summary>一个 HID 设备接口的只读描述（来自 SetupAPI 枚举）。</summary>
public sealed record HidDeviceInfo(
    string Path,
    ushort VendorId,
    ushort ProductId,
    ushort UsagePage,
    ushort Usage,
    string? Product,
    string? Manufacturer,
    string? SerialNumber);

/// <summary>
/// 极简 Windows HID 封装：枚举设备接口、打开设备、带超时的输入/输出报告读写。
/// 供需要厂商 HID 通道的插件使用；不依赖任何第三方库，也不做任何设备协议解析。
/// </summary>
public sealed class HidDevice : IDisposable
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const int ERROR_IO_PENDING = 997;
    private const uint WAIT_OBJECT_0 = 0x00000000;
    private const uint WAIT_TIMEOUT = 0x00000102;
    private const uint INFINITE = 0xFFFFFFFF;

    private static readonly Guid GUID_DEVINTERFACE_HID =
        new("4D1E55B2-F16F-11CF-88CB-001111000030");

    private SafeFileHandle _handle;
    private readonly int _inputReportLength;
    private readonly int _outputReportLength;
    private bool _disposed;

    /// <summary>该设备的 HID 描述。</summary>
    public HidDeviceInfo Info { get; }

    private HidDevice(SafeFileHandle handle, HidDeviceInfo info, int inputReportLength, int outputReportLength)
    {
        _handle = handle;
        Info = info;
        _inputReportLength = inputReportLength;
        _outputReportLength = outputReportLength;
    }

    /// <summary>
    /// 枚举当前系统上全部可访问的 HID 设备接口。设备顺序与系统枚举顺序一致。
    /// 打不开（被独占等）的接口会被跳过，不会抛异常。
    /// </summary>
    public static IReadOnlyList<HidDeviceInfo> Enumerate()
    {
        var result = new List<HidDeviceInfo>();
        var hidGuid = GUID_DEVINTERFACE_HID;
        IntPtr set = SetupDiGetClassDevsW(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == IntPtr.Zero || set == new IntPtr(-1))
        {
            return result;
        }

        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref data); index++)
            {
                string? path = GetInterfacePath(set, ref data);
                if (path is null)
                {
                    continue;
                }

                var info = TryDescribeInterface(path);
                if (info is not null)
                {
                    result.Add(info);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }

        return result;
    }

    /// <summary>按设备接口路径打开 HID 设备。失败时抛出带系统错误信息的 IOException。</summary>
    public static HidDevice Open(string devicePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        SafeFileHandle handle = CreateFileW(
            devicePath,
            GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_OVERLAPPED,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException($"无法打开 HID 设备（{new Win32Exception(error).Message}，错误 {error}）");
        }

        var (info, inputLength, outputLength) = DescribeOpenedHandle(handle, devicePath);
        return new HidDevice(handle, info, inputLength, outputLength);
    }

    /// <summary>
    /// 写入一个输出报告。缓冲区第 0 字节为报告 ID（与 node-hid 的 write 语义一致）。
    /// </summary>
    public void Write(byte[] report, int timeoutMs = 2000)
    {
        ArgumentNullException.ThrowIfNull(report);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (report.Length == 0)
        {
            throw new ArgumentException("报告不能为空", nameof(report));
        }

        int length = report.Length;
        if (_outputReportLength > 0 && length > _outputReportLength)
        {
            throw new ArgumentException($"报告长度 {length} 超过设备输出报告长度 {_outputReportLength}", nameof(report));
        }

        int written = WriteOverlapped(report, timeoutMs);
        if (written != length)
        {
            throw new IOException($"HID 写入长度不匹配：期望 {length}，实际 {written}");
        }
    }

    /// <summary>
    /// 读取一个输入报告（包含报告 ID 字节，与 node-hid 的 read 语义一致）。
    /// 在 timeoutMs 毫秒内没有数据时返回 null；timeoutMs 为 0 时表示只做一次非阻塞检查。
    /// </summary>
    public byte[]? Read(int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (timeoutMs < 0)
        {
            timeoutMs = 0;
        }

        int bufferLength = Math.Max(_inputReportLength, 65);
        byte[] buffer = new byte[bufferLength];
        int bytesRead = ReadOverlapped(buffer, timeoutMs);
        if (bytesRead <= 0)
        {
            return null;
        }

        if (bytesRead == buffer.Length)
        {
            return buffer;
        }

        byte[] exact = new byte[bytesRead];
        Buffer.BlockCopy(buffer, 0, exact, 0, bytesRead);
        return exact;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _handle.Dispose();
    }

    private int ReadOverlapped(byte[] buffer, int timeoutMs)
    {
        IntPtr evt = CreateEventW(IntPtr.Zero, true, false, null);
        if (evt == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var overlapped = new NativeOverlapped { EventHandle = evt };
            bool ok = ReadFile(_handle, buffer, buffer.Length, out int bytesRead, ref overlapped);
            if (ok)
            {
                return bytesRead;
            }

            int error = Marshal.GetLastWin32Error();
            if (error != ERROR_IO_PENDING)
            {
                throw new IOException($"HID 读取失败：{new Win32Exception(error).Message}（错误 {error}）");
            }

            uint wait = WaitForSingleObject(evt, (uint)timeoutMs);
            if (wait == WAIT_TIMEOUT)
            {
                CancelIoEx(_handle, ref overlapped);
                // 等待取消完成，确保这次重叠 I/O 真正结束，缓冲区可以安全释放
                GetOverlappedResult(_handle, ref overlapped, out _, true);
                return 0;
            }

            if (wait != WAIT_OBJECT_0)
            {
                int waitError = Marshal.GetLastWin32Error();
                CancelIoEx(_handle, ref overlapped);
                GetOverlappedResult(_handle, ref overlapped, out _, true);
                throw new IOException($"HID 读取等待失败：{new Win32Exception(waitError).Message}（错误 {waitError}）");
            }

            if (!GetOverlappedResult(_handle, ref overlapped, out int transferred, false))
            {
                int resultError = Marshal.GetLastWin32Error();
                throw new IOException($"HID 读取失败：{new Win32Exception(resultError).Message}（错误 {resultError}）");
            }

            return transferred;
        }
        finally
        {
            CloseHandle(evt);
        }
    }

    private int WriteOverlapped(byte[] report, int timeoutMs)
    {
        IntPtr evt = CreateEventW(IntPtr.Zero, true, false, null);
        if (evt == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var overlapped = new NativeOverlapped { EventHandle = evt };
            bool ok = WriteFile(_handle, report, report.Length, out int written, ref overlapped);
            if (ok)
            {
                return written;
            }

            int error = Marshal.GetLastWin32Error();
            if (error != ERROR_IO_PENDING)
            {
                throw new IOException($"HID 写入失败：{new Win32Exception(error).Message}（错误 {error}）");
            }

            uint wait = WaitForSingleObject(evt, (uint)Math.Max(0, timeoutMs));
            if (wait == WAIT_TIMEOUT)
            {
                CancelIoEx(_handle, ref overlapped);
                GetOverlappedResult(_handle, ref overlapped, out _, true);
                throw new TimeoutException("HID 写入超时");
            }

            if (!GetOverlappedResult(_handle, ref overlapped, out written, false))
            {
                int resultError = Marshal.GetLastWin32Error();
                throw new IOException($"HID 写入失败：{new Win32Exception(resultError).Message}（错误 {resultError}）");
            }

            return written;
        }
        finally
        {
            CloseHandle(evt);
        }
    }

    private static string? GetInterfacePath(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data)
    {
        SetupDiGetDeviceInterfaceDetailW(set, ref data, IntPtr.Zero, 0, out int required, IntPtr.Zero);
        if (required <= 0)
        {
            return null;
        }

        IntPtr buffer = Marshal.AllocHGlobal(required);
        try
        {
            // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize：x64 为 8，x86 为 6
            Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, buffer, required, out _, IntPtr.Zero))
            {
                return null;
            }

            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static HidDeviceInfo? TryDescribeInterface(string path)
    {
        SafeFileHandle handle = CreateFileW(
            path,
            0,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            0,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        try
        {
            return Describe(handle, path).Info;
        }
        catch (IOException)
        {
            return null;
        }
        finally
        {
            handle.Dispose();
        }
    }

    private static (HidDeviceInfo Info, int InputLength, int OutputLength) DescribeOpenedHandle(
        SafeFileHandle handle,
        string path)
    {
        try
        {
            return Describe(handle, path);
        }
        catch (IOException)
        {
            return (new HidDeviceInfo(path, 0, 0, 0, 0, null, null, null), 65, 65);
        }
    }

    private static (HidDeviceInfo Info, int InputLength, int OutputLength) Describe(SafeFileHandle handle, string path)
    {
        var attributes = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
        if (!HidD_GetAttributes(handle, ref attributes))
        {
            int error = Marshal.GetLastWin32Error();
            throw new IOException($"HidD_GetAttributes 失败（错误 {error}）");
        }

        ushort usagePage = 0;
        ushort usage = 0;
        int inputLength = 0;
        int outputLength = 0;
        if (HidD_GetPreparsedData(handle, out IntPtr preparsed))
        {
            try
            {
                var caps = new HIDP_CAPS();
                if (HidP_GetCaps(preparsed, ref caps) == 0x00110000 /* HIDP_STATUS_SUCCESS */)
                {
                    usagePage = caps.UsagePage;
                    usage = caps.Usage;
                    inputLength = caps.InputReportByteLength;
                    outputLength = caps.OutputReportByteLength;
                }
            }
            finally
            {
                HidD_FreePreparsedData(preparsed);
            }
        }

        string? product = ReadString(handle, HidD_GetProductString);
        string? manufacturer = ReadString(handle, HidD_GetManufacturerString);
        string? serial = ReadString(handle, HidD_GetSerialNumberString);

        var info = new HidDeviceInfo(
            path,
            attributes.VendorID,
            attributes.ProductID,
            usagePage,
            usage,
            product,
            manufacturer,
            serial);
        return (info, inputLength, outputLength);
    }

    private delegate bool StringGetter(SafeFileHandle handle, byte[] buffer, uint bufferLength);

    private static string? ReadString(SafeFileHandle handle, StringGetter getter)
    {
        byte[] buffer = new byte[512];
        if (!getter(handle, buffer, (uint)buffer.Length))
        {
            return null;
        }

        int chars = 0;
        while (chars * 2 + 1 < buffer.Length && (buffer[chars * 2] != 0 || buffer[chars * 2 + 1] != 0))
        {
            chars++;
        }

        if (chars == 0)
        {
            return null;
        }

        string text = Encoding.Unicode.GetString(buffer, 0, chars * 2).Trim();
        return text.Length == 0 ? null : text;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;

        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        int deviceInterfaceDetailDataSize,
        out int requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle device, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, ref HIDP_CAPS capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetProductString(SafeFileHandle device, byte[] buffer, uint bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetManufacturerString(SafeFileHandle device, byte[] buffer, uint bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetSerialNumberString(SafeFileHandle device, byte[] buffer, uint bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(
        SafeFileHandle handle,
        byte[] buffer,
        int numberOfBytesToRead,
        out int numberOfBytesRead,
        ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(
        SafeFileHandle handle,
        byte[] buffer,
        int numberOfBytesToWrite,
        out int numberOfBytesWritten,
        ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(
        SafeFileHandle handle,
        ref NativeOverlapped overlapped,
        out int numberOfBytesTransferred,
        bool wait);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle handle, ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEventW(
        IntPtr securityAttributes,
        bool manualReset,
        bool initialState,
        string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
