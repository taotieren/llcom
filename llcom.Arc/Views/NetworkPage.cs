using System.Net;
using System.Net.Sockets;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

public sealed class NetworkPage : Component
{
    // 通道名与旧 UI / LuaApi.md 保持一致，旧 Lua 脚本无需修改即可复用。
    private const string ClientChannel = "socket-client";
    private const string ServerChannel = "tcp-server";
    private const string UdpChannel = "udp-server";

    // 通道与 Lua 分派为跨页面的共享状态：MainPage 每次重建都会 new NetworkPage()，
    // 实例字段会随卸载丢失，导致运行中通道成孤儿且 Lua apiSend 落到已卸载实例。
    private static readonly object ChannelsLock = new();
    private static readonly Dictionary<NetworkChannelKind, NetworkChannel> _channels = new();
    private static readonly List<WeakReference<NetworkPage>> _pages = new();
    private static bool _luaChannelsRegistered;
    private static event EventHandler<NetworkChannelKind>? SharedStatusChanged;

    public NetworkPage() : this(null) { }

    /// <summary>
    /// 旧 UI 本机 TCP 服务端 / 本机 UDP 服务端 / socket 客户端是三个独立页面；
    /// 显式指定初始模式后，每个实例保持自己的模式与输入，不被共享运行中通道覆盖。
    /// </summary>
    public NetworkPage(NetworkChannelKind? initialKind)
    {
        _listenIpText = _listenIp;
        RegisterLuaChannels();
        lock (ChannelsLock)
        {
            _pages.RemoveAll(r => !r.TryGetTarget(out _));
            _pages.Add(new WeakReference<NetworkPage>(this));
        }
        if (initialKind is not null)
        {
            ApplyKindSettings(initialKind.Value);
            _channel = GetChannel(initialKind.Value);
            _status = ViewHelpers.StatusText(_channel?.IsRunning == true ? _channel.Status : "Stopped");
        }
        else
        {
            // 再次进入页面时展示真实运行中的通道（含状态与可 Stop 按钮），而非默认 Stopped。
            var running = SharedRunningKind();
            if (running is not null)
            {
                ApplyKindSettings(running.Value);
                _channel = GetChannel(running.Value);
                _status = ViewHelpers.StatusText(_channel?.IsRunning == true ? _channel.Status : "Stopped");
            }
        }
    }

    private NetworkChannelKind _kind = NetworkChannelKind.TcpClient;
    // 当前选中模式的通道别名（保留字段名以兼容既有反射测试）；共享集合见 _channels。
    private NetworkChannel? _channel;
    private string _host = Global.setting.tcpClientServer;
    private string _port = Global.setting.tcpClientPort.ToString();
    private string _payload = Global.setting.dataToSend;
    private bool _hex = Global.setting.tcpClientHex;
    private string _status = ViewHelpers.StatusText("Stopped");

    // 旧 UI 的三项网络高级能力所需状态。
    // Settings.cs 无 listenIp 字段（且不在改动白名单内），用独立小文件持久化所选监听 IP。
    private static readonly string ListenIpPath = Path.Combine(Global.ProfilePath, "arc-listen-ip.txt");
    private TcpClientProtocol _protocol = (TcpClientProtocol)Math.Clamp(Global.setting.tcpClientProtocolType, 0, 2);
    private string _listenIp = LoadListenIp();
    private string _listenIpText = "0.0.0.0";
    private bool _autoReconnect = Global.setting.tcpReconnect;
    // 防止同一次连接尝试期间重复点击 Start 堆积后台连接任务。
    private bool _starting;
    private string _reconnectInterval = Math.Clamp(
        Global.setting.tcpReconnectInterval,
        NetworkChannel.MinReconnectIntervalSeconds,
        NetworkChannel.MaxReconnectIntervalSeconds).ToString();

