using DuquxianToolbox.Core.Hid;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>已打开的厂商 HID 通道（抽象出接口以便用假设备测试）。Read/Write 为阻塞调用，调用方在 Task.Run 中执行。</summary>
public interface ITsg809HidHandle : IDisposable
{
    byte[]? Read(int timeoutMs);
    void Write(byte[] report, int timeoutMs);
}

/// <summary>HID 枚举与打开（默认实现使用 DuquxianToolbox.Core.Hid.HidDevice）。</summary>
public interface ITsg809DeviceBackend
{
    IReadOnlyList<HidDeviceInfo> Enumerate();
    ITsg809HidHandle Open(string path);
}

public sealed class HidDeviceHandle : ITsg809HidHandle
{
    private readonly HidDevice _device;

    public HidDeviceHandle(HidDevice device) => _device = device;

    public byte[]? Read(int timeoutMs) => _device.Read(timeoutMs);

    public void Write(byte[] report, int timeoutMs) => _device.Write(report, timeoutMs);

    public void Dispose() => _device.Dispose();
}

public sealed class HidDeviceBackend : ITsg809DeviceBackend
{
    public IReadOnlyList<HidDeviceInfo> Enumerate() => HidDevice.Enumerate();

    public ITsg809HidHandle Open(string path) => new HidDeviceHandle(HidDevice.Open(path));
}

public sealed class Tsg809SessionOptions
{
    /// <summary>读取命令等待设备响应的总时长（原版 READ_TIMEOUT_MS = 3000）。</summary>
    public int ReadTimeoutMs { get; init; } = 3000;

    /// <summary>写入命令等待应答帧的时长（原版 WRITE_RESPONSE_TIMEOUT_MS = 500）。</summary>
    public int WriteResponseTimeoutMs { get; init; } = 500;

    /// <summary>单次 Read 的阻塞时长（原版 exchange 中固定为 100ms）。</summary>
    public int PollReadTimeoutMs { get; init; } = 100;

    /// <summary>单次 Write 的阻塞超时（传给 HidDevice.Write）。</summary>
    public int WriteTimeoutMs { get; init; } = 2000;

    /// <summary>写命令前清空输入缓冲的最大帧数（原版 MAX_DRAIN_FRAMES = 64）。</summary>
    public int MaxDrainFrames { get; init; } = 64;

    /// <summary>写入后读回轮询参数（原版 settle 300 / poll 120 / timeout 2000）。</summary>
    public ReadbackTiming Readback { get; init; } = new();

    /// <summary>单调毫秒时钟；测试可注入假时钟。</summary>
    public Func<long> Now { get; init; } = () => Environment.TickCount64;
}

/// <summary>
/// TSG809 厂商 HID 会话：枚举、读取状态、读取/写入配置，以及带读回确认与回滚的写入流程。
/// 逐函数移植自 main/hid-session.ts；所有阻塞 HID 调用都放到线程池执行。
/// 与原版的差别：不再有 worker 进程 / worker 协议，原 client.ts 中“worker 崩溃后重新拉起并恢复基线”的分支在此不适用
/// （写入失败的回滚由 TsgApplyExecutor 就地完成）。
/// </summary>
public sealed class Tsg809HidSession : ITsg809SessionOperations
{
    private readonly ITsg809DeviceBackend _backend;
    private readonly Tsg809SessionOptions _options;
    private readonly object _handlesLock = new();
    private readonly HashSet<ITsg809HidHandle> _activeHandles = [];

    // 同一进程里可能同时有界面服务和后台采样服务访问同一个鼠标：全局串行化 HID 操作，
    // 避免两个句柄同时收发导致“读取电量超时”等互相干扰。测试里的假设备也会被串行化，不影响正确性。
    private static readonly SemaphoreSlim DeviceGate = new(1, 1);

    public Tsg809HidSession(ITsg809DeviceBackend? backend = null, Tsg809SessionOptions? options = null)
    {
        _backend = backend ?? new HidDeviceBackend();
        _options = options ?? new Tsg809SessionOptions();
    }

    // ------------------------------------------------------------------ 后台线程封装

    private Task<IReadOnlyList<HidDeviceInfo>> ListHidDevicesAsync()
        => Task.Run(() => _backend.Enumerate());

    private Task<ITsg809HidHandle> OpenHandleAsync(string path)
        => Task.Run(() => _backend.Open(path));

    private static Task<byte[]?> ReadAsync(ITsg809HidHandle handle, int timeoutMs)
        => Task.Run(() => handle.Read(timeoutMs));

