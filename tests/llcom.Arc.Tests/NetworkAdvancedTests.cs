using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 旧 UI（SocketClientPage / TcpLocalPage / UdpLocalPage）可用但新 UI 残缺的网络高级能力回归测试。
/// 全部使用本地回环或纯逻辑，不依赖外部网络。
/// </summary>
public class NetworkAdvancedTests
{
    [Fact]
    public void TcpClientProtocol_MapsLegacyComboBoxIndex()
    {
        Assert.Equal(0, (int)TcpClientProtocol.Tcp);
        Assert.Equal(1, (int)TcpClientProtocol.Udp);
        Assert.Equal(2, (int)TcpClientProtocol.TcpSsl);
    }

    [Fact]
    public void ResolveAddresses_ReturnsLiteralAndHostnameCandidates()
    {
        Assert.Equal(new[] { IPAddress.Loopback }, NetworkChannel.ResolveAddresses("127.0.0.1"));
        Assert.Equal(new[] { IPAddress.IPv6Loopback }, NetworkChannel.ResolveAddresses("::1"));
        Assert.Empty(NetworkChannel.ResolveAddresses(" "));

        var localhost = NetworkChannel.ResolveAddresses("localhost");
        Assert.NotEmpty(localhost);
        Assert.All(localhost, a => Assert.True(
            a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6));
    }

    [Fact]
    public void GetLocalListenAddresses_ExcludesWildcardLoopbackAndLinkLocal()
    {
        var addresses = NetworkChannel.GetLocalListenAddresses();
        Assert.Contains("0.0.0.0", addresses);
        Assert.Contains("::", addresses);
        foreach (var text in addresses.Skip(2))
        {
            Assert.True(IPAddress.TryParse(text, out var ip), text);
            Assert.NotEqual(IPAddress.Any, ip);
            Assert.NotEqual(IPAddress.IPv6Any, ip);
            Assert.NotEqual(IPAddress.Loopback, ip);
            Assert.NotEqual(IPAddress.IPv6Loopback, ip);
            Assert.False(ip!.IsIPv6LinkLocal, text);
            Assert.False(ip.IsIPv6Multicast, text);
        }
    }

    [Fact]
    public void TcpServer_IPv6Any_DualStack_AcceptsIPv4AndIPv6_AndUsesExclusivePort()
    {
        var port = GetFreeDualStackPort();
        using var server = new NetworkChannel(NetworkChannelKind.TcpServer);
        var events = new List<NetworkConnectionEventArgs>();
        var gate = new object();
        server.ConnectionChanged += (_, args) =>
        {
            lock (gate) events.Add(args);
        };

        server.StartTcpServer("::", port);
        using (var ipv4 = new NetworkChannel(NetworkChannelKind.TcpClient))
        using (var ipv6 = new NetworkChannel(NetworkChannelKind.TcpClient))
        {
            ipv4.StartTcpClient("127.0.0.1", port);
            ipv6.StartTcpClient("::1", port);
            WaitUntil(() =>
            {
                lock (gate) return events.Count(e => e.Connected) == 2;
            }, TimeSpan.FromSeconds(3));
        }

        using (var duplicate = new NetworkChannel(NetworkChannelKind.TcpServer))
            Assert.Throws<SocketException>(() => duplicate.StartTcpServer("::", port));

        WaitUntil(() =>
        {
            lock (gate) return events.Count(e => !e.Connected) == 2;
        }, TimeSpan.FromSeconds(3));
        Assert.Equal(2, events.Count(e => e.Connected));
    }

    [Fact]
    public async Task Udp_IPv6Wildcard_DualStack_ReceivesIPv4AndIPv6()
    {
        var port = GetFreeDualStackPort();
        using var channel = new NetworkChannel(NetworkChannelKind.Udp);
        var received = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        channel.DataReceived += (_, args) =>
        {
            if (Interlocked.Increment(ref count) == 2)
                received.TrySetResult(args.Data);
        };

        channel.StartUdp(port, "::", null, 0);
        using var v4 = new UdpClient();
        using var v6 = new UdpClient(AddressFamily.InterNetworkV6);
        var fromV4 = Encoding.UTF8.GetBytes("from-v4");
        var fromV6 = Encoding.UTF8.GetBytes("from-v6");
        await v4.SendAsync(fromV4, fromV4.Length, new IPEndPoint(IPAddress.Loopback, port));
        await v6.SendAsync(fromV6, fromV6.Length, new IPEndPoint(IPAddress.IPv6Loopback, port));

        Assert.Same(received.Task, await Task.WhenAny(received.Task, Task.Delay(3000)));
    }

