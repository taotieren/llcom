using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

public enum NetworkChannelKind
{
    TcpClient,
    TcpServer,
    Udp,
}

/// <summary>
/// TCP Client 的协议类型。取值与旧 UI ProtocolTypeComboBox 的 SelectedIndex 保持一致，
/// 便于直接复用 Global.setting.tcpClientProtocolType。
/// </summary>
public enum TcpClientProtocol
{
    Tcp = 0,
    Udp = 1,
    TcpSsl = 2,
}

public sealed class NetworkReceiveEventArgs : EventArgs
{
    public NetworkReceiveEventArgs(byte[] data, IPEndPoint remote, IPEndPoint? local = null)
    {
        Data = data;
        Remote = remote;
        Local = local;
    }

    public byte[] Data { get; }
    public IPEndPoint Remote { get; }
    /// <summary>接收端本地端点；旧 UI 的 TCP Server 用 "remote → local" 作为标题与 Lua from。</summary>
    public IPEndPoint? Local { get; }
}

/// <summary>
/// TCP Server 的客户端上线/下线事件，语义对齐旧 UI 的 connected/disconnected Lua 通道消息。
/// </summary>
public sealed class NetworkConnectionEventArgs : EventArgs
{
    public NetworkConnectionEventArgs(bool connected, IPEndPoint remote, string name)
    {
        Connected = connected;
        Remote = remote;
        Name = name;
    }

    public bool Connected { get; }
    public IPEndPoint Remote { get; }
    public string Name { get; }
}

/// <summary>
/// 跨平台网络通道。只负责连接和收发字节，不绑定 UI 框架。
/// </summary>
public sealed class NetworkChannel : IDisposable
{
    private const int DefaultBufferSize = 8192;

    /// <summary>自动重连最小间隔（秒）。旧 UI 允许输入 0，但此处钳制为 1 以免形成忙循环。</summary>
    public const int MinReconnectIntervalSeconds = 1;
    public const int MaxReconnectIntervalSeconds = 120;
    /// <summary>TCP 客户端单次连接（含 SSL 握手）超时，避免不可达主机长时间挂起。</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    private readonly object _lock = new();
    // 每次 Stop 后重新 Start 时创建新的 CTS，避免取消状态无法复位。
    private volatile CancellationTokenSource _cts = new();
    private readonly List<ServerClient> _tcpClients = new();
    private readonly List<Task> _childTasks = new();
    private volatile bool _isRunning;
    private volatile string _status = "Stopped";

    private TcpListener? _listener;
    private TcpClient? _tcpClient;
    // TCP 为 NetworkStream，TCP SSL 为 SslStream，统一用 Stream 承载发送逻辑。
    private Stream? _tcpStream;
    private UdpClient? _udp;
    private IPEndPoint? _udpRemote;       // 启动时配置的目标地址
    private IPEndPoint? _udpLastRemote;   // 最近一次收到数据的来源
    private IPAddress[] _udpCandidates = Array.Empty<IPAddress>(); // DNS 多地址按地址族回退候选
    private int _udpCandidateIndex;

    private string? _host;
    private int _port;
    private TcpClientProtocol _protocol;
    private bool _autoReconnect;
    private int _reconnectIntervalSeconds = 5;
    private bool _stopped;
    private bool _disposed;

    private sealed class ServerClient(TcpClient client, IPEndPoint remote, string name, IPEndPoint? local)
    {
        public TcpClient Client { get; } = client;
        public IPEndPoint Remote { get; } = remote;
        public string Name { get; } = name;
        public IPEndPoint? Local { get; } = local;
    }

    public NetworkChannelKind Kind { get; }

    public bool IsRunning { get => _isRunning; private set => _isRunning = value; }

    public string Status { get => _status; private set => _status = value; }

    /// <summary>UDP 当前是否已有可回复的目标（显式目标或最近来源）。</summary>
    public bool HasUdpRemote => (_udpLastRemote ?? _udpRemote) is not null;