    private Task WriteAsync(ITsg809HidHandle handle, byte[] report)
        => Task.Run(() => handle.Write(report, _options.WriteTimeoutMs));

    private Task CloseHandleAsync(ITsg809HidHandle handle)
    {
        lock (_handlesLock)
        {
            _activeHandles.Remove(handle);
        }

        return Task.Run(() =>
        {
            try
            {
                handle.Dispose();
            }
            catch
            {
                // 与原版 handle.close().catch(() => undefined) 一致：关闭失败不影响结果。
            }
        });
    }

    // ------------------------------------------------------------------ 设备解析与打开

    public async Task<List<MouseDeviceCandidate>> EnumerateAsync()
        => TsgHardware.CandidatesFromHid(await ListHidDevicesAsync().ConfigureAwait(false));

    private async Task<(HidDeviceInfo Raw, MouseDeviceCandidate Candidate)> ResolveDeviceAsync(string? id)
    {
        var rawDevices = await ListHidDevicesAsync().ConfigureAwait(false);
        var supported = new List<(HidDeviceInfo Raw, MouseDeviceCandidate Candidate)>();
        foreach (var raw in rawDevices)
        {
            var candidate = TsgHardware.CandidateFromHid(raw);
            if (candidate is not null)
            {
                supported.Add((raw, candidate));
            }
        }

        (HidDeviceInfo Raw, MouseDeviceCandidate Candidate)? found = null;
        if (!string.IsNullOrEmpty(id))
        {
            foreach (var entry in supported)
            {
                if (entry.Candidate.Id == id)
                {
                    found = entry;
                    break;
                }
            }
        }
        else if (supported.Count > 0)
        {
            found = supported[0];
        }

        if (found is not { } match)
        {
            throw new Tsg809Exception("未找到 TSG809 鼠标，请确认设备已连接");
        }

        if (!TsgHardware.IsSupportedVendorInterface(match.Raw) || match.Raw.Path is null)
        {
            throw new Tsg809Exception("TSG809 厂商 HID 通道不可用");
        }

        return match;
    }

