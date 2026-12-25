using LibUsbDotNet;
using LibUsbDotNet.Info;
using LibUsbDotNet.LibUsb;
using LibUsbDotNet.Main;
using Llcom.Arc.LuaEnv;

namespace Llcom.Arc.Services;

public sealed class UsbDeviceDescriptor
{
    public string Name { get; set; } = "Device";
    public ushort Vid { get; set; }
    public ushort Pid { get; set; }
    public string SerialNumber { get; set; } = "";
    public int Interface { get; set; } = -1;
    public List<(WriteEndpointID Id, int PacketSize)> SendEndpoints { get; } = new();
    public List<(ReadEndpointID Id, int PacketSize)> ReceiveEndpoints { get; } = new();

    public override string ToString() =>
        $"{Name} | VID {Vid:X4} PID {Pid:X4} | IF {Interface} | {SerialNumber}";
}

public sealed class UsbDataEventArgs : EventArgs
{
    public UsbDataEventArgs(byte[] data, bool sent)
    {
        Data = data;
        Sent = sent;
    }

    public byte[] Data { get; }
    public bool Sent { get; }
}

/// <summary>USB 原生库加载探针结果，供 --check 判断真实 libusb 可用性。</summary>
public sealed record UsbProbeResult(bool Ok, int DeviceCount, string Diagnostic)
{
    public string Status => Ok ? $"Found {DeviceCount} device(s)" : $"USB unavailable: {Diagnostic}";
}

/// <summary>
/// Cross-platform vendor-specific USB bulk endpoint wrapper based on LibUsbDotNet.
/// </summary>
public sealed class UsbChannel : IDisposable
{
    public static UsbChannel Shared { get; } = new();

    private readonly object _lock = new();
    private readonly object _lifecycleLock = new();
    private readonly Queue<byte[]> _sendQueue = new();
    private volatile bool _needClose;
    private volatile bool _isConnected;
    private volatile string _status = "Stopped";
    private Task? _loopTask;
    private IUsbDevice? _device;
    private UsbEndpointReader? _reader;
    private UsbEndpointWriter? _writer;
    private int _maxPacketSize = 64;

    public static UsbChannel Create() => new();

    private UsbChannel()
    {
        LuaApis.SendChannelsRegister("winusb", (data, _) =>
        {
            if (!IsConnected || data == null) return false;
            Send(data);
            return true;
        });
        LuaApis.SendChannelsRegister("usb", (data, _) =>
        {
            if (!IsConnected || data == null) return false;
            Send(data);
            return true;
        });
    }

    public bool IsConnected { get => _isConnected; private set => _isConnected = value; }

    public string Status { get => _status; private set => _status = value; }

    public event EventHandler<string>? StatusChanged;

    public event EventHandler<UsbDataEventArgs>? DataReceived;

    /// <summary>
    /// 真实触发 LibUsbDotNet 原生库加载的轻量探针（初始化 UsbContext 并枚举设备，不打开设备）。
    /// 供 --check 使用，避免只检查托管对象状态造成 libusb 缺失的假阳性。
    /// </summary>
    public static UsbProbeResult ProbeNativeLibrary()
    {
        try
        {
            using var context = new UsbContext();
            using var devices = context.List();
            return new UsbProbeResult(true, devices.Count, $"libusb ready ({devices.Count} device(s) enumerated)");
        }
        catch (Exception ex)
        {
            return new UsbProbeResult(false, 0, DescribeUsbFailure(ex));
        }
    }

    /// <summary>将异常链（含 TypeInitializationException 及其 InnerException）转成保留原始细节并附平台建议的诊断文本。</summary>
    public static string DescribeUsbFailure(Exception ex, string? platform = null)
    {
        var chain = new List<Exception>();
        for (var current = ex; current is not null; current = current.InnerException)
            chain.Add(current);

        var detail = string.Join(" -> ", chain.Select(e => $"{e.GetType().Name}: {e.Message}"));
        var os = platform ?? PlatformInfo.Current;
        var hints = new List<string>();
        if (IsNativeLibraryFailure(chain))
            hints.Add(NativeLibraryHint(os));
        if (IsAccessDenied(chain))
            hints.Add(AccessDeniedHint(os));
        return hints.Count == 0 ? detail : $"{detail} | {string.Join(" | ", hints)}";
    }

