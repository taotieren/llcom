using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>PTY 桥接状态。</summary>
public enum PtyBridgeState
{
    Idle,
    Running,
    Error,
}

/// <summary>PTY 桥接状态快照，含双向转发字节计数。</summary>
public sealed record PtyBridgeStatus(
    PtyBridgeState State,
    string? SlavePath,
    string? Error,
    long TargetToDeviceBytes,
    long DeviceToTargetBytes);

/// <summary>真实串口传输抽象，仅用于测试注入假实现。</summary>
public interface IPtySerialTransport : IDisposable
{
    bool IsOpen { get; }
    void Write(byte[] data);
    event EventHandler<byte[]>? DataReceived;
}

/// <summary>基于 System.IO.Ports.SerialPort 的真实串口传输。</summary>
public sealed class SerialPortTransport : IPtySerialTransport
{
    private readonly SerialPort _port;

    public SerialPortTransport(string portName, int baudRate, int parity, int dataBits, int stopBit)
    {
        _port = new SerialPort(
            portName,
            baudRate,
            (Parity)parity,
            dataBits,
            (StopBits)stopBit);
        _port.DataReceived += OnSerialDataReceived;
        try
        {
            _port.Open();
        }
        catch
        {
            _port.DataReceived -= OnSerialDataReceived;
            _port.Dispose();
            throw;
        }
    }

    public bool IsOpen => _port.IsOpen;

    public event EventHandler<byte[]>? DataReceived;

    public void Write(byte[] data)
    {
        if (data == null || data.Length == 0) return;
        _port.Write(data, 0, data.Length);
    }

    private void OnSerialDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        try
        {
            if (!_port.IsOpen) return;
            var count = _port.BytesToRead;
            if (count <= 0) return;
            var buffer = new byte[count];
            var read = _port.Read(buffer, 0, count);
            if (read <= 0 || read > buffer.Length) return;
            var payload = read == buffer.Length ? buffer : buffer[..read];
            DataReceived?.Invoke(this, payload);
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        _port.DataReceived -= OnSerialDataReceived;
        try { if (_port.IsOpen) _port.Close(); } catch { }
        _port.Dispose();
    }
}

/// <summary>
/// Linux/macOS 下把 Unix PTY slave 暴露给目标进程当作串口，并在 PTY master 与真实串口之间双向转发字节。
/// 目标进程写入 slave → master 读出 → 真实串口；真实串口收到数据 → 写入 master → 目标进程从 slave 读出。
/// </summary>
public sealed class PtyBridgeService : IDisposable
{
    private const int ForwardPollTimeoutMs = 100;
    private const int StopWaitTimeoutMs = 1000;
    private const int BufferSize = 4096;

    private static readonly object MasterWriteLock = new();

    /// <summary>仅用于测试注入主串口占用状态；生产路径始终为 null。</summary>
    private static Func<string, bool>? MainSerialPortBusyDetector = null;

    private readonly object _gate = new();
    private readonly Action<byte[], bool> _showData;

    private PtyBridgeState _state = PtyBridgeState.Idle;
    private string? _slavePath;
    private string? _error;
    private long _targetToDeviceBytes;
    private long _deviceToTargetBytes;
    private BridgeSession? _session;
    private bool _disposed;

    public static bool IsPlatformSupported =>
        OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    /// <summary>当前运行环境是否具备原生 PTY（/dev/ptmx 与 devpts），供 UI 与测试判断。</summary>
    public static bool IsNativePtyAvailable =>
        IsPlatformSupported
        && File.Exists("/dev/ptmx")
        && (!OperatingSystem.IsLinux() || Directory.Exists("/dev/pts"));

    public static PtyBridgeService Shared { get; } = new();

    /// <summary>
    /// 主串口连接（串口页 / MCP 串口工具共用 Global.uart）是否已打开同一个真实端口。
    /// Unix 允许同一 tty 被多次 open，若不检查会导致 PTY 桥接与主串口撕裂同一路数据流。
    /// </summary>
    public static bool IsMainSerialPortBusy(string realPortPath)
    {
        var detector = MainSerialPortBusyDetector;
        return detector != null
            ? detector(realPortPath)
            : IsMainSerialPortBusyCore(realPortPath);
    }

