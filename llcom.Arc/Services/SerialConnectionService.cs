using System.Threading;
using Llcom.Arc.Models;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 唯一串口连接入口。所有页面都从这里选择端口、连接和断开，避免默认 COM1 或状态不一致。
/// </summary>
public sealed class SerialConnectionService
{
    /// <summary>USB 热插拔周期检测间隔（毫秒），与 Uart 自动重连轮询节奏一致。</summary>
    public const int HotplugPollIntervalMs = 1000;

    private readonly ISerialPortCatalog _ports = new SerialPortCatalog();
    private readonly object _lock = new();
    private readonly Timer _hotplugTimer;

    public static SerialConnectionService Shared { get; } = new();

    /// <summary>串口未开时的待发缓存与补发状态机。</summary>
    public PendingSendCoordinator PendingSends { get; }

    private readonly object _connectGate = new();

    private SerialConnectionService()
    {
        PendingSends = new PendingSendCoordinator();
        PendingSends.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        RefreshPorts();
        _hotplugTimer = new Timer(_ => PollPortsForHotplug(), null, HotplugPollIntervalMs, HotplugPollIntervalMs);
        Global.ProgramClosedEvent += (_, _) => StopHotplugWatch();
    }

    /// <summary>纯逻辑：判断端口列表快照是否发生变化（按平台规范化比较，避免符号链接/大小写误报）。</summary>
    public static bool HasPortListChanged(IReadOnlyList<string> previous, IReadOnlyList<string> current)
    {
        if (previous.Count != current.Count) return true;
        for (var i = 0; i < current.Count; i++)
            if (!SerialPortCatalog.PortNamesEqual(previous[i], current[i])) return true;
        return false;
    }

    /// <summary>定时枚举端口；仅在变化时更新 Ports/选择并触发 Changed，不参与 Build。</summary>
    private void PollPortsForHotplug()
    {
        try
        {
            RefreshPorts();
        }
        catch
        {
            // 后台轮询异常不能影响进程存活。
        }
    }