    private static bool IsNativeLibraryFailure(IReadOnlyList<Exception> chain)
    {
        foreach (var ex in chain)
        {
            // LibUsbDotNet 的 NativeMethods..cctor 会注册 DllImportResolver；
            // 原生库缺失时通常表现为 DllNotFoundException 或包裹它的 TypeInitializationException。
            if (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
                or TypeInitializationException)
                return true;
            var message = ex.Message;
            if (message.Contains("libusb", StringComparison.OrdinalIgnoreCase) &&
                (message.Contains("load", StringComparison.OrdinalIgnoreCase) ||
                 message.Contains("library", StringComparison.OrdinalIgnoreCase) ||
                 message.Contains("dylib", StringComparison.OrdinalIgnoreCase) ||
                 message.Contains("so.0", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    private static bool IsAccessDenied(IReadOnlyList<Exception> chain) =>
        chain.Any(ex =>
            ex is UnauthorizedAccessException ||
            ex.Message.Contains("LIBUSB_ERROR_ACCESS", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("access denied", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ||
            (ex.Message.Contains("Access", StringComparison.OrdinalIgnoreCase) &&
             ex.Message.Contains("USB", StringComparison.OrdinalIgnoreCase)));

    /// <summary>平台化 libusb 原生库安装/随包部署建议。</summary>
    public static string NativeLibraryHint(string platform) => platform switch
    {
        "Linux" => "Linux libusb missing: Debian/Ubuntu 'sudo apt install libusb-1.0-0', Arch 'sudo pacman -S libusb', or provide libusb-1.0.so.0 on the library path.",
        "macOS" => "macOS libusb missing: 'brew install libusb' or ship libusb-1.0.0.dylib with the app (LibUsbDotNet resolves libusb-1.0.0.dylib).",
        "Windows" => "Windows libusb missing: ship libusb-1.0.dll next to the executable or install the libusb-1.0 runtime.",
        _ => "Install the platform libusb 1.0 native library (libusb-1.0.so.0 / libusb-1.0.0.dylib / libusb-1.0.dll).",
    };

    /// <summary>LIBUSB_ERROR_ACCESS 权限建议。</summary>
    public static string AccessDeniedHint(string platform) => platform == "Linux"
        ? "Linux USB access denied: add a udev rule with TAG+=\"uaccess\" (or add the user to the USB device group), then replug the device."
        : "USB access denied: check OS permissions for this device.";

    public IReadOnlyList<UsbDeviceDescriptor> ListDevices()
    {
        var result = new List<UsbDeviceDescriptor>();
        try
        {
            using var context = new UsbContext();
            using var allDevices = context.List();
            var openedCount = 0;
            foreach (var dev in allDevices)
            {
                if (!dev.TryOpen()) continue;
                openedCount++;
                try
                {
                    var configs = dev.Configs;
                    if (configs.Count == 0) continue;

                    var interfaces = configs[0].Interfaces;
                    for (var iif = 0; iif < interfaces.Count; iif++)
                    {
                        var iface = interfaces[iif];
                        if (iface.Class != ClassCode.VendorSpec) continue;

                        var descriptor = new UsbDeviceDescriptor
                        {
                            Vid = dev.VendorId,
                            Pid = dev.ProductId,
                            SerialNumber = dev.Info.SerialNumber ?? "",
                            Interface = iif,
                            Name = string.IsNullOrEmpty(iface.Interface) ? "USB Device" : iface.Interface,
                        };

                        foreach (var ep in iface.Endpoints)
                        {
                            var address = ep.EndpointAddress;
                            if ((byte)address < 0x80)
                                descriptor.SendEndpoints.Add(((WriteEndpointID)address, ep.MaxPacketSize));
                            else
                                descriptor.ReceiveEndpoints.Add(((ReadEndpointID)address, ep.MaxPacketSize));
                        }

                        if (descriptor.SendEndpoints.Count > 0 || descriptor.ReceiveEndpoints.Count > 0)
                            result.Add(descriptor);
                    }
                }
                catch
                {
                    // Ignore devices that cannot be queried.
                }
                finally
                {
                    dev.Close();
                }
            }
            var status = $"Found {result.Count} device(s)";
            // Linux 下枚举成功但所有设备 TryOpen 失败通常是缺少 udev 规则/用户组权限
            // （libusb_open 返回 LIBUSB_ERROR_ACCESS），TryOpen 不抛异常，需主动提示。
            if (OperatingSystem.IsLinux() && allDevices.Count > 0 && openedCount == 0)
                status += $" | {AccessDeniedHint("Linux")}";
            SetStatus(status);
        }
        catch (Exception ex)
        {
            SetStatus($"USB unavailable: {DescribeUsbFailure(ex)}");
        }
        return result;
    }

    public void Connect(UsbDeviceDescriptor target, ReadEndpointID readEndpoint, WriteEndpointID writeEndpoint)
    {
        lock (_lifecycleLock)
        {
            if (IsConnected) throw new InvalidOperationException("USB device is already connected");
            // Disconnect 后旧循环可能仍在收尾，等待其完成再允许新连接，避免竞态误报 already connected。
            if (_loopTask is not null && !_loopTask.IsCompleted)
                WaitLoop();
            if (IsConnected || (_loopTask is not null && !_loopTask.IsCompleted))
                throw new InvalidOperationException("USB device is already connected");
            if (target is null) throw new ArgumentNullException(nameof(target));
            // 服务层同样校验端点归属，防止非 UsbPage 调用方传入不属于所选设备的默认端点。
            if (!target.ReceiveEndpoints.Any(e => e.Id == readEndpoint) ||
                !target.SendEndpoints.Any(e => e.Id == writeEndpoint))
                throw new ArgumentException("USB endpoint does not belong to the selected device");
            _needClose = false;
            lock (_lock) _sendQueue.Clear();
            SetStatus("Connecting...");
            _loopTask = Task.Run(() => RunDeviceLoop(target, readEndpoint, writeEndpoint));
        }
    }

    public void Disconnect()
    {
        _needClose = true;
        lock (_lock) _sendQueue.Clear();
        SetStatus("Disconnecting...");
        WaitLoop();
    }

    public void Send(byte[] data)
    {
        lock (_lock)
            _sendQueue.Enqueue(data.ToArray());
    }

    public void Dispose()
    {
        _needClose = true;
        lock (_lock) _sendQueue.Clear();
        WaitLoop();
        IUsbDevice? device;
        lock (_lock) device = _device;
        try { device?.Close(); } catch { }
    }

    /// <summary>等待后台循环退出后再允许新连接，避免与 Disconnect/Dispose 并发释放设备。</summary>
    private void WaitLoop()
    {
        Task? task;
        lock (_lifecycleLock) task = _loopTask;
        if (task is null) return;
        try { task.Wait(TimeSpan.FromSeconds(5)); } catch { }
        lock (_lifecycleLock)
            if (ReferenceEquals(_loopTask, task) && task.IsCompleted)
                _loopTask = null;
    }

    private void RunDeviceLoop(UsbDeviceDescriptor target, ReadEndpointID readEndpoint, WriteEndpointID writeEndpoint)
    {
        string? errorStatus = null;
        try
        {
            using var context = new UsbContext();
            using var allDevices = context.List();
            IUsbDevice? device = null;
            foreach (var candidate in allDevices)
            {
                if (candidate.ProductId != target.Pid || candidate.VendorId != target.Vid) continue;
                if (!candidate.TryOpen()) continue;
                if (!string.Equals(candidate.Info.SerialNumber, target.SerialNumber, StringComparison.Ordinal))
                {
                    candidate.Close();
                    continue;
                }
                device = candidate;
                break;
            }

            if (device == null)
            {
                errorStatus = "Device not found";
                return;
            }

            lock (_lock) _device = device;
            device.ResetDevice();
            device.SetConfiguration(1);
            device.ClaimInterface(target.Interface);
            device.SetAltInterface(0);

            _maxPacketSize = target.SendEndpoints.FirstOrDefault(e => e.Id == writeEndpoint).PacketSize;
            if (_maxPacketSize <= 0) _maxPacketSize = 64;

            _reader = device.OpenEndpointReader(readEndpoint, 1024);
            _writer = device.OpenEndpointWriter(writeEndpoint);
            IsConnected = true;
            SetStatus("Connected");

            var buffer = new byte[1024];
            while (!_needClose && IsConnected)
            {
                var error = _reader.Read(buffer, 50, out var readLength);
                if (error != Error.Success && error != Error.Timeout && error != Error.Busy && error != Error.Pipe)
                    throw new InvalidOperationException(error.ToString());

                if (readLength > 0)
                {
                    var data = buffer.Take(readLength).ToArray();
                    DataReceived?.Invoke(this, new UsbDataEventArgs(data, false));
                    LuaApis.SendChannelsReceived("usb", data);
                    LuaApis.SendChannelsReceived("winusb", data);
                }
                // 读链路健康时清除此前的瞬时写错误提示，避免状态永久停留错误文本。
                if (error == Error.Success && Status.StartsWith("USB send error", StringComparison.Ordinal))
                    SetStatus("Connected");

                byte[]? pending = null;
                lock (_lock)
                {
                    if (_sendQueue.Count > 0) pending = _sendQueue.Dequeue();
                }
                if (pending != null) WritePending(pending);
            }
        }
        catch (Exception ex)
        {
            errorStatus = $"USB error: {ex.Message}";
        }
        finally
        {
            IsConnected = false;
            IUsbDevice? device;
            lock (_lock)
            {
                device = _device;
                _device = null;
                _writer = null;
                _reader = null;
                _sendQueue.Clear();
            }
            try { device?.Close(); } catch { }
            // 保留 "Device not found" / "USB error: ..." 错误终态，只有正常退出才写 Stopped。
            SetStatus(errorStatus ?? "Stopped");
        }
    }

    private sealed class UsbFatalWriteException(string message) : Exception(message);

    /// <summary>设备丢失/底层 I/O 失效属于致命写错误，需触发断连；其余如 Pipe/Timeout/Busy 为瞬时错误。</summary>
    private static bool IsFatalWriteError(Error error) =>
        error is Error.NoDevice or Error.NotFound or Error.Io or Error.Access;

    private void WritePending(byte[] data)
    {
        if (_writer == null) return;
        var hadError = false;
        for (var offset = 0; offset < data.Length;)
        {
            var length = Math.Min(data.Length - offset, _maxPacketSize);
            try
            {
                var error = _writer.Write(data, offset, length, 1000, out var written);
                if (IsFatalWriteError(error))
                    throw new UsbFatalWriteException($"USB write failed: {error}");
                if (error != Error.Success)
                {
                    // 对齐旧 UI WinUSBPage.xaml.cs:282-283：瞬时写失败仅显示错误并丢弃当前包，
                    // 不抛异常到 RunDeviceLoop 导致整条连接断开。
                    SetStatus($"USB send error: {error}");
                    hadError = true;
                    break;
                }
                if (written <= 0)
                {
                    SetStatus("USB send error: wrote 0 bytes");
                    hadError = true;
                    break;
                }
                DataReceived?.Invoke(this, new UsbDataEventArgs(data.Skip(offset).Take(written).ToArray(), true));
                offset += written;
            }
            catch (Exception ex) when (ex is UsbFatalWriteException or IOException or ObjectDisposedException)
            {
                // 致命错误交由 RunDeviceLoop 进入断连/Stopped 流程。
                throw;
            }
            catch (Exception ex)
            {
                // 对齐旧 UI WinUSBPage.xaml.cs:292-295：其余写异常仅提示，读循环继续运行。
                SetStatus($"USB send error: {ex.Message}");
                hadError = true;
                break;
            }
        }
        // 成功写后恢复 Connected，避免页面显示 "USB queued N bytes" 而状态永久停留错误文本。
        if (!hadError && IsConnected && Status != "Connected")
            SetStatus("Connected");
    }

    private void SetStatus(string status)
    {
        Status = status;
        StatusChanged?.Invoke(this, status);
    }
}