    private static bool IsMainSerialPortBusyCore(string realPortPath)
    {
        if (string.IsNullOrWhiteSpace(realPortPath)) return false;
        try
        {
            var isOpen = SerialConnectionService.Shared.IsOpen || Global.uart.IsOpen();
            if (!isOpen) return false;
            return IsSameOpenPort(Global.uart.GetName(), realPortPath);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSameOpenPort(string? openPort, string requestedPort) =>
        !string.IsNullOrWhiteSpace(openPort)
        && string.Equals(openPort.Trim(), requestedPort.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>创建独立实例；可注入数据展示回调，便于测试脱离全局 UI 状态。</summary>
    public static PtyBridgeService CreateInstance(Action<byte[], bool>? showData = null) => new(showData);

    private PtyBridgeService(Action<byte[], bool>? showData = null)
    {
        _showData = showData ?? Logger.ShowData;
    }

    public PtyBridgeStatus Status
    {
        get
        {
            lock (_gate)
            {
                return new PtyBridgeStatus(
                    _state,
                    _slavePath,
                    _error,
                    Interlocked.Read(ref _targetToDeviceBytes),
                    Interlocked.Read(ref _deviceToTargetBytes));
            }
        }
    }

    public event EventHandler? StatusChanged;

    /// <summary>捕获所有异常并返回 false，错误写入 Status.Error，绝不抛出。</summary>
    public bool Start(
        string realPortPath,
        int baudRate,
        int parity,
        int dataBits,
        int stopBit,
        IPtySerialTransport? transportOverride = null)
    {
        bool started;
        bool notify;
        lock (_gate)
        {
            started = StartCore(realPortPath, baudRate, parity, dataBits, stopBit, transportOverride, out notify);
        }
        if (notify) StatusChanged?.Invoke(this, EventArgs.Empty);
        return started;
    }

    public void Stop()
    {
        bool notify;
        lock (_gate)
        {
            notify = StopCore();
        }
        if (notify) StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        Stop();
        lock (_gate) _disposed = true;
    }

    private bool StartCore(
        string realPortPath,
        int baudRate,
        int parity,
        int dataBits,
        int stopBit,
        IPtySerialTransport? transportOverride,
        out bool notify)
    {
        // 若已在运行先停止旧会话，保证 Start 可重复调用。
        StopCore();

        if (_disposed)
        {
            notify = SetStatusLocked(PtyBridgeState.Error, null, "PtyBridgeService has been disposed.");
            return false;
        }

        if (!IsPlatformSupported)
        {
            notify = SetStatusLocked(
                PtyBridgeState.Error,
                null,
                "PTY bridge requires Linux or macOS; Windows uses the legacy serial monitor.");
            return false;
        }

        if (IsMainSerialPortBusy(realPortPath))
        {
            notify = SetStatusLocked(
                PtyBridgeState.Error,
                null,
                LanguageService.Instance.T(
                    "ArcPtyBridgePortBusy",
                    "The real serial port is already open by the main serial connection; disconnect it before starting the PTY bridge.")
                + $" ({realPortPath})");
            return false;
        }

        IPtySerialTransport? transport = null;
        int masterFd = -1;
        string? slavePath = null;
        try
        {
            transport = transportOverride
                ?? new SerialPortTransport(realPortPath, baudRate, parity, dataBits, stopBit);
            (masterFd, slavePath) = NativePty.OpenRawPty();

            var session = new BridgeSession(masterFd, slavePath, transport);
            EventHandler<byte[]> handler = (_, data) => HandleDeviceData(session, data);
            session.DataHandler = handler;
            transport.DataReceived += handler;

            Interlocked.Exchange(ref _targetToDeviceBytes, 0);
            Interlocked.Exchange(ref _deviceToTargetBytes, 0);
            _session = session;
            session.ForwardTask = Task.Run(() => ForwardMasterToDevice(session));

            notify = SetStatusLocked(PtyBridgeState.Running, slavePath, null);
            return true;
        }
        catch (Exception ex)
        {
            if (transport != null)
            {
                try { transport.Dispose(); } catch { }
            }
            if (masterFd >= 0) NativePty.Close(masterFd);
            notify = SetStatusLocked(PtyBridgeState.Error, null, ex.Message);
            return false;
        }
    }

    /// <summary>调用方持有 _gate；停止当前会话并回到 Idle，返回是否需要触发 StatusChanged。</summary>
    private bool StopCore()
    {
        var session = _session;
        _session = null;
        var notify = _state != PtyBridgeState.Idle || _slavePath != null || _error != null;
        _state = PtyBridgeState.Idle;
        _slavePath = null;
        _error = null;
        if (session == null) return notify;

        session.Cts.Cancel();
        session.Transport.DataReceived -= session.DataHandler;

        // 先等转发任务退出（poll 每 100ms 检查一次取消），再关闭 master fd 并释放串口。
        var task = session.ForwardTask;
        if (task != null)
        {
            try { task.Wait(TimeSpan.FromMilliseconds(StopWaitTimeoutMs)); } catch { }
        }

        lock (MasterWriteLock)
        {
            var fd = Interlocked.Exchange(ref session.MasterFd, -1);
            if (fd >= 0) NativePty.Close(fd);
        }

        try { session.Transport.Dispose(); } catch { }
        try { session.Cts.Dispose(); } catch { }
        return notify;
    }

    private bool SetStatusLocked(PtyBridgeState state, string? slavePath, string? error)
    {
        var changed = _state != state
            || !string.Equals(_slavePath, slavePath, StringComparison.Ordinal)
            || !string.Equals(_error, error, StringComparison.Ordinal);
        _state = state;
        _slavePath = slavePath;
        _error = error;
        return changed;
    }

    private void MarkSessionError(BridgeSession session, string message)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session)) return;
            SetStatusLocked(PtyBridgeState.Error, session.SlavePath, message);
        }
        try { session.Cts.Cancel(); } catch { }
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowDataSafely(byte[] data, bool send)
    {
        try { _showData(data, send); } catch { }
    }