    private async Task<T> WithDeviceAsync<T>(
        string? id,
        bool requireWritable,
        Func<MouseDeviceCandidate, ITsg809HidHandle, Task<T>> callback)
    {
        await DeviceGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var (raw, candidate) = await ResolveDeviceAsync(id).ConfigureAwait(false);
            if (requireWritable && candidate.Model == Tsg809Model.Unknown)
            {
                throw new Tsg809Exception("TSG809 型号未知，仅允许读取，已拒绝写入");
            }

            ITsg809HidHandle handle;
            try
            {
                handle = await OpenHandleAsync(raw.Path).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                throw new Tsg809Exception($"无法打开 TSG809 厂商通道。请先关闭原厂驱动后重试：{error.Message}", inner: error);
            }

            lock (_handlesLock)
            {
                _activeHandles.Add(handle);
            }

            try
            {
                return await callback(candidate, handle).ConfigureAwait(false);
            }
            finally
            {
                await CloseHandleAsync(handle).ConfigureAwait(false);
            }
        }
        finally
        {
            DeviceGate.Release();
        }
    }

    // ------------------------------------------------------------------ 底层收发

    private async Task DrainAsync(ITsg809HidHandle handle)
    {
        for (var index = 0; index < _options.MaxDrainFrames; index++)
        {
            var frame = await ReadAsync(handle, 0).ConfigureAwait(false);
            if (frame is null || frame.Length == 0)
            {
                return;
            }
        }
    }

    private async Task<(int[] Frame, T Value)> ExchangeAsync<T>(
        ITsg809HidHandle handle,
        EncodedCommand command,
        Func<int[], T?> parse,
        int? timeoutMs = null)
        where T : class
    {
        var now = _options.Now;
        await DrainAsync(handle).ConfigureAwait(false);
        await WriteAsync(handle, TsgResponse.EncodeReportBytes(command)).ConfigureAwait(false);
        var deadline = now() + (timeoutMs ?? _options.ReadTimeoutMs);
        Exception? lastParseError = null;
        while (now() < deadline)
        {
            var raw = await ReadAsync(handle, _options.PollReadTimeoutMs).ConfigureAwait(false);
            if (raw is null || raw.Length == 0)
            {
                await Task.Yield();
                continue;
            }

            var frame = TsgResponse.NormalizeResponseFrame(raw);
            if (frame.Length == 0 || frame[0] != TsgResponse.ResponseHead)
            {
                continue;
            }

            try
            {
                var value = parse(frame);
                if (value is not null)
                {
                    return (frame, value);
                }
            }
            catch (Exception error)
            {
                lastParseError = error;
            }
        }

        throw new Tsg809Exception(
            $"{command.Label}超时{(lastParseError is not null ? "：" + lastParseError.Message : "")}");
    }

    private async Task SendCommandAsync(
        ITsg809HidHandle handle,
        EncodedCommand command,
        int? waitForResponseMs = null,
        int? expectedCommandByte = null)
    {
        var now = _options.Now;
        await DrainAsync(handle).ConfigureAwait(false);
        await WriteAsync(handle, TsgResponse.EncodeReportBytes(command)).ConfigureAwait(false);
        var waitMs = waitForResponseMs ?? _options.WriteResponseTimeoutMs;
        if (waitMs <= 0)
        {
            return;
        }

        var deadline = now() + waitMs;
        while (now() < deadline)
        {
            var remaining = deadline - now();
            if (remaining <= 0)
            {
                break;
            }

            var raw = await ReadAsync(handle, (int)Math.Min(100, Math.Max(1, remaining))).ConfigureAwait(false);
            if (raw is null || raw.Length == 0)
            {
                continue;
            }

            var frame = TsgResponse.NormalizeResponseFrame(raw);
            if (frame.Length == 0 || frame[0] != TsgResponse.ResponseHead)
            {
                continue;
            }

            if (expectedCommandByte is null || TsgResponse.IsCommandResponse(frame, expectedCommandByte.Value))
            {
                return;
            }
        }
    }

    // ------------------------------------------------------------------ 读取

    private async Task<(string? Firmware, int[] Frame)> ReadVersionAsync(ITsg809HidHandle handle)
    {
        var result = await ExchangeAsync(handle, TsgProtocol.BuildVersionReadCommand(), frame => TsgProtocol.ParseVersionResponse(frame))
            .ConfigureAwait(false);
        return (result.Value, result.Frame);
    }

    private async Task<(int? Battery, bool? Charging, int[] Frame)> ReadBatteryAsync(ITsg809HidHandle handle)
    {
        var result = await ExchangeAsync(handle, TsgProtocol.BuildBatteryReadCommand(), frame => TsgProtocol.ParseBatteryResponse(frame))
            .ConfigureAwait(false);
        return (result.Value.Battery, result.Value.Charging, result.Frame);
    }

    private async Task<(Tsg809Config Config, int[] Frame)> ReadConfigAsync(ITsg809HidHandle handle, bool strict = false)
    {
        var fallback = TsgProtocol.CreateDefaultState().Profile.Config;
        var result = await ExchangeAsync(handle, TsgProtocol.BuildConfigReadCommand(), frame =>
        {
            var parsed = TsgProtocol.ParseConfigResponse(frame, fallback, allowBlankFallback: !strict);
            if (parsed is null
                && strict
                && frame.Length > 1
                && frame[0] == TsgResponse.ResponseHead
                && frame[1] == 0x0e)
            {
                throw new Tsg809Exception("设备返回空白配置");
            }

            return parsed;
        }).ConfigureAwait(false);
        return (result.Value, result.Frame);
    }

    private static KeyBinding? FindFallbackBinding(IReadOnlyList<KeyBinding>? bindings, int index)
    {
        if (bindings is null)
        {
            return null;
        }

        foreach (var binding in bindings)
        {
            if (binding is not null && binding.Index == index)
            {
                return binding;
            }
        }

        return index >= 0 && index < bindings.Count ? bindings[index] : null;
    }

    private async Task<(List<KeyBinding> Bindings, int[] Frame)> ReadBindingsAsync(
        ITsg809HidHandle handle,
        IReadOnlyList<KeyBinding>? fallbackBindings = null)
    {
        var defaults = TsgProtocol.CreateDefaultState().Profile.Bindings;
        // 槽位 9（索引 8）写入后读回恒为 00 00 00 00，实际功能按写入值生效；
        // 解析时该槽位优先使用本地最后已知的绑定，而不是内置默认值。
        var fallback = defaults
            .Select(binding => TsgProtocol.IsBindingReadbackReliable(binding.Index)
                ? binding
                : FindFallbackBinding(fallbackBindings, binding.Index) ?? binding)
            .ToList();
        var result = await ExchangeAsync(handle, TsgProtocol.BuildBindingsReadCommand(), frame => TsgProtocol.ParseBindingsResponse(frame, fallback))
            .ConfigureAwait(false);
        return (result.Value, result.Frame);
    }

    private static List<KeyBinding> AlignMacroBindings(IReadOnlyList<KeyBinding> bindings, IReadOnlyList<MouseMacro> macros)
    {
        var result = new List<KeyBinding>(bindings.Count);
        foreach (var binding in bindings)
        {
            if (binding.Type != 112)
            {
                result.Add(binding);
                continue;
            }

            if (binding.Code1 >= 0 && binding.Code1 < macros.Count)
            {
                var macro = macros[binding.Code1];
                var aligned = binding.Clone();
                aligned.ActionId = $"macro:{macro.Id}";
                aligned.MacroId = macro.Id;
                result.Add(aligned);
            }
            else
            {
                result.Add(binding);
            }
        }

        return result;
    }

    private async Task<MouseProfile> ReadDeviceProfileOnHandleAsync(
        ITsg809HidHandle handle,
        IReadOnlyList<MouseMacro>? fallbackMacros,
        IReadOnlyList<KeyBinding>? fallbackBindings)
    {
        var (config, _) = await ReadConfigAsync(handle).ConfigureAwait(false);
        var (bindings, _) = await ReadBindingsAsync(handle, fallbackBindings).ConfigureAwait(false);
        var macros = fallbackMacros ?? [];
        var alignedBindings = AlignMacroBindings(bindings, macros);
        return TsgProtocol.SanitizeProfile(new MouseProfile
        {
            Id = "main",
            Name = "设备配置",
            Config = config,
            Bindings = alignedBindings,
            Macros = [.. macros],
        });
    }

    public async Task<MouseDeviceStatus> ReadStatusAsync(string? id = null)
    {
        var devices = await EnumerateAsync().ConfigureAwait(false);
        MouseDeviceCandidate? candidate = null;
        if (!string.IsNullOrEmpty(id))
        {
            foreach (var device in devices)
            {
                if (device.Id == id)
                {
                    candidate = device;
                    break;
                }
            }
        }
        else if (devices.Count > 0)
        {
            candidate = devices[0];
        }

        if (candidate is null)
        {
            return TsgHardware.CreateDisconnectedStatus(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        return await WithDeviceAsync(candidate.Id, requireWritable: false, async (_, handle) =>
        {
            var version = await ReadVersionAsync(handle).ConfigureAwait(false);
            var battery = await ReadBatteryAsync(handle).ConfigureAwait(false);
            var config = await ReadConfigAsync(handle).ConfigureAwait(false);
            return new MouseDeviceStatus
            {
                Connected = true,
                Id = candidate.Id,
                Product = candidate.Product,
                Manufacturer = candidate.Manufacturer,
                SerialNumber = candidate.SerialNumber,
                Model = candidate.Model,
                Battery = battery.Battery,
                Charging = battery.Charging,
                Firmware = version.Firmware,
                RawConfig = [.. config.Frame],
                RawBindings = [],
                RawMacros = [],
                ReadAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
        }).ConfigureAwait(false);
    }

    public Task<MouseProfile> ReadDeviceProfileAsync(
        string? id = null,
        IReadOnlyList<MouseMacro>? fallbackMacros = null,
        IReadOnlyList<KeyBinding>? fallbackBindings = null)
        => WithDeviceAsync(id, requireWritable: false, (_, handle) =>
            ReadDeviceProfileOnHandleAsync(handle, fallbackMacros, fallbackBindings));

    // ------------------------------------------------------------------ 写入

    private async Task<int> WriteDeviceSettingsOnHandleAsync(ITsg809HidHandle handle, MouseProfile profile)
    {
        EncodedCommand configWrite;
        EncodedCommand bindingsWrite;
        try
        {
            configWrite = TsgProtocol.BuildConfigWriteCommand(profile.Config);
            bindingsWrite = TsgProtocol.BuildBindingsWriteCommand(profile.Bindings);
        }
        catch (Exception error)
        {
            throw new Tsg809Exception($"配置或按键编码失败：{error.Message}");
        }

        var commandCount = 0;
        var lightWrite = TsgProtocol.BuildLightModeCommand(profile.Config.LightMode);
        await SendCommandAsync(handle, lightWrite, _options.WriteResponseTimeoutMs, lightWrite.Payload[1]).ConfigureAwait(false);
        commandCount += 1;

        await SendCommandAsync(handle, configWrite, _options.WriteResponseTimeoutMs, configWrite.Payload[1]).ConfigureAwait(false);
        commandCount += 1;
        var configReadback = await TsgReadback.WaitForReadbackAsync(
            async () => (await ReadConfigAsync(handle, strict: true).ConfigureAwait(false)).Config,
            readback => TsgProfileCompare.SameConfig(profile.Config, readback),
            _options.Readback).ConfigureAwait(false);
        if (!configReadback.Matched)
        {
            throw new Tsg809Exception("配置写入后读回不一致");
        }

        await SendCommandAsync(handle, bindingsWrite, _options.WriteResponseTimeoutMs, bindingsWrite.Payload[1]).ConfigureAwait(false);
        commandCount += 1;
        var bindingsReadback = await TsgReadback.WaitForReadbackAsync(
            async () => (await ReadBindingsAsync(handle).ConfigureAwait(false)).Bindings,
            readback => TsgProfileCompare.SameBindings(profile.Bindings, readback),
            _options.Readback).ConfigureAwait(false);
        if (!bindingsReadback.Matched)
        {
            throw new Tsg809Exception("按键写入后读回不一致");
        }

        return commandCount;
    }

    private async Task<int> WriteMacrosOnHandleAsync(ITsg809HidHandle handle, MouseProfile profile)
    {
        List<EncodedCommand> macroCommands;
        try
        {
            macroCommands = TsgProtocol.BuildMacroWriteCommands(profile.Macros);
        }
        catch (Exception error)
        {
            throw new Tsg809Exception($"宏数据编码失败：{error.Message}");
        }

        foreach (var command in macroCommands)
        {
            await SendCommandAsync(handle, command).ConfigureAwait(false);
        }

        return macroCommands.Count;
    }

    private IApplyDriver CreateApplyDriver(ITsg809HidHandle handle) => new HandleApplyDriver(this, handle);

    private sealed class HandleApplyDriver(Tsg809HidSession session, ITsg809HidHandle handle) : IApplyDriver
    {
        public Task<MouseProfile> ReadDeviceProfileAsync()
            => session.ReadDeviceProfileOnHandleAsync(handle, [], []);

        public Task<int> WriteDeviceSettingsAsync(MouseProfile profile)
            => session.WriteDeviceSettingsOnHandleAsync(handle, profile);

        public Task<int> WriteMacrosAsync(MouseProfile profile)
            => session.WriteMacrosOnHandleAsync(handle, profile);
    }

    internal static List<string> ValidateForModel(Tsg809Model model, MouseProfile profile)
    {
        var errors = TsgProtocol.ValidateProfile(profile);
        if (model == Tsg809Model.M3311)
        {
            const int limit = 24000;
            var levels = profile.Config.DpiLevels ?? [];
            for (var index = 0; index < levels.Count; index++)
            {
                if (levels[index] > limit)
                {
                    errors.Add($"第 {index + 1} 档 DPI 超过 3311 模型上限 {limit}");
                }
            }
        }

        return errors;
    }

    private static ApplyComparison ComparisonForModel(Tsg809Model model)
        => new(
            profile => ValidateForModel(model, profile),
            TsgProfileCompare.ProfilesEqual);

    public Task<ApplyResult> ApplyProfileAsync(string id, MouseProfile profile, MouseProfile baseline)
        => WithDeviceAsync(id, requireWritable: true, (candidate, handle) =>
            TsgApplyExecutor.ExecuteVerifiedApplyAsync(
                CreateApplyDriver(handle),
                profile,
                ComparisonForModel(candidate.Model),
                baseline));

    public Task<ApplyResult> RestoreProfileAsync(string id, MouseProfile baseline)
        => WithDeviceAsync(id, requireWritable: true, (candidate, handle) =>
            TsgApplyExecutor.ExecuteVerifiedRestoreAsync(
                CreateApplyDriver(handle),
                baseline,
                ComparisonForModel(candidate.Model)));

    public async Task CloseAllAsync()
    {
        ITsg809HidHandle[] handles;
        lock (_handlesLock)
        {
            handles = [.. _activeHandles];
            _activeHandles.Clear();
        }

        await Task.WhenAll(handles.Select(handle => Task.Run(() =>
        {
            try
            {
                handle.Dispose();
            }
            catch
            {
                // 忽略关闭异常。
            }
        }))).ConfigureAwait(false);
    }

    Task ITsg809SessionOperations.CloseAsync() => CloseAllAsync();
}
