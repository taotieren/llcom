using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;
using ArcButton = AwA.Arc.Button;

namespace Llcom.Arc.Tests;

/// <summary>
/// NetworkPage / MqttPage / NetLabPage 逐控件真实行为回归。
/// <para>通过反射驱动真实 Build() 生成的控件回调，全部使用本地回环或纯逻辑，
/// 不依赖外网；覆盖启动/停止、协议/HEX/自动重连、MQTT 本地状态反馈与 NetLab 六协议按钮。</para>
/// </summary>
[Collection("GlobalAppPath")]
public sealed class NetworkMqttEffectivenessTests
{
    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
    private static readonly MethodInfo OnMountMethod = typeof(Component).GetMethod(
        "OnMount", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo OnUnmountMethod = typeof(Component).GetMethod(
        "OnUnmount", BindingFlags.Instance | BindingFlags.NonPublic)!;

    [Fact]
    public void NetworkPage_StartStop_ControlsSharedChannel_AndIndependentInstancesKeepOwnInputs()
    {
        var setting = Global.setting;
        var original = (setting.tcpClientPort, setting.tcpServerPort, setting.udpServerPort,
            setting.tcpClientHex, setting.tcpServerHex, setting.udpServerHex);
        var savedChannels = SnapshotChannels();
        try
        {
            var port = GetFreeTcpPort();
            var tcpServer = new NetworkPage(NetworkChannelKind.TcpServer);
            var udp = new NetworkPage(NetworkChannelKind.Udp);
            var client = new NetworkPage(NetworkChannelKind.TcpClient);

            var serverRoot = Build(tcpServer);
            Build(udp);
            Build(client);

            Assert.Equal(NetworkChannelKind.TcpServer, GetField<NetworkChannelKind>(tcpServer, "_kind"));
            Assert.Equal(NetworkChannelKind.Udp, GetField<NetworkChannelKind>(udp, "_kind"));
            Assert.Equal(NetworkChannelKind.TcpClient, GetField<NetworkChannelKind>(client, "_kind"));
            Assert.Equal(original.tcpServerPort.ToString(), GetField<string>(tcpServer, "_port"));
            Assert.Equal(original.udpServerPort.ToString(), GetField<string>(udp, "_port"));
            Assert.Equal(original.tcpClientPort.ToString(), GetField<string>(client, "_port"));

            SetField(tcpServer, "_listenIp", "127.0.0.1");
            SetField(tcpServer, "_listenIpText", "127.0.0.1");
            SetCallback(FindTextBox(serverRoot, L("ArcPort", "Port")), "TextChanged", port.ToString());
            Click(FindButton(serverRoot, L("ArcStart", "Start")));

            var channels = GetChannels();
            Assert.True(channels.TryGetValue(NetworkChannelKind.TcpServer, out var running));
            Assert.NotNull(running);
            Assert.True(running!.IsRunning);
            Assert.Contains("Listening on", running.Status, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(string.Format(L("ArcStatusListeningOn", "Listening on {0}"), ""),
                GetField<string>(tcpServer, "_status") ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.False(BoolProp(FindTextBox(Build(tcpServer), L("ArcPort", "Port")), "IsEnabled"));

            // 另外两个独立入口输入不被 TCP Server 实例覆盖。
            Assert.Equal(original.udpServerPort.ToString(), GetField<string>(udp, "_port"));
            Assert.Equal(original.tcpClientPort.ToString(), GetField<string>(client, "_port"));

            Click(FindButton(Build(tcpServer), L("ArcStop", "Stop")));
            Assert.False(GetChannels().ContainsKey(NetworkChannelKind.TcpServer));
            Assert.Equal(L("ArcStatusStopped", "Stopped"), GetField<string>(tcpServer, "_status"));
            Assert.True(BoolProp(FindTextBox(Build(tcpServer), L("ArcPort", "Port")), "IsEnabled"));
        }
        finally
        {
            RestoreChannels(savedChannels);
            setting.tcpClientPort = original.tcpClientPort;
            setting.tcpServerPort = original.tcpServerPort;
            setting.udpServerPort = original.udpServerPort;
            setting.tcpClientHex = original.tcpClientHex;
            setting.tcpServerHex = original.tcpServerHex;
            setting.udpServerHex = original.udpServerHex;
            setting.Save();
        }
    }

    [Fact]
    public void NetworkPage_ProtocolHexAutoReconnectAndInterval_AreConsumedByStartTcpClient()
    {
        var setting = Global.setting;
        var original = (setting.tcpClientServer, setting.tcpClientProtocolType, setting.tcpClientHex,
            setting.tcpReconnect, setting.tcpReconnectInterval);
        var savedChannels = SnapshotChannels();
        try
        {
            var port = GetFreeTcpPort();
            var page = new NetworkPage(NetworkChannelKind.TcpClient);
            var root = Build(page);
            SetCallback(FindTextBox(root, L("ArcHost", "Host / Remote")), "TextChanged", "127.0.0.1");
            SetCallback(FindTextBox(root, L("ArcPort", "Port")), "TextChanged", port.ToString());
            SetCallback(FindTextBox(root, L("ArcReconnectInterval", "Interval (s)")), "TextChanged", "7");
            SetCallback(FindCheckBoxNearWatermark(root, L("ArcPayload", "Payload")), "IsCheckedChanged", true);
            SetCallback(FindCheckBoxNearWatermark(root, L("ArcReconnectInterval", "Interval (s)")), "IsCheckedChanged", true);

            var combos = Walk(root).OfType<ComboBox>().ToArray();
            Assert.Equal(2, combos.Length);
            var protocol = combos[1];

            // 区间边界交叉验证：-5/0 钳到 1，1/7/120 原样，500 钳到 120。
            // 真实 UI 输入先更新 TextBox.Text 再触发 TextChanged；未越界时回调只写 _reconnectInterval，
            // 不会回写 Text，因此测试必须同步设置 Text 而不仅是直接调用 TextChanged。
            var interval = FindTextBox(root, L("ArcReconnectInterval", "Interval (s)"));
            foreach (var (input, expected) in new[] { ("-5", 1), ("0", 1), ("1", 1), ("7", 7), ("120", 120), ("500", 120) })
            {
                interval.Text = input;
                SetCallback(interval, "TextChanged", input);
                Assert.Equal(expected.ToString(), interval.Text);
                Assert.Equal(expected, setting.tcpReconnectInterval);
            }
            interval.Text = "7";
            SetCallback(interval, "TextChanged", "7");

            foreach (var (index, expected) in new[]
                     {
                         (0, TcpClientProtocol.Tcp),
                         (1, TcpClientProtocol.Udp),
                         (2, TcpClientProtocol.TcpSsl),
                     })
            {
                SetCallback(protocol, "SelectedIndexChanged", index);
                Click(FindButton(Build(page), L("ArcStart", "Start")));

                var channel = GetChannels()[NetworkChannelKind.TcpClient];
                Assert.True(channel.IsRunning);
                Assert.Equal(expected, GetField<TcpClientProtocol>(channel, "_protocol"));
                Assert.True(GetField<bool>(channel, "_autoReconnect"));
                Assert.Equal(7, GetField<int>(channel, "_reconnectIntervalSeconds"));
                Assert.Equal("127.0.0.1", GetField<string>(channel, "_host"));
                Assert.Equal(port, GetField<int>(channel, "_port"));
                var status = GetField<string>(page, "_status") ?? "";
                if (expected == TcpClientProtocol.Udp)
                {
                    // NetworkChannel.StartTcpClient 对 UDP 同步建套接字并直接报 "UDP → 目标"，
                    // 无握手与自动重连状态；仅 TCP / TCP SSL 才会显示 "Reconnecting..."。
                    Assert.Contains("UDP →", status, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    Assert.Contains(L("ArcStatusReconnecting", "Reconnecting..."),
                        status, StringComparison.OrdinalIgnoreCase);
                }

                Click(FindButton(Build(page), L("ArcStop", "Stop")));
                Assert.False(GetChannels().ContainsKey(NetworkChannelKind.TcpClient));
            }
        }
        finally
        {
            RestoreChannels(savedChannels);
            setting.tcpClientServer = original.tcpClientServer;
            setting.tcpClientProtocolType = original.tcpClientProtocolType;
            setting.tcpClientHex = original.tcpClientHex;
            setting.tcpReconnect = original.tcpReconnect;
            setting.tcpReconnectInterval = original.tcpReconnectInterval;
            setting.Save();
        }
    }

    [Fact]
    public async Task NetworkPage_HexCheckbox_ChangesSentBytes_AndSwallowedSendErrorIsVisible()
    {
        var setting = Global.setting;
        var original = (setting.tcpClientServer, setting.tcpClientPort, setting.tcpClientHex,
            setting.tcpClientProtocolType, setting.tcpReconnect, setting.tcpReconnectInterval, setting.dataToSend);
        var savedChannels = SnapshotChannels();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            var page = new NetworkPage(NetworkChannelKind.TcpClient);
            var root = Build(page);
            SetCallback(FindTextBox(root, L("ArcHost", "Host / Remote")), "TextChanged", "127.0.0.1");
            SetCallback(FindTextBox(root, L("ArcPort", "Port")), "TextChanged", port.ToString());
            SetCallback(Walk(root).OfType<ComboBox>().ElementAt(1), "SelectedIndexChanged", 0);
            SetCallback(FindCheckBoxNearWatermark(root, L("ArcReconnectInterval", "Interval (s)")), "IsCheckedChanged", false);

            var hex = FindCheckBoxNearWatermark(root, L("ArcPayload", "Payload"));
            var payload = FindTextBox(root, L("ArcPayload", "Payload"));
            var accept = listener.AcceptTcpClientAsync();
            Click(FindButton(root, L("ArcStart", "Start")));
            Assert.Same(accept, await Task.WhenAny(accept, Task.Delay(3000)));

            using var accepted = await accept;
            SetCallback(hex, "IsCheckedChanged", true);
            SetCallback(payload, "TextChanged", "DE AD BE EF");
            Click(FindButton(Build(page), L("ArcSendAction", "Send")));
            Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, await ReadExactAsync(accepted.GetStream(), 4));

            SetCallback(hex, "IsCheckedChanged", false);
            SetCallback(payload, "TextChanged", "AB");
            Click(FindButton(Build(page), L("ArcSendAction", "Send")));
            Assert.Equal(Encoding.UTF8.GetBytes("AB"), await ReadExactAsync(accepted.GetStream(), 2));
            Assert.Contains(string.Format(L("ArcStatusSentBytes", "Sent {0} bytes"), 2),
                GetField<string>(page, "_status") ?? "");

            // NetworkChannel.Send 吞掉 IOException 并只上报 Error 状态；页面必须显示错误且不回显假发送日志。
            var channel = GetChannels()[NetworkChannelKind.TcpClient];
            SetField(channel, "_tcpStream", new ThrowingWriteStream());
            var trafficBefore = DeviceState.Shared.Traffic.Count;
            SetCallback(payload, "TextChanged", "FF");
            Click(FindButton(Build(page), L("ArcSendAction", "Send")));

            Assert.Contains(ErrorPrefix(), GetField<string>(page, "_status") ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Contains("simulated transport failure", GetField<string>(page, "_status") ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Equal(trafficBefore, DeviceState.Shared.Traffic.Count);

            Click(FindButton(Build(page), L("ArcStop", "Stop")));
        }
        finally
        {
            listener.Stop();
            RestoreChannels(savedChannels);
            setting.tcpClientServer = original.tcpClientServer;
            setting.tcpClientPort = original.tcpClientPort;
            setting.tcpClientHex = original.tcpClientHex;
            setting.tcpClientProtocolType = original.tcpClientProtocolType;
            setting.tcpReconnect = original.tcpReconnect;
            setting.tcpReconnectInterval = original.tcpReconnectInterval;
            setting.dataToSend = original.dataToSend;
            setting.Save();
        }
    }

    [Fact]
    public async Task MqttPage_LocalErrorsAndConnectFailure_AreVisibleAfterBuild()
    {
        var setting = Global.setting;
        var original = (setting.mqttServer, setting.mqttPort, setting.mqttTLS, setting.mqttWs,
            setting.mqttCleanSession, setting.mqttUser, setting.mqttPassword, setting.mqttSubscribeTopic,
            setting.mqttPublishTopic, setting.mqttHex, setting.dataToSend);
        var page = new MqttPage();
        var originalMqtt = GetField<MqttChannel>(page, "_mqtt");
        using var isolated = MqttChannel.Create();
        SetField(page, "_mqtt", isolated);
        OnMountMethod.Invoke(page, null);
        try
        {
            setting.mqttServer = "127.0.0.1";
            setting.mqttPort = GetFreeTcpPort(); // 无人监听，连接必然失败
            setting.mqttTLS = false;
            setting.mqttWs = false;
            setting.mqttCleanSession = true;
            setting.mqttUser = "";
            setting.mqttPassword = "";
            setting.mqttSubscribeTopic = "";
            setting.mqttPublishTopic = "";
            setting.mqttHex = false;
            setting.dataToSend = "hello";

            // 页面未挂载时 Invalidate() 不会同步重建，_status 只在 Build() 中从 _localStatus/_mqtt.Status 刷新；
            // 模拟真实界面重建后再读取状态文案。
            var root = Build(page);
            Click(FindButton(root, L("ArcSubscribe", "Subscribe")));
            var afterSubscribe = Build(page);
            Assert.Contains(L("ArcStatusNoSubscribeTopic", "No subscribe topic"), GetField<string>(page, "_status") ?? "");
            Assert.Contains(L("ArcStatusNoSubscribeTopic", "No subscribe topic"), TextOf(afterSubscribe));

            Click(FindButton(afterSubscribe, L("ArcPublish", "Publish")));
            var afterPublish = Build(page);
            Assert.Contains(L("ArcStatusNoPublishTopic", "No publish topic"), GetField<string>(page, "_status") ?? "");
            Assert.Contains(L("ArcStatusNoPublishTopic", "No publish topic"), TextOf(afterPublish));

            var notConnected = string.Format(L("ArcStatusError", "Error: {0}"), "MQTT is not connected");
            setting.mqttSubscribeTopic = "llcom/arc/sub";
            setting.mqttPublishTopic = "llcom/arc/pub";
            Click(FindButton(Build(page), L("ArcSubscribe", "Subscribe")));
            Build(page);
            Assert.Contains(notConnected, GetField<string>(page, "_status") ?? "");
            Click(FindButton(Build(page), L("ArcPublish", "Publish")));
            Build(page);
            Assert.Contains(notConnected, GetField<string>(page, "_status") ?? "");

            setting.mqttHex = true;
            setting.dataToSend = "ZZ";
            Click(FindButton(Build(page), L("ArcPublish", "Publish")));
            Build(page);
            Assert.Contains(ErrorPrefix(), GetField<string>(page, "_status") ?? "", StringComparison.OrdinalIgnoreCase);

            setting.mqttHex = false;
            setting.dataToSend = "hello";
            Click(FindButton(Build(page), L("ArcConnect", "Connect")));
            Assert.True(WaitUntil(() => !string.Equals(isolated.Status, "Connecting...", StringComparison.Ordinal),
                TimeSpan.FromSeconds(5)), isolated.Status);
            Assert.False(isolated.IsConnected);
            // MQTTnet 在连接失败后会异步补发 DisconnectedAsync；留出事件窗口，
            // 验证通道与页面均保留具体错误原因而非被 "Disconnected" 覆写。
            Thread.Sleep(200);
            var channelError = isolated.Status;
            Assert.StartsWith("Error: ", channelError, StringComparison.OrdinalIgnoreCase);
            var reason = channelError["Error: ".Length..];
            Assert.False(string.IsNullOrWhiteSpace(reason), channelError);
            // 失败错误已武装保护，后续 DisconnectedAsync 不得覆盖它。
            Assert.Equal(channelError, GetField<string?>(isolated, "_connectError"));

            var rebuilt = Build(page);
            var failedStatus = GetField<string>(page, "_status") ?? "";
            Assert.StartsWith(ErrorPrefix(), failedStatus, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(reason, failedStatus, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(ErrorPrefix(), TextOf(rebuilt), StringComparison.OrdinalIgnoreCase);
            Assert.Contains(reason, TextOf(rebuilt), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(L("ArcStatusConnecting", "Connecting..."), failedStatus);
            Assert.DoesNotContain(L("ArcStatusDisconnected", "Disconnected"), failedStatus);
        }
        finally
        {
            OnUnmountMethod.Invoke(page, null);
            SetField(page, "_mqtt", originalMqtt);
            setting.mqttServer = original.mqttServer;
            setting.mqttPort = original.mqttPort;
            setting.mqttTLS = original.mqttTLS;
            setting.mqttWs = original.mqttWs;
            setting.mqttCleanSession = original.mqttCleanSession;
            setting.mqttUser = original.mqttUser;
            setting.mqttPassword = original.mqttPassword;
            setting.mqttSubscribeTopic = original.mqttSubscribeTopic;
            setting.mqttPublishTopic = original.mqttPublishTopic;
            setting.mqttHex = original.mqttHex;
            setting.dataToSend = original.dataToSend;
            setting.Save();
        }
    }

    [Fact]
    public void MqttPage_QosSelectors_AreConsumedAndBounded()
    {
        var page = new MqttPage();
        var root = Build(page);
        var publishCombo = FindComboNearWatermark(root, L("ArcPublishTopic", "Publish topic"));
        var subscribeCombo = FindComboNearWatermark(root, L("ArcSubscribeTopic", "Subscribe topic"));

        SetCallback(subscribeCombo, "SelectedIndexChanged", 2);
        SetCallback(publishCombo, "SelectedIndexChanged", 1);
        Assert.Equal(2, GetField<int>(page, "_subscribeQos"));
        Assert.Equal(1, GetField<int>(page, "_publishQos"));

        SetCallback(subscribeCombo, "SelectedIndexChanged", -1);
        SetCallback(publishCombo, "SelectedIndexChanged", 99);
        Assert.Equal(0, GetField<int>(page, "_subscribeQos"));
        Assert.Equal(2, GetField<int>(page, "_publishQos"));
    }

    [Fact]
    public void NetLabPage_SixProtocolOptionsAndSendKickFeedback_AreWiredToChannel()
    {
        var page = new NetLabPage();
        using var channel = NetLabChannel.Create();
        var original = GetField<NetLabChannel>(page, "_channel");
        SetField(page, "_channel", channel);
        try
        {
            var root = Build(page);
            var buttons = Walk(root).OfType<ArcButton>().ToArray();
            foreach (var option in NetLabServerOptions.All)
            {
                var label = L(option.LabelKey, option.LabelFallback);
                Assert.Contains(buttons, b => TextOf(b) == label && GetProp(b, "OnClick") is not null);
            }
            Assert.Equal(6, NetLabServerOptions.All.Count);
            Assert.Equal(new[] { "tcp", "ssl-tcp", "udp", "tcp", "udp", "tls" },
                NetLabServerOptions.All.Select(o => o.RequestType));
            Assert.Equal(new[] { false, false, false, true, true, true },
                NetLabServerOptions.All.Select(o => o.Ipv6));
            Assert.Equal(new[]
                {
                    NetLabProtocol.LegacyEndpoint, NetLabProtocol.LegacyEndpoint, NetLabProtocol.LegacyEndpoint,
                    NetLabProtocol.Ipv6Endpoint, NetLabProtocol.Ipv6Endpoint, NetLabProtocol.Ipv6Endpoint,
                }, NetLabServerOptions.All.Select(o => o.Endpoint));

            // 客户端列表 0/1/2 多场景交叉验证。
            var emptyCombo = Walk(Build(page)).OfType<ComboBox>().Single();
            Assert.Equal(-1, IntProp(emptyCombo, "DefaultSelectedIndex"));
            channel.ProcessIncomingMessage("{\"action\":\"client\",\"client\":\"c1\"}", false);
            var oneCombo = Walk(Build(page)).OfType<ComboBox>().Single();
            Assert.Equal(new object[] { "c1" }, ItemsOf(oneCombo));
            Assert.Equal("c1", GetField<string>(page, "_selectedClient"));
            channel.ProcessIncomingMessage("{\"action\":\"client\",\"client\":\"c2\"}", false);
            var twoCombo = Walk(Build(page)).OfType<ComboBox>().Single();
            Assert.Equal(new object[] { "c1", "c2" }, ItemsOf(twoCombo));
            // 新客户端接入时保留已选中的 "c1"（对齐旧 UI 仅在当前选中为空时自动选首个），
            // 用户主动选择第二项后才切换到 "c2"。
            Assert.Equal(0, IntProp(twoCombo, "DefaultSelectedIndex"));
            SetCallback(twoCombo, "SelectedIndexChanged", 1);
            Assert.Equal("c2", GetField<string>(page, "_selectedClient"));

            // 发送/踢出真实进入通道，未连接时给出可见错误反馈。
            var payloadRoot = Build(page);
            SetCallback(FindTextBox(payloadRoot, L("ArcPayload", "Payload")), "TextChanged", "41 42");
            SetCallback(Walk(payloadRoot).OfType<CheckBox>().Single(), "IsCheckedChanged", true);
            Click(FindButton(Build(page), L("NetSendDataButton", "Send")));
            var afterSend = Build(page);
            Assert.Contains("sent error: not connected", GetField<string>(page, "_status") ?? "");
            Assert.Contains("sent error: not connected", TextOf(afterSend));

            Click(FindButton(afterSend, L("KickClientButton", "Kick Client")));
            Build(page);
            Assert.Contains("kick error: not connected", GetField<string>(page, "_status") ?? "");
        }
        finally
        {
            SetField(page, "_channel", original);
        }
    }

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static string ErrorPrefix() => string.Format(L("ArcStatusError", "Error: {0}"), "");

    private static Node Build(Component page) => (Node)BuildMethod.Invoke(page, null)!;

    private static IEnumerable<Node> Walk(Node node)
    {
        yield return node;
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable children)
            yield break;
        foreach (var child in children)
            if (child is Node childNode)
                foreach (var descendant in Walk(childNode))
                    yield return descendant;
    }

    private static string TextOf(Node node) =>
        string.Concat(Walk(node).OfType<TextNode>().Select(n => n.Text));

    private static ArcButton FindButton(Node root, string label) =>
        Walk(root).OfType<ArcButton>().Single(b => TextOf(b) == label);

    private static TextBox FindTextBox(Node root, string watermark) =>
        Walk(root).OfType<TextBox>().Single(b => string.Equals(b.Watermark, watermark, StringComparison.Ordinal));

    private static ComboBox FindComboNearWatermark(Node root, string watermark)
    {
        foreach (var panel in Walk(root).OfType<StackPanel>())
        {
            var children = Children(panel).ToArray();
            if (children.OfType<TextBox>().Any(b => string.Equals(b.Watermark, watermark, StringComparison.Ordinal)))
                return children.OfType<ComboBox>().Single();
        }
        throw new InvalidOperationException($"ComboBox near watermark '{watermark}' not found");
    }

    private static CheckBox FindCheckBoxNearWatermark(Node root, string watermark)
    {
        foreach (var panel in Walk(root).OfType<StackPanel>())
        {
            var children = Children(panel).ToArray();
            if (children.OfType<TextBox>().Any(b => string.Equals(b.Watermark, watermark, StringComparison.Ordinal)))
                return children.OfType<CheckBox>().Single();
        }
        throw new InvalidOperationException($"CheckBox near watermark '{watermark}' not found");
    }

    private static object[] Children(Node node) =>
        node.GetType().GetProperty("Children")?.GetValue(node) is IEnumerable list
            ? list.Cast<object>().Where(o => o is not null).ToArray()!
            : Array.Empty<object>();

    private static object[] ItemsOf(ComboBox combo) =>
        (combo.ItemsSource as IEnumerable)?.Cast<object>().ToArray() ?? Array.Empty<object>();

    private static void SetCallback(object control, string propertyName, object? value)
    {
        var callback = control.GetType().GetProperty(propertyName)?.GetValue(control) as Delegate;
        Assert.NotNull(callback);
        callback!.DynamicInvoke(new[] { value });
    }

    private static void Click(ArcButton button)
    {
        var callback = GetProp(button, "OnClick") as Delegate;
        Assert.NotNull(callback);
        callback!.DynamicInvoke(new object?[] { null });
    }

    private static object? GetProp(object obj, string name) =>
        obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj);

    private static bool BoolProp(object obj, string name) => GetProp(obj, name) is true;

    private static int IntProp(object obj, string name) =>
        (int)(obj.GetType().GetProperty(name)?.GetValue(obj) ?? -1);

    private static T GetField<T>(object target, string name) =>
        (T)FieldOf(target, name).GetValue(target)!;

    private static void SetField(object target, string name, object? value) =>
        FieldOf(target, name).SetValue(target, value);

    private static FieldInfo FieldOf(object target, string name)
    {
        var field = target.GetType().GetField(name,
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(field);
        return field!;
    }

    private static Dictionary<NetworkChannelKind, NetworkChannel> GetChannels() =>
        (Dictionary<NetworkChannelKind, NetworkChannel>)typeof(NetworkPage)
            .GetField("_channels", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

    private static (NetworkChannelKind Kind, NetworkChannel Channel)[] SnapshotChannels() =>
        GetChannels().Select(kv => (kv.Key, kv.Value)).ToArray();

    private static void RestoreChannels((NetworkChannelKind Kind, NetworkChannel Channel)[] saved)
    {
        var channels = GetChannels();
        var savedKinds = saved.Select(s => s.Kind).ToHashSet();
        foreach (var kv in channels.ToArray())
            if (!savedKinds.Contains(kv.Key))
            {
                kv.Value.Dispose();
                channels.Remove(kv.Key);
            }
        foreach (var (kind, channel) in saved)
            channels[kind] = channel;
    }

    private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count)
    {
        var result = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = stream.ReadAsync(result, offset, count - offset);
            Assert.Same(read, await Task.WhenAny(read, Task.Delay(3000)));
            var n = await read;
            if (n == 0) break;
            offset += n;
        }
        return result[..offset];
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
            Thread.Sleep(20);
        return condition();
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class ThrowingWriteStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new IOException("simulated transport failure");
    }
}