    private enum IoAction
    {
        Data,
        Wait,
        Fail,
    }

    /// <summary>POLLNVAL 表示 fd 已失效；POLLHUP/POLLERR 需结合 read 结果区分等待态与致命错误。</summary>
    private static string? ValidatePollRevents(short revents) =>
        (revents & NativePty.PollNval) != 0
            ? "PTY master fd is invalid (POLLNVAL); the bridge cannot continue."
            : null;

    /// <summary>
    /// 分类 master 读结果。Linux 下 slave 未打开/暂时断开时 read 返回 EIO；
    /// macOS 下 POLLHUP/POLLERR 伴随读不到数据（EAGAIN 或 read==0）也是等待态，
    /// 均不能终止桥接；EBADF 与其它 errno 属于不可恢复错误。
    /// </summary>
    private static IoAction ClassifyMasterRead(nint read, int errno, short revents, bool hangup, out string? errorMessage)
    {
        errorMessage = null;
        if (read > 0) return IoAction.Data;
        if (read < 0)
        {
            switch (errno)
            {
                case NativePty.EagainLinux:
                case NativePty.EagainMacOs:
                // Linux 与 macOS 下 EWOULDBLOCK 均与 EAGAIN 同值。
                case NativePty.Eio:
                    return IoAction.Wait;
                case NativePty.Ebadf:
                    errorMessage = "PTY master fd is closed or invalid (EBADF).";
                    return IoAction.Fail;
                default:
                    errorMessage = $"PTY master read failed, errno={errno} (revents=0x{revents:X}, hangup={hangup}).";
                    return IoAction.Fail;
            }
        }
        // POLLHUP/POLLERR 下 read==0 同样代表 slave 未打开或暂时断开，保持等待态。
        return IoAction.Wait;
    }