    public event EventHandler<NetworkReceiveEventArgs>? DataReceived;

    public event EventHandler<string>? StatusChanged;

    /// <summary>仅 TCP Server 触发：客户端连接或断开。</summary>
    public event EventHandler<NetworkConnectionEventArgs>? ConnectionChanged;

    public NetworkChannel(NetworkChannelKind kind)
    {
        Kind = kind;
    }

    /// <summary>保持旧调用语义：默认普通 TCP Client。</summary>
    public void StartTcpClient(string host, int port) =>
        StartTcpClient(host, port, TcpClientProtocol.Tcp, false, 5);

    /// <summary>
    /// 启动 TCP Client。支持 TCP / UDP / TCP SSL 三种协议，并可开启自动重连。
    /// autoReconnect 打开时首次连接失败不会抛出异常，而是转入后台按 interval 重试。
    /// </summary>
    public void StartTcpClient(
        string host,
        int port,
        TcpClientProtocol protocol = TcpClientProtocol.Tcp,
        bool autoReconnect = false,
        int reconnectIntervalSeconds = 5)
    {
        PrepareForStart();
        _host = host;
        _port = port;
        _protocol = protocol;
        _autoReconnect = autoReconnect;
        // 旧 UI 输入范围 0-120 秒，0 秒会导致 Task.Delay(0) 忙循环，钳制到至少 1 秒。
        _reconnectIntervalSeconds = Math.Clamp(
            reconnectIntervalSeconds,
            MinReconnectIntervalSeconds,
            MaxReconnectIntervalSeconds);

        if (protocol == TcpClientProtocol.Udp)
        {
            // UDP 无握手，同步建好本地套接字以保持 Start 返回后即可 Send 的既有语义。
            ConnectUdpClient();
            Start($"UDP → {FormatEndPoint(_udpRemote!)}", RunClient);
            return;
        }

        // TCP 连接（含 DNS/SSL 握手）改由后台主循环以 ConnectAsync + 超时执行，
        // 不在 UI 点击回调中同步阻塞；自动重连模式初始即显示 Reconnecting...。
        Start(autoReconnect ? "Reconnecting..." : "Connecting...", RunClient);
    }

    /// <summary>保持旧调用语义：监听全部 IPv4 地址。</summary>
    public void StartTcpServer(int port) => StartTcpServer("0.0.0.0", port);

    /// <summary>
    /// 启动 TCP Server，可指定本机监听 IP（0.0.0.0 / :: / 本机地址）。
    /// </summary>
    public void StartTcpServer(string localIp, int port)
    {
        PrepareForStart();
        var address = ParseBindAddress(localIp);
        var listener = new TcpListener(address, port);
        if (Equals(address, IPAddress.IPv6Any))
        {
            // Windows 上 IPv6 通配默认仅 IPv6，Linux/macOS 默认双栈；显式统一为双栈。
            try
            {
                listener.Server.DualMode = true;
            }
            catch (Exception ex) when (ex is SocketException or NotSupportedException or ObjectDisposedException)
            {
                listener.Stop();
                throw new NotSupportedException(
                    "Dual-stack TCP listening on [::] is not supported on this platform; use 0.0.0.0 or an explicit IP address.",
                    ex);
            }
        }
        // 显式要求独占端口，避免各平台 SO_REUSEADDR / SO_EXCLUSIVEADDRUSE 默认语义不一致。
        listener.ExclusiveAddressUse = true;
        listener.Start();
        lock (_lock)
            _listener = listener;
        Start($"Listening on {FormatAddress(address)}:{port}", AcceptTcpClients);
    }

    /// <summary>保持旧调用语义：监听全部 IPv4 地址并指定初始目标。</summary>
    public void StartUdp(int localPort, string remoteHost, int remotePort) =>
        StartUdp(localPort, "0.0.0.0", remoteHost, remotePort);

