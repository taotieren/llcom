using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 验证 P0 修复：网络通道收发的数据进入主数据区，且旧 UI 的 Lua 通用通道已注册。
/// 全部为纯逻辑或本地回环测试，不依赖外部网络。
/// </summary>
public class NetworkTrafficTests
{
    [Fact]
    public void EncodeText_TextAndHex_MatchChannelSemantics()
    {
        Assert.Equal(Encoding.UTF8.GetBytes("hello"), NetworkChannel.EncodeText("hello", false));
        Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, NetworkChannel.EncodeText("DE AD BE EF", true));
    }

    [Theory]
    [InlineData("127.0.0.1:9000", "127.0.0.1", 9000)]
    [InlineData("[::1]:9001", "::1", 9001)]
    public void TryParseEndPoint_ParsesIPv4AndIPv6(string text, string expectedHost, int expectedPort)
    {
        Assert.True(NetworkChannel.TryParseEndPoint(text, out var endpoint));
        Assert.NotNull(endpoint);
        Assert.Equal(IPAddress.Parse(expectedHost), endpoint!.Address);
        Assert.Equal(expectedPort, endpoint.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-address")]
    [InlineData("127.0.0.1:not-port")]
    [InlineData("[::1")]
    public void TryParseEndPoint_RejectsInvalid(string text)
    {
        Assert.False(NetworkChannel.TryParseEndPoint(text, out var endpoint));
        Assert.Null(endpoint);
    }

    [Fact]
    public void NetworkPage_RegistersLegacyLuaChannels()
    {
        _ = new NetworkPage();

        var field = typeof(LuaApis).GetField("SendChannels", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var channels = field!.GetValue(null) as IDictionary;
        Assert.NotNull(channels);
        Assert.True(channels!.Contains("socket-client"));
        Assert.True(channels.Contains("tcp-server"));
        Assert.True(channels.Contains("udp-server"));
    }

    [Fact]
    public void TcpServerReceive_AppearsInTrafficArea()
    {
        var page = new NetworkPage();
        var create = typeof(NetworkPage).GetMethod("Create", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(create);

        var port = GetFreeTcpPort();
        using var server = (NetworkChannel)create!.Invoke(page, new object[] { NetworkChannelKind.TcpServer })!;
        using var client = new NetworkChannel(NetworkChannelKind.TcpClient);

        var payload = Encoding.UTF8.GetBytes("net-traffic-rx");
        TrafficEntry? captured = null;
        var state = DeviceState.Shared;
        var disableLog = Global.setting.DisableLog;
        Global.setting.DisableLog = false;
        EventHandler handler = (_, _) =>
        {
            var match = state.Traffic.FirstOrDefault(e =>
                !e.Send &&
                e.Data.Length == payload.Length &&
                e.Data.SequenceEqual(payload) &&
                e.Title.Contains("tcp server", StringComparison.OrdinalIgnoreCase));
            if (match is not null) captured = match;
        };
        state.Changed += handler;
        try
        {
            server.StartTcpServer(port);
            client.StartTcpClient("127.0.0.1", port);
            WaitUntil(() => server.Status.StartsWith("Connected", StringComparison.OrdinalIgnoreCase), TimeSpan.FromSeconds(3));
            client.SendText("net-traffic-rx", false);
            WaitUntil(() => captured is not null, TimeSpan.FromSeconds(3));
        }
        finally
        {
            state.Changed -= handler;
            Global.setting.DisableLog = disableLog;
        }

        Assert.NotNull(captured);
        Assert.Equal(payload, captured!.Data);
        Assert.False(captured.Send);
        Assert.Contains("6E 65 74", captured.Hex);
        Assert.True(captured.Time > DateTime.MinValue);
    }

    [Fact]
    public void LuaApiSend_AppearsInTrafficAreaAsSend()
    {
        var page = new NetworkPage();
        var channelField = typeof(NetworkPage).GetField("_channel", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(channelField);

        var receiverPort = GetFreeUdpPort();
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, receiverPort));
        using var channel = new NetworkChannel(NetworkChannelKind.Udp);
        channel.StartUdp(GetFreeUdpPort(), "127.0.0.1", receiverPort);
        channelField!.SetValue(page, channel);

        var payload = Encoding.UTF8.GetBytes("net-lua-send");
        TrafficEntry? captured = null;
        var state = DeviceState.Shared;
        var disableLog = Global.setting.DisableLog;
        Global.setting.DisableLog = false;
        EventHandler handler = (_, _) =>
        {
            var match = state.Traffic.FirstOrDefault(e =>
                e.Send &&
                e.Data.Length == payload.Length &&
                e.Data.SequenceEqual(payload) &&
                e.Title.Contains("udp", StringComparison.OrdinalIgnoreCase));
            if (match is not null) captured = match;
        };
        state.Changed += handler;
        try
        {
            Assert.True(LuaApis.Send("udp-server", payload, null));
            WaitUntil(() => captured is not null, TimeSpan.FromSeconds(3));
        }
        finally
        {
            state.Changed -= handler;
            Global.setting.DisableLog = disableLog;
        }

        Assert.NotNull(captured);
        Assert.Equal(payload, captured!.Data);
        Assert.True(captured.Send);
        Assert.Equal(HexCodec.ToHex(payload), captured.Hex);
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static int GetFreeUdpPort()
    {
        using var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)client.Client.LocalEndPoint!).Port;
    }

    private static void WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
            Thread.Sleep(20);
        Assert.True(condition(), "condition was not met before timeout");
    }
}