    /// <summary>分类 master 写结果：EAGAIN/EIO 为等待态，EBADF 与其它 errno 为致命错误。</summary>
    private static IoAction ClassifyMasterWrite(nint written, int errno, out string? errorMessage)
    {
        errorMessage = null;
        if (written > 0) return IoAction.Data;
        if (written < 0)
        {
            switch (errno)
            {
                case NativePty.EagainLinux:
                case NativePty.EagainMacOs:
                case NativePty.Eio:
                    return IoAction.Wait;
                case NativePty.Ebadf:
                    errorMessage = "PTY master fd is closed or invalid (EBADF) during write.";
                    return IoAction.Fail;
                default:
                    errorMessage = $"PTY master write failed, errno={errno}.";
                    return IoAction.Fail;
            }
        }
        return IoAction.Wait;
    }

    /// <summary>master → 真实串口转发循环；任何非用户主动 Stop 的退出都会 MarkSessionError。</summary>
    private void ForwardMasterToDevice(BridgeSession session)
    {
        string? fatalError;
        try
        {
            fatalError = ForwardMasterToDeviceCore(session);
        }
        catch (Exception ex)
        {
            fatalError = session.Token.IsCancellationRequested ? null : ex.Message;
        }
        if (fatalError != null && !session.Token.IsCancellationRequested)
            MarkSessionError(session, fatalError);
    }