    /// <summary>
    /// 启动 UDP，可指定本机监听 IP。remoteHost 为空时不设置固定目标，
    /// 发送将回复最近一次收到数据的来源（对齐旧 UI 的 lastRemote 语义）。
    /// </summary>
    public void StartUdp(int localPort, string localIp, string? remoteHost, int remotePort)
    {
        PrepareForStart();
        var address = ParseBindAddress(localIp);
        var hasRemote = !string.IsNullOrWhiteSpace(remoteHost);
        var remoteFirst = hasRemote
            ? ResolveAddresses(remoteHost!).FirstOrDefault()
            : null;
        // 通配绑定优先双栈，以覆盖 IPv4/IPv6 目标；显式 0.0.0.0 且目标为 IPv4 时保持 IPv4 通配。
        var bindAddress = address;
        if (Equals(address, IPAddress.Any) || Equals(address, IPAddress.IPv6Any))
        {
            if (remoteFirst?.AddressFamily == AddressFamily.InterNetworkV6)
                bindAddress = IPAddress.IPv6Any;
            else if (remoteFirst?.AddressFamily == AddressFamily.InterNetwork && Equals(address, IPAddress.Any))
                bindAddress = IPAddress.Any;
        }
        var udp = CreateUdpSocket(bindAddress, localPort, out var dualMode);
        IPEndPoint? remote = null;
        IPAddress[] candidates = Array.Empty<IPAddress>();
        try
        {
            if (hasRemote)
                remote = SelectUdpRemoteEndPoint(
                    remoteHost!, remotePort, udp.Client.AddressFamily, dualMode, out candidates);
        }
        catch
        {
            udp.Dispose();
            throw;
        }
        lock (_lock)
        {
            _udp = udp;
            _udpRemote = remote;
            _udpCandidates = candidates;
            _udpCandidateIndex = 0;
            _udpLastRemote = null;
        }
        Start($"UDP {FormatAddress(address)}:{localPort}", ReceiveUdp);
    }