    protected override Node Build()
    {
        var listenAddresses = NetworkChannel.GetLocalListenAddresses();
        var locked = GetChannel(_kind)?.IsRunning == true;

        var port = new TextBox { Text = _port, Watermark = ViewHelpers.L("ArcPort", "Port"), IsEnabled = !locked };
        port.TextChanged = text =>
        {
            _port = text;
            if (int.TryParse(text, out var value) && value > 0)
            {
                switch (_kind)
                {
                    case NetworkChannelKind.TcpClient:
                        Global.setting.tcpClientPort = value;
                        break;
                    case NetworkChannelKind.TcpServer:
                        Global.setting.tcpServerPort = value;
                        break;
                    default:
                        Global.setting.udpServerPort = value;
                        break;
                }
                Global.setting.Save();
            }
        };

        var hex = new CheckBox { DefaultIsChecked = _hex, IsEnabled = !locked };
        hex.IsCheckedChanged = value =>
        {
            _hex = value ?? false;
            switch (_kind)
            {
                case NetworkChannelKind.TcpClient:
                    Global.setting.tcpClientHex = _hex;
                    break;
                case NetworkChannelKind.TcpServer:
                    Global.setting.tcpServerHex = _hex;
                    break;
                default:
                    Global.setting.udpServerHex = _hex;
                    break;
            }
            Global.setting.Save();
        };

        var kind = new ComboBox
        {
            ItemsSource = new[]
            {
                ViewHelpers.L("ArcTcpClient", "TCP Client"),
                ViewHelpers.L("ArcTcpServer", "TCP Server"),
                "UDP",
            },
            DefaultSelectedIndex = (int)_kind,
            IsEnabled = !locked,
        };
        kind.SelectedIndexChanged = index =>
        {
            _kind = (NetworkChannelKind)Math.Clamp(index, 0, 2);
            ApplyKindSettings(_kind);
            port.Text = _port;
            hex.IsChecked = _hex;
            _channel = GetChannel(_kind);
            _status = ViewHelpers.StatusText(_channel?.IsRunning == true ? _channel.Status : "Stopped");
            Invalidate();
        };

        var protocol = new ComboBox
        {
            ItemsSource = new[] { "TCP", "UDP", "TCP SSL" },
            DefaultSelectedIndex = (int)_protocol,
            IsEnabled = !locked,
        };
        protocol.SelectedIndexChanged = index =>
        {
            _protocol = (TcpClientProtocol)Math.Clamp(index, 0, 2);
            Global.setting.tcpClientProtocolType = (int)_protocol;
            Global.setting.Save();
            Invalidate();
        };

        // AwAUI ComboBox 不可编辑，AutoCompleteBox 提供可编辑输入 + 下拉候选（对齐旧 UI IsEditable="True"）。
        var listen = new AutoCompleteBox
        {
            ItemsSource = listenAddresses,
            Text = _listenIpText,
            // 未命中候选数组时保持 -1：自定义 IP 不触发首项选中回调而被覆盖为 0.0.0.0。
            DefaultSelectedIndex = Array.IndexOf(listenAddresses, _listenIp),
            Watermark = ViewHelpers.L("ArcListenIp", "Listen IP"),
            MinimumPrefixLength = 0,
            Style = "flex:1; min-width:120px;",
            IsEnabled = !locked,
        };
        listen.TextChanged = text =>
        {
            // 只接受合法 IPv4/IPv6 字面量（含 0.0.0.0 / ::），拒绝主机名与注入字符。
            _listenIpText = text;
            if (IsValidListenIp(text))
            {
                var normalized = text.Trim();
                if (!string.Equals(normalized, _listenIp, StringComparison.Ordinal))
                {
                    _listenIp = normalized;
                    SaveListenIp(_listenIp);
                }
            }
        };
        listen.SelectedIndexChanged = index =>
        {
            if (index >= 0 && index < listenAddresses.Length && IsValidListenIp(listenAddresses[index]))
            {
                _listenIp = listenAddresses[index];
                _listenIpText = _listenIp;
                listen.Text = _listenIp;
                SaveListenIp(_listenIp);
            }
        };
        var refreshIp = ViewHelpers.ActionButton(
            ViewHelpers.L("RefreshIpList", "Refresh IP"),
            () =>
            {
                var addresses = NetworkChannel.GetLocalListenAddresses();
                listen.ItemsSource = addresses;
                // 刷新候选列表不应覆盖用户当前输入（含尚未合法的输入）。
                listen.Text = _listenIpText;
            },
            ButtonVariant.Ghost);
        var listenRow = ViewHelpers.Row(8);
        listenRow.Children!.Add(listen);
        listenRow.Children!.Add(refreshIp);

        var host = new TextBox { Text = _host, Watermark = ViewHelpers.L("ArcHost", "Host / Remote"), IsEnabled = !locked };
        host.TextChanged = text =>
        {
            _host = text;
            Global.setting.tcpClientServer = text;
            Global.setting.Save();
        };

        var payload = new TextBox
        {
            Text = _payload,
            Watermark = ViewHelpers.L("ArcPayload", "Payload"),
            AcceptsReturn = true,
            Style = "min-width:0; width:100%; height:90px; --aw-textarea-height:90px; overflow:auto; align-items:flex-start; align-self:stretch; font-family:monospace;",
        };
        payload.TextChanged = text => _payload = text;

        var reconnect = new CheckBox { DefaultIsChecked = _autoReconnect, IsEnabled = !locked };
        reconnect.IsCheckedChanged = value =>
        {
            _autoReconnect = value ?? false;
            Global.setting.tcpReconnect = _autoReconnect;
            Global.setting.Save();
        };

        var interval = new TextBox
        {
            Text = _reconnectInterval,
            Watermark = ViewHelpers.L("ArcReconnectInterval", "Interval (s)"),
            IsEnabled = !locked,
            Style = "width:80px; flex:0 0 80px; min-width:0;",
        };
        interval.TextChanged = text =>
        {
            if (int.TryParse(text, out var value))
            {
                var clamped = Math.Clamp(
                    value,
                    NetworkChannel.MinReconnectIntervalSeconds,
                    NetworkChannel.MaxReconnectIntervalSeconds);
                if (clamped != value)
                {
                    // 输入 0 或超出范围时显示钳制后的值，避免 0 秒形成忙循环。
                    _reconnectInterval = clamped.ToString();
                    interval.Text = _reconnectInterval;
                }
                else
                {
                    _reconnectInterval = text;
                }
                Global.setting.tcpReconnectInterval = clamped;
                Global.setting.Save();
            }
            else
            {
                _reconnectInterval = text;
            }
        };

        var actions = ViewHelpers.Row();
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcStart", "Start"), () =>
        {
            if (_starting) return;
            _starting = true;
            try
            {
                if (_kind != NetworkChannelKind.TcpClient && !IsValidListenIp(_listenIpText))
                {
                    _status = ViewHelpers.StatusText("Invalid listen IP");
                    return;
                }
                StopChannel(_kind);
                var portValue = int.Parse(_port);
                var channel = Create(_kind);
                lock (ChannelsLock)
                    _channels[_kind] = channel;
                _channel = channel;
                switch (_kind)
                {
                    case NetworkChannelKind.TcpClient:
                        channel.StartTcpClient(_host, portValue, _protocol, _autoReconnect, ParseReconnectInterval());
                        break;
                    case NetworkChannelKind.TcpServer:
                        channel.StartTcpServer(_listenIp, portValue);
                        break;
                    default:
                        // 旧 UI 的 UDP 只监听本机 IP/端口；未配置固定远端，回复走 lastRemote。
                        channel.StartUdp(portValue, _listenIp, null, portValue);
                        break;
                }
                _status = ViewHelpers.StatusText(channel.Status);
            }
            catch (Exception ex)
            {
                // 启动失败（如端口占用）会先把未运行 channel 存入共享集合并订阅状态，
                // 必须清理，否则下次 Start 会无法恢复。
                StopChannel(_kind);
                _status = ViewHelpers.StatusText($"Error: {ex.Message}");
            }
            finally
            {
                _starting = false;
                Invalidate();
            }
        }, ButtonVariant.Primary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcStop", "Stop"), () =>
        {
            StopChannel(_kind);
            _status = ViewHelpers.StatusText("Stopped");
            Invalidate();
        }, ButtonVariant.Danger));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcSendAction", "Send"), () =>
        {
            try
            {
                if (GetChannel(_kind) is null)
                    _status = ViewHelpers.StatusText("Network channel is not running");
                else
                {
                    var data = NetworkChannel.EncodeText(_payload, _hex);
                    TrySend(data, null, _kind);
                }
            }
            catch (Exception ex)
            {
                _status = ViewHelpers.StatusText($"Error: {ex.Message}");
            }
            Invalidate();
        }, ButtonVariant.Secondary));

        var connection = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(connection, ViewHelpers.L("ArcMode", "Mode"), kind);
        ViewHelpers.AddLabeled(connection, ViewHelpers.L("ArcProtocol", "Protocol (TCP Client)"), protocol);
        ViewHelpers.AddLabeled(connection, ViewHelpers.L("ArcListenIp", "Listen IP (Server / UDP)"), listenRow);
        ViewHelpers.AddLabeled(connection, ViewHelpers.L("ArcHost", "Host / Remote"), host);
        ViewHelpers.AddLabeled(connection, ViewHelpers.L("ArcPort", "Port"), port);
        var reconnectRow = ViewHelpers.Row(8);
        reconnectRow.Style = "flex-wrap:wrap; align-items:center;";
        reconnectRow.Children!.Add(reconnect);
        reconnectRow.Children!.Add(new Span(ViewHelpers.L("ArcAutoReconnect", "Auto reconnect"))
        {
            Style = "font-size:12px;",
        });
        reconnectRow.Children!.Add(interval);
        connection.Children!.Add(reconnectRow);
        connection.Children!.Add(actions);

        var transmit = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(transmit, ViewHelpers.L("ArcPayload", "Payload"), payload);
        transmit.Children!.Add(hex);
        ViewHelpers.AddText(transmit, ViewHelpers.L("ArcHexSend", "Hex payload"));

        var status = ViewHelpers.Column(4);
        status.Children!.Add(ViewHelpers.Text(ViewHelpers.StatusText(_status)));
        foreach (var entry in DeviceState.Shared.Entries)
            status.Children!.Add(ViewHelpers.Text(ViewHelpers.StatusText(entry)));

        var stack = ViewHelpers.Column(12);
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcStatus", "Status"), ViewHelpers.L("ArcStatus", "Channel state"), status, ArcIcons.Activity));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcConnection", "Connection"), ViewHelpers.L("ArcConnection", "Mode and endpoint"), connection, ArcIcons.Globe));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcTransmit", "Transmit"), ViewHelpers.L("ArcOptions", "Payload options"), transmit, ArcIcons.Send));
        return ViewHelpers.Section(ViewHelpers.L("ArcNetwork", "Network"), ViewHelpers.L("ArcNetworkDesc", "TCP client, TCP server and UDP channels"), stack, ArcIcons.Globe);
    }

    protected override void OnMount()
    {
        DeviceState.Shared.Changed += OnStateChanged;
        SharedStatusChanged += OnSharedStatusChanged;
    }

    protected override void OnUnmount()
    {
        // 只退订 UI 通知，不停止/释放共享运行中的通道。
        DeviceState.Shared.Changed -= OnStateChanged;
        SharedStatusChanged -= OnSharedStatusChanged;
    }

    private void OnStateChanged(object? sender, EventArgs e) => RefreshUi();

    /// <summary>共享通道状态变化时仅刷新当前选中模式的已挂载页面。</summary>
    private static void OnSharedChannelStatusChanged(object? sender, string status)
    {
        if (sender is NetworkChannel channel)
            SharedStatusChanged?.Invoke(null, channel.Kind);
    }

    private void OnSharedStatusChanged(object? sender, NetworkChannelKind kind)
    {
        if (kind != _kind) return;
        // 错误终态下 IsRunning 已为 false，仍需显示通道保留的 Error 原因而非笼统的 Stopped。
        NetworkChannel? channel;
        lock (ChannelsLock)
            _channels.TryGetValue(kind, out channel);
        _status = ViewHelpers.StatusText(channel?.Status ?? "Stopped");
        RefreshUi();
    }

    /// <summary>
    /// 状态变更可能来自后台网络线程，按 NetLabPage/MqttPage 的模式调度到 UI 线程刷新。
    /// </summary>
    private void RefreshUi()
    {
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    private int ParseReconnectInterval()
    {
        var value = int.TryParse(_reconnectInterval, out var parsed)
            ? parsed
            : Global.setting.tcpReconnectInterval;
        return Math.Clamp(
            value,
            NetworkChannel.MinReconnectIntervalSeconds,
            NetworkChannel.MaxReconnectIntervalSeconds);
    }

    private static string LoadListenIp()
    {
        try
        {
            var ip = File.Exists(ListenIpPath) ? File.ReadAllText(ListenIpPath).Trim() : "0.0.0.0";
            return IsValidListenIp(ip) ? ip : "0.0.0.0";
        }
        catch
        {
            return "0.0.0.0";
        }
    }

    private static void SaveListenIp(string ip)
    {
        try { File.WriteAllText(ListenIpPath, ip); }
        catch (Exception ex) { DeviceState.Shared.Add($"Listen IP save failed: {ex.Message}"); }
    }

    /// <summary>严格校验监听 IP：仅允许合法 IPv4/IPv6 字面量或通配地址（0.0.0.0 / ::）。</summary>
    private static bool IsValidListenIp(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var value = text.Trim();
        if (value.Length > 45) return false;
        foreach (var c in value)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F') || c == '.' || c == ':'))
                return false;
        if (!IPAddress.TryParse(value, out var ip)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return value.Split('.').Length == 4;
        return ip.AddressFamily == AddressFamily.InterNetworkV6;
    }

    private NetworkChannel? GetChannel(NetworkChannelKind kind)
    {
        lock (ChannelsLock)
        {
            if (_channels.TryGetValue(kind, out var channel) && channel.IsRunning) return channel;
        }
        // 兼容测试直接通过反射设置 _channel 的场景。
        if (_channel is not null && _channel.Kind == kind && _channel.IsRunning) return _channel;
        return null;
    }

    private NetworkChannel Create(NetworkChannelKind kind)
    {
        var channel = new NetworkChannel(kind);
        var luaChannel = LuaChannelName(kind);
        channel.DataReceived += (_, args) =>
        {
            // 对齐旧 UI：收到字节后写入主数据区（时间/方向/文本/HEX），再转给 Lua 通用通道。
            ShowTraffic(ReceiveTitle(kind, args.Remote, args.Local), args.Data, false);
            LuaApis.SendChannelsReceived(luaChannel, ReceivePayload(kind, args.Remote, args.Local, args.Data));
        };
        channel.StatusChanged += OnSharedChannelStatusChanged;
        if (kind == NetworkChannelKind.TcpServer)
        {
            // 旧 UI：客户端连接/断开既写主数据区，也发 tcp-server Lua 通道。
            channel.ConnectionChanged += (_, args) =>
            {
                var icon = args.Connected ? "😀" : "☠";
                var from = args.Connected ? "connected" : "disconnected";
                ShowTraffic($"🛰 local tcp server: {icon} {args.Name}", Array.Empty<byte>(), false);
                LuaApis.SendChannelsReceived(ServerChannel, new { from, data = args.Name });
            };
        }
        return channel;
    }

    /// <summary>
    /// 注册旧 UI 已有的三个通用通道，使 Lua 脚本可通过 apiSend 直接收发网络数据。
    /// 仅注册一次（幂等），回调为静态并始终分派到共享活跃实例，避免切页覆盖为已卸载实例。
    /// </summary>
    private static void RegisterLuaChannels()
    {
        lock (ChannelsLock)
        {
            if (_luaChannelsRegistered) return;
            _luaChannelsRegistered = true;
        }
        LuaApis.SendChannelsRegister(ClientChannel, (data, _) => TrySendCore(data, null, NetworkChannelKind.TcpClient, out string _));
        LuaApis.SendChannelsRegister(ServerChannel, (data, _) => TrySendCore(data, null, NetworkChannelKind.TcpServer, out string _));
        LuaApis.SendChannelsRegister(UdpChannel, (data, table) =>
        {
            var payload = data ?? LuaApis.ToBytes(table?["data"]);
            if (payload.Length == 0) return false;
            // 旧 UI 支持 apiSend("udp-server", nil, {from="ip:port",data=...}) 指定目标。
            if (table?["from"] is string from && NetworkChannel.TryParseEndPoint(from, out var endpoint))
                return TrySendCore(payload, endpoint, NetworkChannelKind.Udp, out string _);
            return TrySendCore(payload, null, NetworkChannelKind.Udp, out string _);
        });
    }

    /// <summary>静态分派：优先共享运行通道，兼容反射注入实例 _channel 的测试场景。</summary>
    private static NetworkChannel? ResolveChannel(NetworkChannelKind kind)
    {
        lock (ChannelsLock)
        {
            if (_channels.TryGetValue(kind, out var channel) && channel.IsRunning) return channel;
        }
        NetworkPage[] pages;
        lock (ChannelsLock)
        {
            _pages.RemoveAll(r => !r.TryGetTarget(out _));
            pages = _pages
                .Select(r => r.TryGetTarget(out var page) ? page : null)
                .Where(page => page is not null)
                .Select(page => page!)
                .ToArray();
        }
        foreach (var page in pages)
        {
            var injected = page._channel;
            if (injected is not null && injected.Kind == kind && injected.IsRunning) return injected;
        }
        return null;
    }

    /// <summary>发送成功后把实际发出的字节回显到主数据区（红色 / 发送方向）。</summary>
    private static bool TrySendCore(byte[]? data, IPEndPoint? remote, NetworkChannelKind kind, out string status)
    {
        var channel = ResolveChannel(kind);
        if (channel is null || data is null)
        {
            status = ViewHelpers.StatusText("Network channel is not running");
            return false;
        }
        try
        {
            if (remote is null && channel.Kind == NetworkChannelKind.Udp && !channel.HasUdpRemote)
            {
                status = ViewHelpers.StatusText("UDP has no remote target yet");
                return false;
            }
            // NetworkChannel.Send 把传输层异常转成 StatusChanged("Error: ...") 而不抛出；
            // 仅捕获本次发送期间产生的 Error 状态，避免把静默失败误报为 "Sent N bytes" 并回显假发送日志。
            string? sendError = null;
            EventHandler<string> onSendStatus = (_, text) =>
            {
                if (text.StartsWith("Error:", StringComparison.Ordinal))
                    sendError = text;
            };
            channel.StatusChanged += onSendStatus;
            try
            {
                channel.Send(data, remote);
            }
            finally
            {
                channel.StatusChanged -= onSendStatus;
            }
            if (sendError is not null)
            {
                status = ViewHelpers.StatusText(sendError);
                return false;
            }
            ShowTraffic(SendTitle(channel.Kind), data, true);
            status = string.Format(ViewHelpers.L("ArcStatusSentBytes", "Sent {0} bytes"), data.Length);
            return true;
        }
        catch (Exception ex)
        {
            status = ViewHelpers.StatusText($"Error: {ex.Message}");
            return false;
        }
    }

    private bool TrySend(byte[]? data, IPEndPoint? remote = null, NetworkChannelKind? kind = null)
    {
        var result = TrySendCore(data, remote, kind ?? _channel?.Kind ?? _kind, out var status);
        _status = status;
        return result;
    }

    private static void ShowTraffic(string title, byte[] data, bool send) =>
        Logger.ShowRawData(title, data, send);

    private static string LuaChannelName(NetworkChannelKind kind) => kind switch
    {
        NetworkChannelKind.TcpClient => ClientChannel,
        NetworkChannelKind.TcpServer => ServerChannel,
        _ => UdpChannel,
    };

    private static string ReceiveTitle(NetworkChannelKind kind, IPEndPoint remote, IPEndPoint? local) => kind switch
    {
        NetworkChannelKind.TcpClient => $"🔗 socket client: → receive ({FormatRemote(remote)})",
        // 旧 UI TcpLocalPage.GetClientName 用 "remote → local" 作为标题与 Lua from。
        NetworkChannelKind.TcpServer => $"🛰 local tcp server: → receive ({FormatRemote(remote, local)})",
        _ => $"🗑 local udp server: → receive ({FormatRemote(remote)})",
    };

    private static string SendTitle(NetworkChannelKind kind) => kind switch
    {
        NetworkChannelKind.TcpClient => "🔗 socket client: ← send",
        NetworkChannelKind.TcpServer => "🛰 local tcp server: ← broadcast",
        _ => "🗑 local udp server: ← send",
    };

    private static object ReceivePayload(NetworkChannelKind kind, IPEndPoint remote, IPEndPoint? local, byte[] data)
    {
        // 旧 UI：socket-client 回调收到字节串；tcp/udp server 收到 {from,data}。
        var from = kind == NetworkChannelKind.TcpServer
            ? FormatRemote(remote, local)
            : FormatRemote(remote);
        return kind == NetworkChannelKind.TcpClient ? data : new { from, data };
    }

    private static string FormatRemote(IPEndPoint remote, IPEndPoint? local = null) =>
        local is null ? FormatEndpoint(remote) : $"{FormatEndpoint(remote)} → {FormatEndpoint(local)}";

    private static string FormatEndpoint(IPEndPoint endpoint)
    {
        var isV6 = endpoint.AddressFamily == AddressFamily.InterNetworkV6;
        return $"{(isV6 ? "[" : "")}{endpoint.Address}{(isV6 ? "]" : "")}:{endpoint.Port}";
    }

    private void StopChannel(NetworkChannelKind kind)
    {
        NetworkChannel? channel = null;
        lock (ChannelsLock)
            _channels.Remove(kind, out channel);
        if (channel is not null)
        {
            channel.StatusChanged -= OnSharedChannelStatusChanged;
            channel.Dispose();
        }
        if (_channel is not null && _channel.Kind == kind)
            _channel = null;
    }

    private static NetworkChannelKind? SharedRunningKind()
    {
        lock (ChannelsLock)
        {
            foreach (var kind in new[] { NetworkChannelKind.TcpClient, NetworkChannelKind.TcpServer, NetworkChannelKind.Udp })
                if (_channels.TryGetValue(kind, out var channel) && channel.IsRunning)
                    return kind;
        }
        return null;
    }

    /// <summary>旧 UI 三个页面各有独立端口/HEX 配置，这里按模式同步到对应持久化值。</summary>
    private void ApplyKindSettings(NetworkChannelKind kind)
    {
        _kind = kind;
        _port = kind switch
        {
            NetworkChannelKind.TcpClient => Global.setting.tcpClientPort.ToString(),
            NetworkChannelKind.TcpServer => Global.setting.tcpServerPort.ToString(),
            _ => Global.setting.udpServerPort.ToString(),
        };
        _hex = kind switch
        {
            NetworkChannelKind.TcpClient => Global.setting.tcpClientHex,
            NetworkChannelKind.TcpServer => Global.setting.tcpServerHex,
            _ => Global.setting.udpServerHex,
        };
    }
}
