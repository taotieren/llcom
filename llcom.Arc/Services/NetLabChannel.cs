using System.Net.WebSockets;
using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Tools;
using Newtonsoft.Json.Linq;

namespace Llcom.Arc.Services;

/// <summary>
/// 旧 UI tcpTest.xaml 的六个公网服务器类型。
/// 前三台走 gps.openluat.com（IPv4），后三台走 netlab.luatos.org（支持 IPv6 / TLS）。
/// </summary>
public enum NetLabServerKind
{
    Tcp,
    TcpSsl,
    Udp,
    TcpIpv6,
    UdpIpv6,
    TlsIpv6,
}

public sealed record NetLabServerOption(
    NetLabServerKind Kind,
    string DisplayType,
    string RequestType,
    bool Ipv6,
    string LabelKey,
    string LabelFallback,
    string Endpoint);

public static class NetLabServerOptions
{
    /// <summary>顺序与旧 UI tcpTest.xaml 的两行三列按钮一一对应。</summary>
    public static IReadOnlyList<NetLabServerOption> All { get; } = new[]
    {
        new NetLabServerOption(NetLabServerKind.Tcp, "tcp", "tcp", false,
            "CreateTcpButton", "Test TCP", NetLabProtocol.LegacyEndpoint),
        new NetLabServerOption(NetLabServerKind.TcpSsl, "ssl", "ssl-tcp", false,
            "CreateTcpSSLButton", "Test TCP SSL", NetLabProtocol.LegacyEndpoint),
        new NetLabServerOption(NetLabServerKind.Udp, "udp", "udp", false,
            "CreateUdpButton", "Test UDP", NetLabProtocol.LegacyEndpoint),
        new NetLabServerOption(NetLabServerKind.TcpIpv6, "tcp", "tcp", true,
            "CreateTcpIpv6Button", "Test TCP (ipv6)", NetLabProtocol.Ipv6Endpoint),
        new NetLabServerOption(NetLabServerKind.UdpIpv6, "udp", "udp", true,
            "CreateUdpIpv6Button", "Test UDP (ipv6)", NetLabProtocol.Ipv6Endpoint),
        new NetLabServerOption(NetLabServerKind.TlsIpv6, "tls", "tls", true,
            "CreateTlsIpv6Button", "Test TLS (ipv6)", NetLabProtocol.Ipv6Endpoint),
    };

    public static NetLabServerOption Get(NetLabServerKind kind) =>
        All.FirstOrDefault(o => o.Kind == kind)
        ?? throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown NetLab server kind");
}

public enum NetLabEventKind
{
    Port,
    PortClosed,
    ClientConnected,
    ClientDisconnected,
    Data,
    Error,
    Unknown,
}

/// <summary>服务端推送帧的解析结果（纯数据，不依赖网络）。</summary>
public sealed record NetLabEvent(
    NetLabEventKind Kind,
    string? Action,
    bool Ipv6,
    string? Type = null,
    string? Port = null,
    string? Client = null,
    string? Address = null,
    string? Data = null,
    bool Hex = false,
    string? Message = null)
{
    public bool TryDecodeData(Encoding encoding, out byte[] bytes)
    {
        if (Data is null)
        {
            bytes = Array.Empty<byte>();
            return false;
        }
        try
        {
            bytes = Hex ? HexCodec.Parse(Data) : encoding.GetBytes(Data);
            return true;
        }
        catch
        {
            bytes = Array.Empty<byte>();
            return false;
        }
    }
}

/// <summary>
/// 旧 UI tcpTest.xaml.cs 的 JSON 协议与地址规则的纯逻辑部分，便于不依赖公网做单元测试。
/// </summary>
public static class NetLabProtocol
{
    public const string ChannelName = "netlab";
    public const string LegacyEndpoint = "wss://gps.openluat.com/netlab/ws/netlab";
    public const string Ipv6Endpoint = "wss://netlab.luatos.org/ws/netlab";
    public const string LoadingAddress = "loading...";
    public const string NoIpv6Address = "not support ipv6";
    public const string LegacyIPv4Host = "115.120.239.161";
    public const string LegacyIPv6Host = "152.70.80.204";
    public const string LegacyIPv6Address = "2603:c023:1:5fcc:c028:8ed:49a7:6e08";
    public const int HeartbeatMilliseconds = 30000;
    public const string Heartbeat = "{}";