    /// <summary>程序退出时停止周期枚举。</summary>
    public void StopHotplugWatch()
    {
        try { _hotplugTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
    }

    public event EventHandler? Changed;

    public string[] Ports { get; private set; } = Array.Empty<string>();

    public string SelectedPort { get; private set; } = "";

    public bool IsOpen => Global.uart.IsOpen();

    public string Status => IsOpen
        ? $"{LanguageService.Instance.T("ArcUartConnected", "UART connected")}: {Global.uart.GetName()}"
        : LanguageService.Instance.T("ArcUartDisconnected", "UART disconnected");

    public sealed record PortSelection(string SelectedPort, bool ApplyToUart);

    public static PortSelection ResolvePortSelection(
        bool isOpen,
        string openPort,
        string[] ports,
        string configuredPort,
        string currentPort)
    {
        if (isOpen && !string.IsNullOrWhiteSpace(openPort))
            return new PortSelection(openPort, false);

        if (ports.Length == 0)
            return new PortSelection("", false);

        var desired = string.IsNullOrWhiteSpace(currentPort) ? configuredPort : currentPort;
        if (string.IsNullOrWhiteSpace(desired))
            return new PortSelection(ports[0], true);

        // 先用平台无关规范化（Unix 解析符号链接、Windows 忽略大小写）与枚举列表比对：
        // 命中时保留枚举中的规范名以与下拉列表一致；未命中时保留用户/MCP 显式指定值，
        // 让 serial.Open() 报出真实错误，绝不用 ports[0] 静默替换成另一台物理设备。
        var match = ports.FirstOrDefault(p => SerialPortCatalog.PortNamesEqual(p, desired));
        return new PortSelection(match ?? desired, true);
    }

    public void RefreshPorts()
    {
        string[] ports;
        try
        {
            ports = _ports.ListPorts().ToArray();
        }
        catch
        {
            ports = Array.Empty<string>();
        }

        var isOpen = IsOpen;
        var openPort = Global.uart.GetName();

        lock (_lock)
        {
            // 显式指定端口（配置/SelectPort/MCP）即使未出现在枚举列表中也保留在可见列表首位，
            // 以便连接时由 serial.Open() 报出真实错误，而不是被静默替换成 ports[0]。
            var visiblePorts = ports;
            if (ports.Length > 0)
            {
                var explicitPort = isOpen && !string.IsNullOrWhiteSpace(openPort)
                    ? openPort
                    : !string.IsNullOrWhiteSpace(SelectedPort) ? SelectedPort : Global.setting.uartPort;
                if (!string.IsNullOrWhiteSpace(explicitPort)
                    && !SerialPortCatalog.ContainsPort(ports, explicitPort))
                    visiblePorts = new[] { explicitPort }.Concat(ports).ToArray();
            }

            var changed = HasPortListChanged(Ports, visiblePorts);
            Ports = visiblePorts;

            var selection = ResolvePortSelection(
                isOpen,
                openPort,
                ports,
                Global.setting.uartPort,
                SelectedPort);

            if (!SerialPortCatalog.PortNamesEqual(SelectedPort, selection.SelectedPort)) changed = true;
            SelectedPort = selection.SelectedPort;
            // 自动选中端口与 SelectPort 保持一致的持久化闭环；
            // 仅在值确实变化时才 Save，避免 1s 热插拔轮询高频写盘。
            if (!string.IsNullOrWhiteSpace(SelectedPort)
                && !SerialPortCatalog.PortNamesEqual(Global.setting.uartPort, SelectedPort))
            {
                Global.setting.uartPort = SelectedPort;
                Global.setting.Save();
            }
            if (selection.ApplyToUart && !string.IsNullOrWhiteSpace(SelectedPort))
                Global.uart.SetName(SelectedPort);

            if (!changed) return;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SelectPort(string port)
    {
        if (string.IsNullOrWhiteSpace(port)) return;
        if (IsOpen)
        {
            DeviceState.Shared.Add("Close the serial port before changing it.");
            return;
        }

        lock (_lock)
        {
            // 显式指定端口先规范化比对：命中已有枚举项时采用其规范名，未命中则保留用户值并加入列表，
            // 由 serial.Open() 给出真实错误，绝不静默替换为 ports[0]。
            var resolved = Ports.FirstOrDefault(p => SerialPortCatalog.PortNamesEqual(p, port)) ?? port;
            if (!Ports.Any(p => SerialPortCatalog.PortNamesEqual(p, resolved)))
                Ports = Ports.Concat(new[] { resolved }).ToArray();
            SelectedPort = resolved;
            Global.uart.SetName(resolved);
            Global.setting.uartPort = resolved;
            Global.setting.Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>同步连接入口，供既有调用方复用。</summary>
    public void Connect() => ConnectCore(CancellationToken.None);

    /// <summary>后台连接入口：串口打开在线程池执行，避免阻塞 UI 线程。</summary>
    public Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() => ConnectCore(cancellationToken), cancellationToken);
    }

    private bool ConnectCore(CancellationToken cancellationToken)
    {
        lock (_connectGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsOpen) return true;
            RefreshPorts();
            if (Ports.Length == 0)
            {
                DeviceState.Shared.Add(LanguageService.Instance.T("ArcNoSerialPort", "No serial port available"));
                Changed?.Invoke(this, EventArgs.Empty);
                return false;
            }

            try
            {
                Global.uart.SetName(SelectedPort);
                Global.uart.Open();
                DeviceState.Shared.Add($"{LanguageService.Instance.T("ArcUartConnected", "UART connected")}: {SelectedPort}");
                Changed?.Invoke(this, EventArgs.Empty);
                return IsOpen;
            }
            catch (Exception ex)
            {
                DeviceState.Shared.Add($"Open serial port failed: {ex.Message}");
                Changed?.Invoke(this, EventArgs.Empty);
                return false;
            }
        }
    }

    /// <summary>
    /// 发送入口：串口已开时立即执行 send，否则缓存 send 并自动后台打开串口，
    /// 打开成功后仅补发一次；失败或取消时清空缓存并给出明确状态提示。
    /// </summary>
    public Task<PendingSendOutcome> SendWithAutoOpenAsync(Action send, CancellationToken cancellationToken = default)
        => SendWithAutoOpenAsync(send, () => IsOpen, () => ConnectAsync(cancellationToken), cancellationToken);

    /// <summary>可注入连接逻辑的发送入口，便于无硬件测试。</summary>
    public async Task<PendingSendOutcome> SendWithAutoOpenAsync(
        Action send,
        Func<bool> isOpen,
        Func<Task<bool>> connectAsync,
        CancellationToken cancellationToken = default)
    {
        var outcome = await PendingSends.SendAsync(send, isOpen, connectAsync, cancellationToken).ConfigureAwait(false);
        if (outcome is PendingSendOutcome.ConnectionFailed or PendingSendOutcome.Cancelled)
            DeviceState.Shared.Add(LanguageService.Instance.T("ErrorOpenPort", "Serial port open failed!"));
        return outcome;
    }

    public void Disconnect()
    {
        PendingSends.ClearPending();
        try
        {
            if (!IsOpen) return;
            Global.uart.Close();
            DeviceState.Shared.Add(LanguageService.Instance.T("ArcUartDisconnected", "UART disconnected"));
        }
        catch (Exception ex)
        {
            DeviceState.Shared.Add($"Close serial port failed: {ex.Message}");
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Toggle()
    {
        if (IsOpen) Disconnect();
        else Connect();
    }
}

/// <summary>待发缓存状态机的当前阶段。</summary>
public enum PendingSendState
{
    Idle,
    Connecting,
    Flushing,
    Failed,
}

/// <summary>一次发送尝试的结果。</summary>
public enum PendingSendOutcome
{
    SentImmediately,
    CachedAndConnecting,
    ConnectingInProgress,
    ConnectionFailed,
    Cancelled,
}

/// <summary>
/// 串口未开时"缓存待发数据 → 自动打开串口 → 打开成功后补发一次"的状态机。
/// 语义对齐旧 UI MainWindow.xaml.cs:623-696 openPort 与 797-841 sendUartData：
/// 串口未开时缓存最新一条待发数据（与旧 UI toSendData 一致），并只触发一次连接；
/// 连接成功补发一次后清空，失败或取消则清空缓存避免后续误发。
/// 所有串口动作通过委托注入，测试无需真实硬件。
/// </summary>
public sealed class PendingSendCoordinator
{
    private readonly object _gate = new();
    private Action? _pending;
    private bool _connecting;
    private bool _flushing;
    private PendingSendState _state = PendingSendState.Idle;

    public PendingSendState State
    {
        get { lock (_gate) return _state; }
    }

    public bool HasPending
    {
        get { lock (_gate) return _pending != null; }
    }

    public bool IsConnecting
    {
        get { lock (_gate) return _connecting; }
    }

    public event EventHandler? Changed;

    /// <summary>清空待发缓存，返回是否确实清掉了缓存。</summary>
    public bool ClearPending()
    {
        lock (_gate)
        {
            if (_pending == null) return false;
            _pending = null;
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// 发送入口。isOpen() 为 true 时在当前线程立即执行 send；
    /// 否则缓存 send（仅保留最新一条）并在无连接任务时启动一次 connectAsync。
    /// connectAsync 应异步执行（生产代码用 Task.Run），避免阻塞 UI 线程。
    /// </summary>
    public async Task<PendingSendOutcome> SendAsync(
        Action send,
        Func<bool> isOpen,
        Func<Task<bool>> connectAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(isOpen);
        ArgumentNullException.ThrowIfNull(connectAsync);

        bool startConnect;
        PendingSendOutcome immediate;
        lock (_gate)
        {
            if (isOpen())
            {
                // 串口已开，清掉任何残留缓存，避免重复补发。
                _pending = null;
                _state = PendingSendState.Idle;
                startConnect = false;
                immediate = PendingSendOutcome.SentImmediately;
            }
            else
            {
                _pending = send;
                startConnect = !_connecting && !_flushing;
                if (startConnect)
                {
                    _connecting = true;
                    _state = PendingSendState.Connecting;
                }
                immediate = startConnect
                    ? PendingSendOutcome.CachedAndConnecting
                    : PendingSendOutcome.ConnectingInProgress;
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);

        if (immediate == PendingSendOutcome.SentImmediately)
        {
            send();
            return immediate;
        }

        if (!startConnect) return immediate;

        bool opened = false;
        bool cancelled = false;
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
            }
            else
            {
                opened = await connectAsync().ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                    opened = false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception)
        {
            opened = false;
        }

        Action? toFlush = null;
        lock (_gate)
        {
            _connecting = false;
            if (!cancelled && opened && isOpen())
            {
                toFlush = _pending;
                _pending = null;
                // 补发期间标记 flushing，阻止新的 SendAsync 再次进入连接流程并覆写 _pending。
                _flushing = toFlush != null;
                _state = PendingSendState.Flushing;
            }
            else
            {
                // 失败或取消时清空缓存，避免用户之后手动打开串口时误发旧数据。
                _pending = null;
                _state = PendingSendState.Failed;
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);

        if (toFlush == null)
            return cancelled ? PendingSendOutcome.Cancelled : PendingSendOutcome.ConnectionFailed;

        try
        {
            toFlush();
        }
        finally
        {
            lock (_gate)
            {
                _flushing = false;
                if (_state == PendingSendState.Flushing)
                    _state = PendingSendState.Idle;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
        return PendingSendOutcome.CachedAndConnecting;
    }
}