    /// <summary>返回 null 表示用户主动 Stop 或正常取消；返回非 null 表示需要上报的致命错误。</summary>
    private string? ForwardMasterToDeviceCore(BridgeSession session)
    {
        var fd = session.MasterFd;
        var transport = session.Transport;
        var token = session.Token;
        var pollFd = new NativePty.PollFd { Fd = fd, Events = NativePty.PollIn };
        var buffer = new byte[BufferSize];

        while (!token.IsCancellationRequested)
        {
            int ready;
            do
            {
                pollFd.Revents = 0;
                ready = NativePty.Poll(ref pollFd, 1, ForwardPollTimeoutMs);
            }
            while (ready < 0 && NativePty.GetLastError() == NativePty.Eintr && !token.IsCancellationRequested);

            if (token.IsCancellationRequested) return null;
            if (ready < 0)
                return $"poll(POLLIN) on PTY master failed, errno={NativePty.GetLastError()}.";
            if (ready == 0) continue;

            var revents = pollFd.Revents;
            var pollError = ValidatePollRevents(revents);
            if (pollError != null) return pollError;
            // POLLHUP/POLLERR 可能与 POLLIN 同时出现：先读取可用数据，读不到时再按等待态处理。
            var hangup = (revents & (NativePty.PollHup | NativePty.PollErr)) != 0;

            nint read;
            do
            {
                read = NativePty.Read(fd, buffer, (nuint)buffer.Length);
            }
            while (read < 0 && NativePty.GetLastError() == NativePty.Eintr && !token.IsCancellationRequested);

            if (token.IsCancellationRequested) return null;

            var err = read < 0 ? NativePty.GetLastError() : 0;
            var action = ClassifyMasterRead(read, err, revents, hangup, out var readError);
            if (action == IoAction.Fail)
                return err == NativePty.Ebadf && token.IsCancellationRequested ? null : readError;
            if (action == IoAction.Wait)
            {
                // 避免 slave 未打开/暂时断开（POLLHUP/POLLERR + EIO/EAGAIN）时忙等。
                Thread.Sleep(ForwardPollTimeoutMs);
                continue;
            }
            if (read > buffer.Length)
                return "PTY master read returned an invalid byte count.";

            var count = (int)read;
            var chunk = buffer[..count];
            try
            {
                transport.Write(chunk);
                Interlocked.Add(ref _targetToDeviceBytes, count);
                ShowDataSafely(chunk, true);
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
        return null;
    }

    /// <summary>真实串口 → master 转发回调；致命写错误同步为桥接 Error 状态。</summary>
    private void HandleDeviceData(BridgeSession session, byte[] data)
    {
        if (data == null || data.Length == 0 || session.Token.IsCancellationRequested) return;
        bool written;
        string? fatalError;
        lock (MasterWriteLock)
        {
            var fd = Volatile.Read(ref session.MasterFd);
            if (fd < 0 || session.Token.IsCancellationRequested) return;
            written = NativePty.WriteAll(fd, data, session.Token, out fatalError);
        }
        if (!written)
        {
            if (!session.Token.IsCancellationRequested && fatalError != null)
                MarkSessionError(session, fatalError);
            return;
        }
        if (session.Token.IsCancellationRequested) return;
        Interlocked.Add(ref _deviceToTargetBytes, data.Length);
        ShowDataSafely(data, false);
    }

    private sealed class BridgeSession
    {
        public BridgeSession(int masterFd, string slavePath, IPtySerialTransport transport)
        {
            MasterFd = masterFd;
            SlavePath = slavePath;
            Transport = transport;
        }

        public int MasterFd;
        public string SlavePath { get; }
        public IPtySerialTransport Transport { get; }
        public CancellationTokenSource Cts { get; } = new();
        public CancellationToken Token => Cts.Token;
        public EventHandler<byte[]>? DataHandler;
        public Task? ForwardTask;
    }

    /// <summary>libc 原生 PTY 调用与平台相关 termios 布局。</summary>
    private static class NativePty
    {
        internal const int Eintr = 4;
        internal const int Eio = 5;
        internal const int Ebadf = 9;
        internal const int EagainLinux = 11;
        internal const int EagainMacOs = 35;

        internal const int ORdWr = 2;
        internal const int ONoCttyLinux = 0x100;
        internal const int ONoCttyMacOs = 0x20000;
        internal const int ONonBlockLinux = 0x800;
        internal const int ONonBlockMacOs = 0x4;
        internal const int FGetFl = 3;
        internal const int FSetFl = 4;
        // Linux 与 macOS 下 F_GETFD/F_SETFD/FD_CLOEXEC 取值一致。
        internal const int FGetFd = 1;
        internal const int FSetFd = 2;
        internal const int FDCloseExec = 1;
        internal const int TcsNow = 0;

        internal const short PollIn = 0x0001;
        internal const short PollOut = 0x0004;
        internal const short PollErr = 0x0008;
        internal const short PollHup = 0x0010;
        internal const short PollNval = 0x0020;

        internal static int EAgain => OperatingSystem.IsMacOS() ? EagainMacOs : EagainLinux;
        // Linux 与 macOS 下 EWOULDBLOCK 均与 EAGAIN 同值。
        internal static int EWouldBlock => EAgain;

        // Linux x86_64: 4×uint32 + c_line + c_cc[32] + 2×uint32（c_ispeed/c_ospeed）
        [StructLayout(LayoutKind.Sequential)]
        internal struct LinuxTermios
        {
            public uint c_iflag;
            public uint c_oflag;
            public uint c_cflag;
            public uint c_lflag;
            public byte c_line;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] c_cc;
            public uint c_ispeed;
            public uint c_ospeed;
        }

        // macOS: 4×uint32 + c_cc[20] + 2×uint64（speed_t 为 unsigned long）
        [StructLayout(LayoutKind.Sequential)]
        internal struct MacOsTermios
        {
            public uint c_iflag;
            public uint c_oflag;
            public uint c_cflag;
            public uint c_lflag;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 20)]
            public byte[] c_cc;
            public ulong c_ispeed;
            public ulong c_ospeed;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PollFd
        {
            public int Fd;
            public short Events;
            public short Revents;
        }

        [DllImport("libc", EntryPoint = "open", SetLastError = true)]
        private static extern int Open(string path, int flags);

        [DllImport("libc", EntryPoint = "grantpt", SetLastError = true)]
        private static extern int GrantPt(int fd);

        [DllImport("libc", EntryPoint = "unlockpt", SetLastError = true)]
        private static extern int UnlockPt(int fd);

        [DllImport("libc", EntryPoint = "ptsname_r", SetLastError = true)]
        private static extern int PtsNameR(int fd, StringBuilder buffer, nuint size);

        [DllImport("libc", EntryPoint = "ptsname", SetLastError = true)]
        private static extern IntPtr PtsName(int fd);

        [DllImport("libc", EntryPoint = "tcgetattr", SetLastError = true)]
        private static extern int TcGetAttrLinux(int fd, out LinuxTermios termios);

        [DllImport("libc", EntryPoint = "tcsetattr", SetLastError = true)]
        private static extern int TcSetAttrLinux(int fd, int optionalActions, ref LinuxTermios termios);

        [DllImport("libc", EntryPoint = "cfmakeraw", SetLastError = true)]
        private static extern void CfMakerRawLinux(ref LinuxTermios termios);

        [DllImport("libc", EntryPoint = "tcgetattr", SetLastError = true)]
        private static extern int TcGetAttrMacOs(int fd, out MacOsTermios termios);

        [DllImport("libc", EntryPoint = "tcsetattr", SetLastError = true)]
        private static extern int TcSetAttrMacOs(int fd, int optionalActions, ref MacOsTermios termios);

        [DllImport("libc", EntryPoint = "cfmakeraw", SetLastError = true)]
        private static extern void CfMakerRawMacOs(ref MacOsTermios termios);

        [DllImport("libc", EntryPoint = "read", SetLastError = true)]
        internal static extern nint Read(int fd, byte[] buffer, nuint count);

        [DllImport("libc", EntryPoint = "write", SetLastError = true)]
        private static extern nint Write(int fd, byte[] buffer, nuint count);

        [DllImport("libc", EntryPoint = "close", SetLastError = true)]
        internal static extern int Close(int fd);

        [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
        private static extern int Fcntl(int fd, int cmd, int arg);

        [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
        internal static extern int Poll(ref PollFd fds, nuint nfds, int timeout);

        internal static int GetLastError() => Marshal.GetLastPInvokeError();

        internal static bool HasCloseOnExec(int fd)
        {
            var flags = Fcntl(fd, FGetFd, 0);
            return flags >= 0 && (flags & FDCloseExec) != 0;
        }

        /// <summary>打开 fd 后立即设置 FD_CLOEXEC，避免 Launcher 启动外部进程继承 PTY fd 导致挂断检测失效。</summary>
        private static void SetCloseOnExec(int fd)
        {
            var flags = Fcntl(fd, FGetFd, 0);
            if (flags < 0 || Fcntl(fd, FSetFd, flags | FDCloseExec) < 0)
                throw new IOException($"fcntl(FD_CLOEXEC) failed, errno={GetLastError()}");
        }

        /// <summary>打开 /dev/ptmx、解锁 slave、将其设为 raw 并立即关闭 slave，返回 master fd 与 slave 路径。</summary>
        internal static (int MasterFd, string SlavePath) OpenRawPty()
        {
            var (master, slave, slavePath) = OpenRawPtyCore();
            try
            {
                Close(slave);
                return (master, slavePath);
            }
            catch
            {
                Close(master);
                throw;
            }
        }

        /// <summary>打开并配置 PTY 对，master 与 slave fd 均在打开后立即设置 FD_CLOEXEC；slave 由调用方关闭。</summary>
        internal static (int MasterFd, int SlaveFd, string SlavePath) OpenRawPtyCore()
        {
            var isMac = OperatingSystem.IsMacOS();
            var flags = ORdWr | (isMac ? ONoCttyMacOs : ONoCttyLinux);
            var master = Open("/dev/ptmx", flags);
            if (master < 0) throw new IOException($"open(/dev/ptmx) failed, errno={GetLastError()}");
            try
            {
                SetCloseOnExec(master);
                if (GrantPt(master) != 0) throw new IOException($"grantpt failed, errno={GetLastError()}");
                if (UnlockPt(master) != 0) throw new IOException($"unlockpt failed, errno={GetLastError()}");

                string slavePath;
                if (isMac)
                {
                    var ptr = PtsName(master);
                    if (ptr == IntPtr.Zero) throw new IOException($"ptsname failed, errno={GetLastError()}");
                    slavePath = Marshal.PtrToStringAnsi(ptr) ?? "";
                }
                else
                {
                    var sb = new StringBuilder(256);
                    var rc = PtsNameR(master, sb, (nuint)sb.Capacity);
                    if (rc != 0) throw new IOException($"ptsname_r failed, errno={rc}");
                    slavePath = sb.ToString();
                }
                if (string.IsNullOrEmpty(slavePath)) throw new IOException("ptsname returned an empty path.");

                var slave = Open(slavePath, flags);
                if (slave < 0) throw new IOException($"open({slavePath}) failed, errno={GetLastError()}");
                try
                {
                    SetCloseOnExec(slave);
                    SetRaw(slave, isMac);
                }
                catch
                {
                    Close(slave);
                    throw;
                }

                var fdFlags = Fcntl(master, FGetFl, 0);
                var nonBlock = isMac ? ONonBlockMacOs : ONonBlockLinux;
                if (fdFlags < 0 || Fcntl(master, FSetFl, fdFlags | nonBlock) < 0)
                    throw new IOException($"fcntl(O_NONBLOCK) failed, errno={GetLastError()}");

                return (master, slave, slavePath);
            }
            catch
            {
                Close(master);
                throw;
            }
        }

        private static void SetRaw(int fd, bool isMac)
        {
            if (isMac)
            {
                if (TcGetAttrMacOs(fd, out var t) != 0)
                    throw new IOException($"tcgetattr failed, errno={GetLastError()}");
                CfMakerRawMacOs(ref t);
                if (TcSetAttrMacOs(fd, TcsNow, ref t) != 0)
                    throw new IOException($"tcsetattr failed, errno={GetLastError()}");
            }
            else
            {
                if (TcGetAttrLinux(fd, out var t) != 0)
                    throw new IOException($"tcgetattr failed, errno={GetLastError()}");
                CfMakerRawLinux(ref t);
                if (TcSetAttrLinux(fd, TcsNow, ref t) != 0)
                    throw new IOException($"tcsetattr failed, errno={GetLastError()}");
            }
        }

        internal static bool WriteAll(int fd, byte[] data, CancellationToken token)
            => WriteAll(fd, data, token, out _);

        /// <summary>把所有字节写入 master；返回 false 时通过 fatalError 区分等待态与致命错误。</summary>
        internal static bool WriteAll(int fd, byte[] data, CancellationToken token, out string? fatalError)
        {
            fatalError = null;
            var offset = 0;
            while (offset < data.Length && !token.IsCancellationRequested)
            {
                var chunk = offset == 0 ? data : data[offset..];
                nint written;
                do
                {
                    written = Write(fd, chunk, (nuint)chunk.Length);
                }
                while (written < 0 && GetLastError() == Eintr && !token.IsCancellationRequested);

                if (token.IsCancellationRequested) return false;

                var err = written < 0 ? GetLastError() : 0;
                var action = ClassifyMasterWrite(written, err, out var writeError);
                if (action == IoAction.Fail)
                {
                    fatalError = writeError;
                    return false;
                }
                if (action == IoAction.Wait)
                {
                    var waitError = WaitWritable(fd, ForwardPollTimeoutMs);
                    if (waitError != null)
                    {
                        fatalError = waitError;
                        return false;
                    }
                    continue;
                }
                if (written > chunk.Length)
                {
                    fatalError = "PTY master write returned an invalid byte count.";
                    return false;
                }
                offset += (int)written;
            }
            return offset == data.Length && !token.IsCancellationRequested;
        }

        /// <summary>返回 null 表示仍可等待；返回非 null 表示 fd 失效或 poll 不可恢复错误。</summary>
        private static string? WaitWritable(int fd, int timeoutMs)
        {
            var pollFd = new PollFd { Fd = fd, Events = PollOut };
            while (true)
            {
                pollFd.Revents = 0;
                var rc = Poll(ref pollFd, 1, timeoutMs);
                if (rc >= 0)
                {
                    if ((pollFd.Revents & PollNval) != 0)
                        return "PTY master fd is invalid during write wait (POLLNVAL).";
                    // slave 未打开/暂时断开时 poll 可能立即返回 POLLHUP/POLLERR，避免忙等。
                    if (rc > 0 && (pollFd.Revents & (PollHup | PollErr)) != 0)
                        Thread.Sleep(timeoutMs);
                    return null;
                }
                var err = GetLastError();
                if (err == Eintr) continue;
                return $"poll(POLLOUT) on PTY master failed, errno={err}.";
            }
        }
    }
}