    /// <summary>旧 UI 的监听 IP 下拉框候选：通配地址 + 可绑定的本机单播地址。</summary>
    public static string[] GetLocalListenAddresses()
    {
        var list = new List<string> { "0.0.0.0", "::" };
        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            foreach (var address in host.AddressList)
                if (IsBindableLocalAddress(address))
                    list.Add(address.ToString());
        }
        catch
        {
            // 取不到本机地址时仍保留两个通配地址。
        }
        return list.Distinct().ToArray();
    }

    /// <summary>过滤通配、回环、组播、链路本地等不适合作为监听下拉候选的地址。</summary>
    private static bool IsBindableLocalAddress(IPAddress address) =>
        address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6
        && !address.Equals(IPAddress.Any)
        && !address.Equals(IPAddress.IPv6Any)
        && !address.Equals(IPAddress.Loopback)
        && !address.Equals(IPAddress.IPv6Loopback)
        && !address.Equals(IPAddress.None)
        && !address.Equals(IPAddress.IPv6None)
        && !address.IsIPv6Multicast
        && !address.IsIPv6LinkLocal
        && !address.IsIPv6SiteLocal;

    /// <summary>
    /// 文本/HEX 编码的统一入口，页面发送与 Lua 通用通道共用，避免两处语义漂移。
    /// </summary>
    public static byte[] EncodeText(string text, bool hex) =>
        hex ? HexCodec.Parse(text) : Global.GetEncoding().GetBytes(text);

    /// <summary>
    /// 发送数据。UDP 可通过 remote 指定本次目标，对齐旧 UI 的
    /// apiSend("udp-server", nil, {from="ip:port",data=...}) 用法。
    /// 未指定目标时使用最近一次收到数据的来源，仍没有则使用启动时配置的目标。
    /// </summary>
    public void Send(byte[] data, IPEndPoint? remote = null)
    {
        Stream? stream = null;
        UdpClient? udp = null;
        IPEndPoint? target = null;
        ServerClient[]? clients = null;
        IPAddress[] candidates = Array.Empty<IPAddress>();
        var useRemoteCandidates = false;
        lock (_lock)
        {
            if (!IsRunning || _stopped || _disposed)
                throw new InvalidOperationException("Network channel is not running");

            switch (Kind)
            {
                case NetworkChannelKind.TcpClient:
                    if (_protocol == TcpClientProtocol.Udp)
                    {
                        udp = _udp;
                        useRemoteCandidates = remote is null && _udpLastRemote is null;
                        target = remote ?? _udpLastRemote ?? _udpRemote;
                        if (useRemoteCandidates) candidates = _udpCandidates;
                    }
                    else stream = _tcpStream;
                    break;
                case NetworkChannelKind.TcpServer:
                    clients = _tcpClients.ToArray();
                    break;
                case NetworkChannelKind.Udp:
                    udp = _udp;
                    useRemoteCandidates = remote is null && _udpLastRemote is null;
                    target = remote ?? _udpLastRemote ?? _udpRemote;
                    if (useRemoteCandidates) candidates = _udpCandidates;
                    break;
            }
        }
        // 使用锁内取得的局部引用在锁外写，避免与传输重建/释放竞争；IO 异常不会误伤新流。
        try
        {
            if (stream != null)
                stream.Write(data, 0, data.Length);
            else if (udp != null && target != null)
                SendUdpWithFallback(udp, data, target, useRemoteCandidates ? candidates : Array.Empty<IPAddress>());
            else if (clients != null)
                foreach (var client in clients)
                    try { client.Client.GetStream().Write(data, 0, data.Length); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
                    {
                        if (IsRunning && !_stopped)
                            SetStatus($"Error: {ex.Message}");
                    }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            // 发送期间传输被关闭或重建：上报状态以便页面显示错误，而非静默吞掉。
            if (IsRunning && !_stopped)
                SetStatus($"Error: {ex.Message}");
        }
    }

    public void SendText(string text, bool hex) => Send(EncodeText(text, hex));

    /// <summary>
    /// 解析 Lua 通用通道传入的 "ip:port" / "[ipv6]:port" 目标地址。
    /// </summary>
    public static bool TryParseEndPoint(string? address, out IPEndPoint? endpoint)
    {
        endpoint = null;
        if (string.IsNullOrWhiteSpace(address)) return false;
        var text = address.Trim();
        string host;
        string portText;
        if (text.StartsWith('['))
        {
            var end = text.IndexOf(']');
            if (end <= 0 || end + 1 >= text.Length || text[end + 1] != ':') return false;
            host = text[1..end];
            portText = text[(end + 2)..];
        }
        else
        {
            var idx = text.LastIndexOf(':');
            if (idx <= 0) return false;
            host = text[..idx];
            portText = text[(idx + 1)..];
        }
        if (!IPAddress.TryParse(host, out var ip) || !ushort.TryParse(portText, out var port))
            return false;
        endpoint = new IPEndPoint(ip, port);
        return true;
    }

    /// <summary>
    /// 主动停止通道。对齐旧 UI TcpLocalPage.StopServer：关闭监听与客户端前，
    /// 逐客户端同步触发 disconnected（页面侧订阅后写入主数据区并转发 Lua tcp-server 事件）。
    /// 可重复调用；与 ReceiveOne 的 finally 去重，保证每个客户端只发一次 disconnected。
    /// </summary>
    public void Stop()
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            if (_stopped) return;
            _stopped = true;
            IsRunning = false;
            cts = _cts;
        }

        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        TcpListener? listener;
        lock (_lock)
            listener = _listener;
        try { listener?.Stop(); } catch { }
        DisconnectServerClients();
        CloseClientTransport();

        WaitForTasks();
        // accept 循环在取消前可能刚接入客户端，补发一次 disconnected。
        DisconnectServerClients();
        // 主动停止只把正常终态写为 Stopped；后台记录的 Error 原因必须保留。
        if (!Status.StartsWith("Error:", StringComparison.Ordinal))
            SetStatus("Stopped");
    }

    /// <summary>等待主循环与所有已跟踪的客户端读任务退出，避免 Dispose 与进行中的 Accept/Receive 竞争。</summary>
    private void WaitForTasks()
    {
        Task? receive;
        Task[] children;
        lock (_lock)
        {
            receive = _receiveTask;
            children = _childTasks.ToArray();
        }
        try { receive?.Wait(TimeSpan.FromSeconds(2)); } catch { }
        foreach (var task in children)
            try { task.Wait(TimeSpan.FromSeconds(2)); } catch { }
    }

    private void DisconnectServerClients()
    {
        ServerClient[] clients;
        lock (_lock)
        {
            clients = _tcpClients.ToArray();
            _tcpClients.Clear();
        }
        // 事件在锁外触发，避免Lua回调调用Send时重入死锁。
        foreach (var client in clients)
        {
            try { ConnectionChanged?.Invoke(this, new NetworkConnectionEventArgs(false, client.Remote, client.Name)); }
            catch { }
            try { client.Client.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
        WaitForTasks();
        _cts.Dispose();
    }

    private Task? _receiveTask;

    /// <summary>
    /// 校验并准备一次新的启动：Dispose 后不可再启动；Stop 后复位停止标记并更换 CTS，
    /// 使缓存了页面/通道实例的调用方（如 MainPage 缓存 NetworkPage）可以直接再次 Start。
    /// </summary>
    private void PrepareForStart()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NetworkChannel));
        lock (_lock)
        {
            if (IsRunning) throw new InvalidOperationException("Network channel is already running");
            if (_stopped)
            {
                _stopped = false;
                var previous = _cts;
                _cts = new CancellationTokenSource();
                _receiveTask = null;
                _childTasks.Clear();
                previous.Dispose();
            }
        }
    }

    private void Start(string status, Func<Task> loop)
    {
        IsRunning = true;
        SetStatus(status);
        _receiveTask = Task.Run(async () =>
        {
            try { await loop(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { SetStatus($"Error: {ex.Message}"); }
            finally
            {
                IsRunning = false;
                // 异常终态保留 Error 原因；只有正常结束或主动停止才回到 Stopped。
                if (!Status.StartsWith("Error:", StringComparison.Ordinal))
                    SetStatus("Stopped");
            }
        });
    }

    private void SetStatus(string status)
    {
        Status = status;
        StatusChanged?.Invoke(this, status);
    }

    private bool IsClientTransportConnected
    {
        get
        {
            lock (_lock)
                return _protocol == TcpClientProtocol.Udp
                    ? _udp != null
                    : _tcpStream != null && _tcpClient != null;
        }
    }

    /// <summary>建立 UDP Client 传输层（临时本地端口，目标为配置远端）。</summary>
    private void ConnectUdpClient()
    {
        CloseClientTransport();
        var first = ResolveAddresses(_host!).FirstOrDefault();
        var bindAddress = first?.AddressFamily == AddressFamily.InterNetworkV6
            ? IPAddress.IPv6Any
            : IPAddress.Any;
        UdpClient udp;
        bool dualMode;
        try
        {
            udp = CreateUdpSocket(bindAddress, 0, out dualMode);
        }
        catch (NotSupportedException) when (Equals(bindAddress, IPAddress.IPv6Any))
        {
            // 双栈不可用但目标为 IPv6：回退 IPv6-only 套接字，仍可到达 IPv6 目标。
            udp = new UdpClient(AddressFamily.InterNetworkV6);
            dualMode = false;
        }
        IPEndPoint remote;
        IPAddress[] candidates;
        try
        {
            remote = SelectUdpRemoteEndPoint(
                _host!, _port, udp.Client.AddressFamily, dualMode, out candidates);
        }
        catch
        {
            udp.Dispose();
            throw;
        }
        lock (_lock)
        {
            if (_stopped || _disposed || _cts.IsCancellationRequested)
            {
                udp.Dispose();
                throw new OperationCanceledException();
            }
            _udp = udp;
            _udpRemote = remote;
            _udpCandidates = candidates;
            _udpCandidateIndex = 0;
            _udpLastRemote = null;
        }
    }

    private async Task ConnectClientAsync(CancellationToken ct)
    {
        if (_protocol == TcpClientProtocol.Udp)
        {
            ConnectUdpClient();
            return;
        }
        await ConnectTcpClientAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 异步建立 TCP/TCP SSL 传输层，连接与握手共享 ConnectTimeout 并受外层取消令牌控制。
    /// SSL 仅启用加密，不校验服务端证书（与旧 UI 行为一致）。
    /// </summary>
    private async Task ConnectTcpClientAsync(CancellationToken ct)
    {
        CloseClientTransport();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ConnectTimeout);
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(_host!, _port, timeoutCts.Token).ConfigureAwait(false);

            Stream stream = client.GetStream();
            if (_protocol == TcpClientProtocol.TcpSsl)
            {
                var ssl = new SslStream(
                    stream,
                    false,
                    (_, _, _, _) => true, // 风险：接受任意证书，仅获得链路加密，无法防中间人。
                    null);
                try
                {
                    await ssl.AuthenticateAsClientAsync(
                        new SslClientAuthenticationOptions { TargetHost = _host! },
                        timeoutCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    ssl.Dispose();
                    client.Dispose();
                    throw;
                }
                stream = ssl;
            }
            lock (_lock)
            {
                if (_stopped || _disposed || ct.IsCancellationRequested)
                {
                    stream.Dispose();
                    client.Dispose();
                    throw new OperationCanceledException(ct);
                }
                _tcpClient = client;
                _tcpStream = stream;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException(
                $"Connect to {_host}:{_port} timed out after {ConnectTimeout.TotalSeconds:F0}s");
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private void CloseClientTransport()
    {
        Stream? stream;
        TcpClient? client;
        UdpClient? udp;
        lock (_lock)
        {
            stream = _tcpStream;
            client = _tcpClient;
            udp = _udp;
            _tcpStream = null;
            _tcpClient = null;
            _udp = null;
        }
        // 先摘除引用再释放，避免误关锁外刚建立的新流。
        try { stream?.Dispose(); } catch { }
        try { client?.Dispose(); } catch { }
        try { udp?.Dispose(); } catch { }
    }

    /// <summary>Client 主循环：收数据直到断开；开启自动重连时按间隔重连。</summary>
    private async Task RunClient()
    {
        var cts = _cts;
        while (IsRunning && !cts.IsCancellationRequested)
        {
            if (!IsClientTransportConnected)
            {
                try
                {
                    await ConnectClientAsync(cts.Token).ConfigureAwait(false);
                    SetStatus("Connected");
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    CloseClientTransport();
                    if (!_autoReconnect)
                    {
                        SetStatus($"Error: {ex.Message}");
                        break;
                    }
                    SetStatus("Reconnecting...");
                }
            }

            if (!IsClientTransportConnected)
            {
                if (!_autoReconnect) break;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(_reconnectIntervalSeconds), cts.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                continue;
            }

            try
            {
                if (_protocol == TcpClientProtocol.Udp)
                    await ReceiveUdp().ConfigureAwait(false);
                else
                    await ReceiveTcp().ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { SetStatus($"Error: {ex.Message}"); }

            CloseClientTransport();
            if (!_autoReconnect) break;
            SetStatus("Reconnecting...");
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(_reconnectIntervalSeconds), cts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task AcceptTcpClients()
    {
        var cts = _cts;
        while (IsRunning && !cts.IsCancellationRequested)
        {
            TcpListener? listener;
            lock (_lock)
            {
                listener = _listener;
                if (_stopped || _disposed || listener == null) break;
            }
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cts.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }

            IPEndPoint remote;
            string name;
            IPEndPoint? local;
            try
            {
                remote = (IPEndPoint)client.Client.RemoteEndPoint!;
                local = client.Client.LocalEndPoint as IPEndPoint;
                name = FormatClientName(client);
            }
            catch
            {
                client.Dispose();
                continue;
            }

            var entry = new ServerClient(client, remote, name, local);
            lock (_lock)
            {
                if (_stopped || _disposed)
                {
                    client.Dispose();
                    break;
                }
                _tcpClients.Add(entry);
            }
            SetStatus($"Connected: {remote}");
            ConnectionChanged?.Invoke(this, new NetworkConnectionEventArgs(true, remote, name));
            var task = Task.Run(() => ReceiveOne(entry));
            lock (_lock)
                _childTasks.Add(task);
            _ = task.ContinueWith(_ =>
            {
                lock (_lock) _childTasks.Remove(task);
            }, TaskScheduler.Default);
        }
    }

    private void ReceiveOne(ServerClient entry)
    {
        var cts = _cts;
        try
        {
            var stream = entry.Client.GetStream();
            var buffer = new byte[DefaultBufferSize];
            while (IsRunning && !cts.IsCancellationRequested)
            {
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                DataReceived?.Invoke(this, new NetworkReceiveEventArgs(buffer.Take(read).ToArray(), entry.Remote, entry.Local));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { SetStatus($"Error: {ex.Message}"); }
        finally
        {
            // 仅当客户端仍在列表时才由本路径发 disconnected；主动 Stop/Dispose 已发过则不重复。
            bool raiseDisconnected;
            lock (_lock)
                raiseDisconnected = _tcpClients.Remove(entry);
            try { entry.Client.Dispose(); } catch { }
            if (raiseDisconnected)
                ConnectionChanged?.Invoke(this, new NetworkConnectionEventArgs(false, entry.Remote, entry.Name));
        }
    }

    private async Task ReceiveTcp()
    {
        Stream? stream;
        TcpClient? client;
        lock (_lock)
        {
            stream = _tcpStream;
            client = _tcpClient;
        }
        if (stream == null || client == null) return;
        var cts = _cts;
        var buffer = new byte[DefaultBufferSize];
        var remote = (IPEndPoint)client.Client.RemoteEndPoint!;
        var local = client.Client.LocalEndPoint as IPEndPoint;
        while (IsRunning && !cts.IsCancellationRequested)
        {
            var read = await stream.ReadAsync(buffer, cts.Token);
            if (read == 0) break;
            DataReceived?.Invoke(this, new NetworkReceiveEventArgs(buffer.Take(read).ToArray(), remote, local));
        }
    }

    private async Task ReceiveUdp()
    {
        UdpClient? udp;
        lock (_lock)
            udp = _udp;
        if (udp == null) return;
        var cts = _cts;
        var local = udp.Client.LocalEndPoint as IPEndPoint;
        while (IsRunning && !cts.IsCancellationRequested)
        {
            var result = await udp.ReceiveAsync(cts.Token);
            // 记录最近来源，供未指定目标的回复使用。
            lock (_lock)
                _udpLastRemote = result.RemoteEndPoint;
            DataReceived?.Invoke(this, new NetworkReceiveEventArgs(result.Buffer, result.RemoteEndPoint, local));
        }
    }

    private static IPAddress ParseBindAddress(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return IPAddress.Any;
        var text = ip.Trim();
        return IPAddress.TryParse(text, out var parsed) ? parsed : Resolve(text, 0).Address;
    }

    private static string FormatAddress(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();

    private static string FormatEndPoint(IPEndPoint endpoint) =>
        endpoint.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{endpoint.Address}]:{endpoint.Port}"
            : $"{endpoint.Address}:{endpoint.Port}";

    private static string FormatClientName(TcpClient client)
    {
        var remote = (IPEndPoint)client.Client.RemoteEndPoint!;
        var local = (IPEndPoint)client.Client.LocalEndPoint!;
        return $"{FormatEndPoint(remote)} → {FormatEndPoint(local)}";
    }

    private static IPEndPoint Resolve(string host, int port) =>
        new(ResolveAddresses(host).FirstOrDefault()
            ?? throw new SocketException((int)SocketError.HostNotFound), port);

    /// <summary>解析主机的全部 IPv4/IPv6 地址，保持 DNS 返回顺序供多地址回退。</summary>
    public static IPAddress[] ResolveAddresses(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return Array.Empty<IPAddress>();
        var text = host.Trim();
        if (IPAddress.TryParse(text, out var literal))
            return literal.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6
                ? new[] { literal }
                : Array.Empty<IPAddress>();
        try
        {
            return Dns.GetHostAddresses(text)
                .Where(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                .Distinct()
                .ToArray();
        }
        catch (SocketException)
        {
            return Array.Empty<IPAddress>();
        }
    }

    /// <summary>创建 UDP 套接字：通配地址优先双栈，不支持时按地址族回退或明确提示。</summary>
    private static UdpClient CreateUdpSocket(IPAddress bindAddress, int port, out bool dualMode)
    {
        if (Equals(bindAddress, IPAddress.Any) || Equals(bindAddress, IPAddress.IPv6Any))
        {
            var udp = new UdpClient(AddressFamily.InterNetworkV6);
            try
            {
                udp.Client.DualMode = true;
                udp.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
                dualMode = true;
                return udp;
            }
            catch (Exception ex) when (ex is SocketException or NotSupportedException or ObjectDisposedException)
            {
                udp.Dispose();
                if (Equals(bindAddress, IPAddress.IPv6Any))
                    throw new NotSupportedException(
                        "Dual-stack UDP listening on [::] is not supported on this platform; use 0.0.0.0 or an explicit IP address.",
                        ex);
            }
            dualMode = false;
            return new UdpClient(new IPEndPoint(IPAddress.Any, port));
        }
        dualMode = false;
        return new UdpClient(new IPEndPoint(bindAddress, port));
    }

    /// <summary>按本地 UDP 套接字地址族从 DNS 多地址中挑选兼容目标；双栈套接字接受 IPv4/IPv6。</summary>
    private static IPEndPoint SelectUdpRemoteEndPoint(
        string host, int port, AddressFamily localFamily, bool dualMode, out IPAddress[] candidates)
    {
        var addresses = ResolveAddresses(host);
        if (addresses.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);
        candidates = dualMode
            ? addresses
            : addresses.Where(a => a.AddressFamily == localFamily).ToArray();
        if (candidates.Length == 0)
            throw new InvalidOperationException(
                $"No {localFamily} address resolved for UDP remote '{host}' " +
                $"(resolved: {string.Join(", ", addresses.Select(FormatAddress))})");
        return new IPEndPoint(candidates[0], port);
    }

    /// <summary>配置目标含多个 DNS 地址时，发送按地址族依次回退尝试。</summary>
    private void SendUdpWithFallback(UdpClient udp, byte[] data, IPEndPoint target, IPAddress[] candidates)
    {
        if (candidates.Length <= 1)
        {
            udp.Send(data, data.Length, target);
            return;
        }
        int startIndex;
        lock (_lock) startIndex = _udpCandidateIndex % candidates.Length;
        SocketException? lastError = null;
        for (var i = 0; i < candidates.Length; i++)
        {
            var index = (startIndex + i) % candidates.Length;
            try
            {
                udp.Send(data, data.Length, new IPEndPoint(candidates[index], target.Port));
                lock (_lock) _udpCandidateIndex = (index + 1) % candidates.Length;
                return;
            }
            catch (SocketException ex)
            {
                lastError = ex;
            }
        }
        throw lastError!;
    }
}