    public static string BuildNewPort(string type) =>
        new JObject { ["action"] = "newp", ["type"] = type }.ToString(Newtonsoft.Json.Formatting.None);

    public static string BuildSend(string data, bool hex, string? client) =>
        new JObject
        {
            ["action"] = "sendc",
            ["data"] = data,
            ["hex"] = hex,
            ["client"] = client ?? "",
        }.ToString(Newtonsoft.Json.Formatting.None);

    public static string BuildCloseClient(string? client) =>
        new JObject { ["action"] = "closec", ["client"] = client ?? "" }.ToString(Newtonsoft.Json.Formatting.None);

    /// <summary>按旧 UI 的 ipv6 分支格式化 IPv4 / IPv6 展示地址。</summary>
    public static (string Address, string AddressV6) FormatAddresses(string portType, string? port, bool ipv6)
    {
        var type = string.IsNullOrWhiteSpace(portType) ? "tcp" : portType;
        var number = int.TryParse(port, out var parsed) && parsed is > 0 and <= 65535
            ? parsed.ToString()
            : "0";
        return ipv6
            ? ($"{type}://{LegacyIPv6Host}:{number}",
               $"{type}://[{LegacyIPv6Address}]:{number}")
            : ($"{type}://{LegacyIPv4Host}:{number}", NoIpv6Address);
    }