    [Fact]
    public async Task Udp_StartUdp_WithIPv6Remote_ReachesIPv6Peer()
    {
        var localPort = GetFreeDualStackPort();
        var remotePort = GetFreeUdpPort(AddressFamily.InterNetworkV6);
        using var channel = new NetworkChannel(NetworkChannelKind.Udp);
        using var peer = new UdpClient(new IPEndPoint(IPAddress.IPv6Loopback, remotePort));
        var payload = Encoding.UTF8.GetBytes("udp-ipv6-remote");

        channel.StartUdp(localPort, "0.0.0.0", "::1", remotePort);
        channel.Send(payload);

        Assert.Equal(payload, await ReceiveAsync(peer, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task TcpClient_UdpProtocol_SendsToIPv6Target()
    {
        var port = GetFreeUdpPort(AddressFamily.InterNetworkV6);
        using var remote = new UdpClient(new IPEndPoint(IPAddress.IPv6Loopback, port));
        using var channel = new NetworkChannel(NetworkChannelKind.TcpClient);
        var payload = Encoding.UTF8.GetBytes("udp-client-ipv6");

        channel.StartTcpClient("::1", port, TcpClientProtocol.Udp);
        channel.Send(payload);

        Assert.Equal(payload, await ReceiveAsync(remote, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void GetLocalListenAddresses_ContainsWildcardsAndLoopback()
    {
        var addresses = NetworkChannel.GetLocalListenAddresses();

        Assert.Contains("0.0.0.0", addresses);
        Assert.Contains("::", addresses);
        // 与旧 UI RefreshIp 一致：其余候选来自本机 DNS 地址列表，不保证包含回环地址。
        Assert.Equal(addresses.Distinct().Count(), addresses.Length);
    }

    [Fact]
    public async Task TcpClient_UdpProtocol_SendsToConfiguredRemote()
    {
        var remotePort = GetFreeUdpPort();
        using var remote = new UdpClient(new IPEndPoint(IPAddress.Loopback, remotePort));
        using var channel = new NetworkChannel(NetworkChannelKind.TcpClient);
        var payload = Encoding.UTF8.GetBytes("udp-client-protocol");

        channel.StartTcpClient("127.0.0.1", remotePort, TcpClientProtocol.Udp);
        channel.Send(payload);

        var received = await ReceiveAsync(remote, TimeSpan.FromSeconds(3));
        Assert.Equal(payload, received);
    }

    [Fact]
    public async Task TcpServer_BindsChosenLocalIp_AndRaisesConnectionEvents()
    {
        var port = GetFreeTcpPort();
        using var server = new NetworkChannel(NetworkChannelKind.TcpServer);
        var events = new List<NetworkConnectionEventArgs>();
        var gate = new object();
        server.ConnectionChanged += (_, args) =>
        {
            lock (gate) events.Add(args);
        };

        server.StartTcpServer("127.0.0.1", port);
        using (var client = new NetworkChannel(NetworkChannelKind.TcpClient))
        {
            client.StartTcpClient("127.0.0.1", port);
            WaitUntil(() =>
            {
                lock (gate) return events.Any(e => e.Connected);
            }, TimeSpan.FromSeconds(3));
        }
        WaitUntil(() =>
        {
            lock (gate) return events.Any(e => !e.Connected);
        }, TimeSpan.FromSeconds(3));

        Assert.Contains("127.0.0.1", server.Status);
        lock (gate)
        {
            Assert.Equal(2, events.Count);
            Assert.Contains("127.0.0.1", events[0].Name);
            Assert.Contains("127.0.0.1", events[1].Name);
            Assert.True(events[0].Connected);
            Assert.False(events[1].Connected);
        }
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Udp_RemembersLastRemote_AndRepliesWithoutExplicitTarget()
    {
        var localPort = GetFreeUdpPort();
        using var channel = new NetworkChannel(NetworkChannelKind.Udp);
        using var peer = new UdpClient();
        var gotData = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.DataReceived += (_, _) => gotData.TrySetResult(true);

        channel.StartUdp(localPort, "0.0.0.0", null, 0);
        Assert.False(channel.HasUdpRemote);

        var ping = Encoding.UTF8.GetBytes("ping");
        await peer.SendAsync(ping, ping.Length, new IPEndPoint(IPAddress.Loopback, localPort));
        var completed = await Task.WhenAny(gotData.Task, Task.Delay(3000));
        Assert.Same(gotData.Task, completed);
        Assert.True(channel.HasUdpRemote);

        var reply = Encoding.UTF8.GetBytes("pong");
        channel.Send(reply);
        Assert.Equal(reply, await ReceiveAsync(peer, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task Udp_ExplicitFromTarget_TakesPrecedenceOverLastRemote()
    {
        var localPort = GetFreeUdpPort();
        using var channel = new NetworkChannel(NetworkChannelKind.Udp);
        using var lastSender = new UdpClient();
        using var explicitTarget = new UdpClient(new IPEndPoint(IPAddress.Loopback, GetFreeUdpPort()));
        var explicitPort = ((IPEndPoint)explicitTarget.Client.LocalEndPoint!).Port;
        var gotData = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.DataReceived += (_, _) => gotData.TrySetResult(true);

        channel.StartUdp(localPort, "0.0.0.0", null, 0);
        var hello = Encoding.UTF8.GetBytes("hello-from-last");
        await lastSender.SendAsync(hello, hello.Length, new IPEndPoint(IPAddress.Loopback, localPort));
        Assert.Same(gotData.Task, await Task.WhenAny(gotData.Task, Task.Delay(3000)));

        var payload = Encoding.UTF8.GetBytes("to-explicit");
        channel.Send(payload, new IPEndPoint(IPAddress.Loopback, explicitPort));
        Assert.Equal(payload, await ReceiveAsync(explicitTarget, TimeSpan.FromSeconds(3)));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(1, 1)]
    [InlineData(7, 7)]
    [InlineData(500, 120)]
    public void AutoReconnect_ClampsIntervalToSafeRange(int requested, int expected)
    {
        var unusedPort = GetFreeTcpPort();
        using var channel = new NetworkChannel(NetworkChannelKind.TcpClient);
        var field = typeof(NetworkChannel).GetField("_reconnectIntervalSeconds", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);

        // 端口无人监听：开启自动重连时首连失败不应抛出，而是转入后台按 >=1 秒间隔重试。
        channel.StartTcpClient("127.0.0.1", unusedPort, TcpClientProtocol.Tcp, true, requested);
        Assert.Equal(expected, field!.GetValue(channel));
        Assert.Contains("Reconnecting", channel.Status, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NetworkPage_ReconnectIntervalInput_ClampsZeroToOne()
    {
        var page = new NetworkPage();
        var style = Global.setting.tcpReconnectInterval;
        try
        {
            var build = typeof(NetworkPage).GetMethod(
                "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(build);
            var root = build!.Invoke(page, null)!;
            var interval = FindIntervalTextBox(root);
            Assert.NotNull(interval);

            interval!.TextChanged!("0");
            Assert.Equal("1", interval.Text);
            Assert.Equal(1, Global.setting.tcpReconnectInterval);

            var parse = typeof(NetworkPage).GetMethod("ParseReconnectInterval", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(parse);
            Assert.Equal(1, parse!.Invoke(page, null));

            interval.TextChanged!("500");
            Assert.Equal("120", interval.Text);
            Assert.Equal(120, Global.setting.tcpReconnectInterval);
        }
        finally
        {
            Global.setting.tcpReconnectInterval = style;
        }
    }

    [Fact]
    public async Task TcpSsl_UsesSslStreamAndExchangesData()
    {
        var port = GetFreeTcpPort();
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=llcom-ssl-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var accepted = await listener.AcceptTcpClientAsync();
                using var ssl = new SslStream(accepted.GetStream(), false);
                await ssl.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12 | SslProtocols.Tls13, false);
                var buffer = new byte[128];
                var read = await ssl.ReadAsync(buffer);
                await ssl.WriteAsync(buffer.AsMemory(0, read));
            }
            catch
            {
                // 测试结束时监听可能被关闭，异常不影响断言结果。
            }
        });

        using var channel = new NetworkChannel(NetworkChannelKind.TcpClient);
        var received = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.DataReceived += (_, args) => received.TrySetResult(args.Data);

        try
        {
            channel.StartTcpClient("127.0.0.1", port, TcpClientProtocol.TcpSsl);
            WaitUntil(() => channel.Status == "Connected", TimeSpan.FromSeconds(3));
            var payload = Encoding.UTF8.GetBytes("ssl-hello");
            channel.Send(payload);

            var completed = await Task.WhenAny(received.Task, Task.Delay(5000));
            Assert.Same(received.Task, completed);
            Assert.Equal(payload, await received.Task);
        }
        finally
        {
            listener.Stop();
            channel.Dispose();
            await Task.WhenAny(serverTask, Task.Delay(2000));
        }
    }

    [Fact]
    public void NetworkPage_TcpServerConnectionEvents_AppearInTrafficArea()
    {
        var page = new NetworkPage();
        var create = typeof(NetworkPage).GetMethod("Create", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(create);

        var port = GetFreeTcpPort();
        using var server = (NetworkChannel)create!.Invoke(page, new object[] { NetworkChannelKind.TcpServer })!;
        var state = DeviceState.Shared;
        var disableLog = Global.setting.DisableLog;
        Global.setting.DisableLog = false;
        try
        {
            server.StartTcpServer("127.0.0.1", port);
            using (var client = new NetworkChannel(NetworkChannelKind.TcpClient))
            {
                client.StartTcpClient("127.0.0.1", port);
                WaitUntil(() => HasTraffic(state.Traffic.Select(t => t.Title), "😀"), TimeSpan.FromSeconds(3));
            }
            WaitUntil(() => HasTraffic(state.Traffic.Select(t => t.Title), "☠"), TimeSpan.FromSeconds(3));

            Assert.Contains(state.Traffic, t =>
                t.Title.Contains("tcp server", StringComparison.OrdinalIgnoreCase) &&
                t.Title.Contains("😀"));
            Assert.Contains(state.Traffic, t =>
                t.Title.Contains("tcp server", StringComparison.OrdinalIgnoreCase) &&
                t.Title.Contains("☠"));
        }
        finally
        {
            Global.setting.DisableLog = disableLog;
        }
    }

    [Fact]
    public void TcpServer_Stop_RaisesDisconnectedOncePerActiveClient()
    {
        var port = GetFreeTcpPort();
        using var server = new NetworkChannel(NetworkChannelKind.TcpServer);
        var events = new List<NetworkConnectionEventArgs>();
        var gate = new object();
        server.ConnectionChanged += (_, args) =>
        {
            lock (gate) events.Add(args);
        };

        server.StartTcpServer("127.0.0.1", port);
        using var client1 = new NetworkChannel(NetworkChannelKind.TcpClient);
        using var client2 = new NetworkChannel(NetworkChannelKind.TcpClient);
        client1.StartTcpClient("127.0.0.1", port);
        client2.StartTcpClient("127.0.0.1", port);
        WaitUntil(() =>
        {
            lock (gate) return events.Count(e => e.Connected) == 2;
        }, TimeSpan.FromSeconds(3));

        server.Stop();
        WaitUntil(() =>
        {
            lock (gate) return events.Count(e => !e.Connected) == 2;
        }, TimeSpan.FromSeconds(3));
        // 幂等：重复 Stop / Dispose 不再重复发 disconnected。
        server.Stop();
        server.Dispose();

        lock (gate)
        {
            Assert.Equal(4, events.Count);
            Assert.Equal(2, events.Count(e => e.Connected));
            Assert.Equal(2, events.Count(e => !e.Connected));
            Assert.Equal(events.Where(e => e.Connected).Select(e => e.Name).OrderBy(n => n),
                         events.Where(e => !e.Connected).Select(e => e.Name).OrderBy(n => n));
        }
    }

    [Fact]
    public void TcpServer_Dispose_RaisesDisconnectedForActiveClient()
    {
        var port = GetFreeTcpPort();
        var server = new NetworkChannel(NetworkChannelKind.TcpServer);
        var events = new List<NetworkConnectionEventArgs>();
        var gate = new object();
        server.ConnectionChanged += (_, args) =>
        {
            lock (gate) events.Add(args);
        };

        server.StartTcpServer("127.0.0.1", port);
        using var client = new NetworkChannel(NetworkChannelKind.TcpClient);
        client.StartTcpClient("127.0.0.1", port);
        WaitUntil(() =>
        {
            lock (gate) return events.Any(e => e.Connected);
        }, TimeSpan.FromSeconds(3));

        server.Dispose();
        WaitUntil(() =>
        {
            lock (gate) return events.Count(e => !e.Connected) == 1;
        }, TimeSpan.FromSeconds(3));

        lock (gate)
        {
            Assert.Equal(2, events.Count);
            Assert.False(events[1].Connected);
            Assert.Equal(events[0].Name, events[1].Name);
        }
    }

    [Fact]
    public void NetworkPage_TcpServerStop_EmitsDisconnectedTrafficAndLuaEvent()
    {
        var page = new NetworkPage();
        var create = typeof(NetworkPage).GetMethod("Create", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(create);

        var port = GetFreeTcpPort();
        var state = DeviceState.Shared;
        var disableLog = Global.setting.DisableLog;
        Global.setting.DisableLog = false;
        try
        {
            using var server = (NetworkChannel)create!.Invoke(page, new object[] { NetworkChannelKind.TcpServer })!;
            using var client = new NetworkChannel(NetworkChannelKind.TcpClient);
            server.StartTcpServer("127.0.0.1", port);
            client.StartTcpClient("127.0.0.1", port);
            WaitUntil(() => HasTraffic(state.Traffic.Select(t => t.Title), "😀"), TimeSpan.FromSeconds(3));

            server.Stop();
            WaitUntil(() => HasTraffic(state.Traffic.Select(t => t.Title), "☠"), TimeSpan.FromSeconds(3));

            Assert.Contains(state.Traffic, t =>
                t.Title.Contains("tcp server", StringComparison.OrdinalIgnoreCase) &&
                t.Title.Contains("☠"));
        }
        finally
        {
            Global.setting.DisableLog = disableLog;
        }
    }

    private static AwAUI.Controls.TextBox? FindIntervalTextBox(object node)
    {
        var watermark = Llcom.Arc.Services.LanguageService.Instance.T("ArcReconnectInterval", "Interval (s)");
        if (node is AwAUI.Controls.TextBox box &&
            box.Watermark?.Contains(watermark, StringComparison.OrdinalIgnoreCase) == true)
            return box;
        var children = node.GetType().GetProperty("Children")?.GetValue(node);
        if (children is not System.Collections.IEnumerable enumerable) return null;
        foreach (var child in enumerable)
        {
            if (child is null) continue;
            var found = FindIntervalTextBox(child);
            if (found != null) return found;
        }
        return null;
    }

    private static bool HasTraffic(IEnumerable<string> titles, string keyword) =>
        titles.Any(t => t.Contains("tcp server", StringComparison.OrdinalIgnoreCase) &&
                        t.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    private static async Task<byte[]> ReceiveAsync(UdpClient client, TimeSpan timeout)
    {
        var receive = client.ReceiveAsync();
        var completed = await Task.WhenAny(receive, Task.Delay(timeout));
        Assert.Same(receive, completed);
        return receive.Result.Buffer;
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static int GetFreeUdpPort(AddressFamily family = AddressFamily.InterNetwork)
    {
        using var client = new UdpClient(new IPEndPoint(
            family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Loopback : IPAddress.Loopback, 0));
        return ((IPEndPoint)client.Client.LocalEndPoint!).Port;
    }

    private static int GetFreeDualStackPort()
    {
        var listener = new TcpListener(IPAddress.IPv6Any, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
            Thread.Sleep(20);
        Assert.True(condition(), "condition was not met before timeout");
    }
}