    /// <summary>解析服务端 JSON；非法或未知帧返回 null / Unknown，不抛异常。</summary>
    public static NetLabEvent? ParseEvent(
        string raw,
        bool ipv6,
        Encoding? encoding = null,
        string? fallbackType = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            if (JObject.Parse(raw) is not { } o) return null;
            var action = (string?)o["action"];
            var kind = action switch
            {
                "port" => NetLabEventKind.Port,
                "port_closed" => NetLabEventKind.PortClosed,
                "client" or "connected" => NetLabEventKind.ClientConnected,
                "closed" => NetLabEventKind.ClientDisconnected,
                "data" => NetLabEventKind.Data,
                "error" => NetLabEventKind.Error,
                _ => NetLabEventKind.Unknown,
            };
            return new NetLabEvent(
                kind,
                action,
                ipv6,
                Type: (string?)o["type"] ?? (kind == NetLabEventKind.Port ? fallbackType : null),
                Port: (string?)o["port"],
                Client: (string?)o["client"],
                Address: (string?)o["addr"],
                Data: (string?)o["data"],
                Hex: (bool?)o["hex"] ?? false,
                Message: (string?)o["msg"]);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// NetLab 公网中继客户端：使用 .NET 内置 ClientWebSocket 连接旧 UI 的两台中继服务器，
/// 申请公网 TCP/UDP/TCP SSL/TLS 端口、维护客户端列表、收发数据并注册 Lua `netlab` 通用通道。
/// 所有网络异常都转成状态提示，不向 UI 抛出。
/// </summary>
public sealed class NetLabChannel : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly object _clientsLock = new();
    private readonly List<string> _clients = new();
    private readonly bool _registerLua;
    private volatile bool _isConnected;
    private volatile string _status = "Stopped";
    private Timer? _heartbeat;
    private ClientWebSocket? _activeSocket;
    private CancellationTokenSource? _receiveCts;
    private Task? _receiveTask;

    private NetLabChannel(bool registerLua)
    {
        _registerLua = registerLua;
        if (!registerLua) return;

        // 对齐旧 UI tcpTest.xaml.cs:103-115：apiSend("netlab", nil, {client=..., data=...})
        LuaApis.SendChannelsRegister(NetLabProtocol.ChannelName, (data, table) =>
        {
            if (!IsConnected || table is null) return false;
            var payload = data ?? LuaApis.ToBytes(table["data"]);
            var client = table["client"] as string;
            if (payload.Length == 0 || string.IsNullOrEmpty(client)) return false;
            // 旧 UI 用 Byte2Hex 转成十六进制字符串并以 hex=true 发送。
            return Send(Global.Byte2Hex(payload), true, client);
        });
    }

    /// <summary>进程内共享实例，构造时注册 Lua 通用通道。</summary>
    public static NetLabChannel Shared { get; } = new(true);

    /// <summary>创建独立实例供测试使用，不覆盖全局 Lua 通道。</summary>
    public static NetLabChannel Create() => new(false);

    public bool IsConnected { get => _isConnected; private set => _isConnected = value; }
    public string Status { get => _status; private set => _status = value; }
    public string Address { get; private set; } = NetLabProtocol.LoadingAddress;
    public string AddressV6 { get; private set; } = NetLabProtocol.LoadingAddress;
    public string ConnectionType { get; private set; } = "unknown";

    public IReadOnlyList<string> Clients
    {
        get { lock (_clientsLock) return _clients.ToArray(); }
    }

    public event EventHandler<string>? StatusChanged;
    public event EventHandler? StateChanged;
    public event EventHandler<NetLabEvent>? EventReceived;

    public async Task<bool> ConnectAsync(NetLabServerKind kind, CancellationToken cancellationToken = default)
    {
        NetLabServerOption option;
        try
        {
            option = NetLabServerOptions.Get(kind);
        }
        catch (Exception ex)
        {
            SetStatus($"Create failed: {ex.Message}");
            ShowLog($"📢 Create failed :{ex.Message}");
            return false;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        ClientWebSocket? socket = null;
        CancellationTokenSource? receiveCts = null;
        try
        {
            StopHeartbeat();
            var previous = _activeSocket;
            _activeSocket = null;
            _receiveCts?.Cancel();
            _receiveCts = null; // 由对应 ReceiveLoopAsync 在 finally 中 Dispose
            _receiveTask = null;
            await CloseSocketAsync(previous).ConfigureAwait(false);

            IsConnected = false;
            ClearClients();
            Address = NetLabProtocol.LoadingAddress;
            AddressV6 = NetLabProtocol.LoadingAddress;
            ConnectionType = option.DisplayType;
            SetStatus("Connecting...");
            NotifyState();

            socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(ConnectTimeout);
            await socket.ConnectAsync(new Uri(option.Endpoint), connectCts.Token).ConfigureAwait(false);
            await SendTextAsync(socket, NetLabProtocol.BuildNewPort(option.RequestType), cancellationToken)
                .ConfigureAwait(false);

            receiveCts = new CancellationTokenSource();
            _activeSocket = socket;
            _receiveCts = receiveCts;
            IsConnected = true;
            SetStatus("Connected (requesting port...)");
            StartHeartbeat();
            NotifyState();
            _receiveTask = ReceiveLoopAsync(socket, receiveCts, option.Ipv6);
            return true;
        }
        catch (Exception ex)
        {
            StopHeartbeat();
            await CloseSocketAsync(socket).ConfigureAwait(false);
            IsConnected = false;
            _activeSocket = null;
            _receiveCts = null;
            SetStatus($"Create failed: {ex.Message}");
            ShowLog($"📢 Create failed :{ex.Message}");
            NotifyState();
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        Task? receiveTask;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            StopHeartbeat();
            var socket = _activeSocket;
            _activeSocket = null;
            _receiveCts?.Cancel();
            _receiveCts = null; // 由 ReceiveLoopAsync 在 finally 中 Dispose
            receiveTask = _receiveTask;
            _receiveTask = null;
            IsConnected = false;
            Address = NetLabProtocol.LoadingAddress;
            AddressV6 = NetLabProtocol.LoadingAddress;
            ConnectionType = "unknown";
            ClearClients();
            await CloseSocketAsync(socket).ConfigureAwait(false);
            SetStatus("Disconnected");
            ShowLog("📢 Server closed.");
            NotifyState();
        }
        finally
        {
            _gate.Release(); // 必须在等待接收循环前释放，避免 ReceiveLoopAsync 的 finally 等待 _gate 死锁
        }
        if (receiveTask != null)
        {
            try { await receiveTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
        }
    }

    public bool Send(string data, bool isHex, string? client)
    {
        var socket = _activeSocket;
        if (!IsConnected || socket is null || socket.State != WebSocketState.Open || string.IsNullOrEmpty(client))
        {
            SetStatus("sent error: not connected");
            ShowLog("sent error: not connected");
            return false;
        }
        try
        {
            byte[] payload;
            if (isHex)
            {
                payload = HexCodec.Parse(data);
            }
            else
            {
                payload = Global.GetEncoding().GetBytes(data ?? "");
            }
            SendTextAsync(socket, NetLabProtocol.BuildSend(data ?? "", isHex, client), CancellationToken.None)
                .GetAwaiter().GetResult();
            ShowLogAndData($" ← send to [{client}]", payload, true);
            return true;
        }
        catch (Exception ex)
        {
            SetStatus($"sent error: {ex.Message}");
            ShowLog($"sent error: {ex.Message}");
            return false;
        }
    }

    public bool KickClient(string? client)
    {
        var socket = _activeSocket;
        if (!IsConnected || socket is null || socket.State != WebSocketState.Open || string.IsNullOrEmpty(client))
        {
            SetStatus("kick error: not connected");
            return false;
        }
        try
        {
            SendTextAsync(socket, NetLabProtocol.BuildCloseClient(client), CancellationToken.None)
                .GetAwaiter().GetResult();
            return true;
        }
        catch (Exception ex)
        {
            SetStatus($"kick error: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 处理一帧服务端推送（同时供接收循环与协议状态机测试使用）。
    /// </summary>
    public void ProcessIncomingMessage(string raw, bool ipv6)
    {
        var ev = NetLabProtocol.ParseEvent(raw, ipv6, Global.GetEncoding(), ConnectionType);
        if (ev is null) return;

        switch (ev.Kind)
        {
            case NetLabEventKind.Port:
                ConnectionType = ev.Type ?? ConnectionType;
                (Address, AddressV6) = NetLabProtocol.FormatAddresses(ConnectionType, ev.Port, ipv6);
                SetStatus($"Connected: {Address}");
                ShowLog($"📢 Created a {ConnectionType} server.");
                break;
            case NetLabEventKind.PortClosed:
                Address = NetLabProtocol.LoadingAddress;
                AddressV6 = NetLabProtocol.LoadingAddress;
                ClearClients();
                SetStatus("Server closed");
                ShowLog("📢 Server closed.");
                break;
            case NetLabEventKind.ClientConnected:
                if (!string.IsNullOrEmpty(ev.Client)) AddClient(ev.Client!);
                ShowLog($"✔ [{ev.Client}]{ev.Address} connected.");
                LuaApis.SendChannelsReceived(NetLabProtocol.ChannelName,
                    new { client = "connected", data = ev.Client ?? "" });
                break;
            case NetLabEventKind.ClientDisconnected:
                if (!string.IsNullOrEmpty(ev.Client)) RemoveClient(ev.Client!);
                ShowLog($"❌ [{ev.Client}] disconnected.");
                LuaApis.SendChannelsReceived(NetLabProtocol.ChannelName,
                    new { client = "disconnected", data = ev.Client ?? "" });
                break;
            case NetLabEventKind.Data:
                if (ev.TryDecodeData(Global.GetEncoding(), out var payload))
                {
                    ShowLogAndData($" → receive from [{ev.Client}]", payload, false);
                    LuaApis.SendChannelsReceived(NetLabProtocol.ChannelName,
                        new { client = ev.Client ?? "", data = payload });
                }
                else
                {
                    ShowLog($"❔ invalid data frame from [{ev.Client}]");
                }
                break;
            case NetLabEventKind.Error:
                SetStatus($"Error: {ev.Message}");
                ShowLog($"❔ error:{ev.Message}");
                break;
        }

        EventReceived?.Invoke(this, ev);
        NotifyState();
    }

    public void Dispose()
    {
        StopHeartbeat();
        try { DisconnectAsync().GetAwaiter().GetResult(); } catch { }
        // 等待所有可能仍在 _gate.WaitAsync / _sendGate.WaitAsync 的收尾任务退出后再释放信号量。
        Task? receiveTask;
        try
        {
            if (_gate.Wait(TimeSpan.FromSeconds(3)))
            {
                try { receiveTask = _receiveTask; _receiveTask = null; }
                finally { _gate.Release(); }
                if (receiveTask != null)
                    try { receiveTask.Wait(TimeSpan.FromSeconds(3)); } catch { }
            }
        }
        catch { }
        // 等待任何在途发送退出，避免释放 _sendGate 时其 finally 触发 ObjectDisposedException。
        try
        {
            if (_sendGate.Wait(TimeSpan.FromSeconds(3)))
                _sendGate.Release();
        }
        catch { }
        _gate.Dispose();
        _sendGate.Dispose();
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationTokenSource cts, bool ipv6)
    {
        var buffer = new byte[8192];
        var text = new StringBuilder();
        try
        {
            while (!cts.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result;
                try
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await CloseSocketAsync(socket).ConfigureAwait(false);
                    break;
                }
                if (result.MessageType == WebSocketMessageType.Text)
                {
                    text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                    if (result.EndOfMessage)
                    {
                        var raw = text.ToString();
                        text.Clear();
                        ProcessIncomingMessage(raw, ipv6);
                    }
                }
                else
                {
                    text.Clear();
                }
            }
        }
        finally
        {
            // 断线复位不依赖短超时抢 _gate：_gate 可能被正在进行的 ConnectAsync/DisconnectAsync
            // 长时间占用，抢锁失败会让 IsConnected/地址/客户端列表残留旧值。
            // 用 CAS 仅当 _activeSocket 仍是本 socket 时原子摘除并复位状态，
            // 既保证无条件复位，又不会覆盖新连接或主动断开已建立的状态。
            var previous = Interlocked.CompareExchange(ref _activeSocket, null, socket);
            if (ReferenceEquals(previous, socket))
            {
                StopHeartbeat();
                _receiveCts = null;
                IsConnected = false;
                Address = NetLabProtocol.LoadingAddress;
                AddressV6 = NetLabProtocol.LoadingAddress;
                ClearClients();
                SetStatus("Disconnected");
                ShowLog("📢 Server closed.");
                NotifyState();
            }
            cts.Dispose();
        }
    }

    private void StartHeartbeat()
    {
        StopHeartbeat();
        _heartbeat = new Timer(_ => _ = SendHeartbeatAsync(), null,
            NetLabProtocol.HeartbeatMilliseconds, NetLabProtocol.HeartbeatMilliseconds);
    }

    private async Task SendHeartbeatAsync()
    {
        var socket = _activeSocket;
        if (!IsConnected || socket is null || socket.State != WebSocketState.Open) return;
        try
        {
            // 心跳同样走带超时的 _sendGate，挂起时不会永久占用发送信号量。
            await SendTextAsync(socket, NetLabProtocol.Heartbeat, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // 心跳失败由接收循环/关闭流程处理。
        }
    }

    private void StopHeartbeat()
    {
        var timer = _heartbeat;
        _heartbeat = null;
        timer?.Dispose();
    }

    private async Task SendTextAsync(ClientWebSocket socket, string text, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(SendTimeout);
        await _sendGate.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        try
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        finally
        {
            try { _sendGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private static async Task CloseSocketAsync(ClientWebSocket? socket)
    {
        if (socket is null) return;
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var cts = new CancellationTokenSource(CloseTimeout);
                if (socket.State == WebSocketState.CloseReceived)
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token)
                        .ConfigureAwait(false);
                else
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token)
                        .ConfigureAwait(false);
            }
        }
        catch
        {
            // 网络断开或重复关闭时直接释放，不影响状态机收尾。
        }
        finally
        {
            try { socket.Dispose(); } catch { }
        }
    }

    private void AddClient(string client)
    {
        bool changed;
        lock (_clientsLock)
        {
            if (_clients.Contains(client)) return;
            _clients.Add(client);
            changed = true;
        }
        if (changed) OnClientsChanged();
    }

    private void RemoveClient(string client)
    {
        bool changed;
        lock (_clientsLock)
            changed = _clients.Remove(client);
        if (changed) OnClientsChanged();
    }

    private void ClearClients()
    {
        bool changed;
        lock (_clientsLock)
        {
            changed = _clients.Count > 0;
            _clients.Clear();
        }
        if (changed) OnClientsChanged();
    }

    private void OnClientsChanged() => NotifyState();

    private void SetStatus(string status)
    {
        Status = status;
        StatusChanged?.Invoke(this, status);
    }

    private void NotifyState() => StateChanged?.Invoke(this, EventArgs.Empty);

    private static void ShowLog(string title, byte[]? data = null, bool send = false) =>
        ShowLogAndData(title, data ?? Array.Empty<byte>(), send);

    private static void ShowLogAndData(string title, byte[] data, bool send) =>
        Logger.ShowRawData($"🚀 public socket server: {title}", data, send);
}
