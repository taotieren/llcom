using System.Net;
using System.Net.Sockets;
using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Services;
using Xunit;

namespace Llcom.Arc.Tests;

public class IntegrationTests
{
    [Fact]
    public async Task TcpChannel_ClientServerLoopback()
    {
        var port = GetFreeTcpPort();
        using var server = new NetworkChannel(NetworkChannelKind.TcpServer);
        using var client = new NetworkChannel(NetworkChannelKind.TcpClient);

        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.DataReceived += (_, args) =>
            received.TrySetResult(Encoding.UTF8.GetString(args.Data));

        server.StartTcpServer(port);
        client.StartTcpClient("127.0.0.1", port);
        WaitUntil(() => client.Status == "Connected" || server.Status.StartsWith("Connected"), TimeSpan.FromSeconds(3));

        client.SendText("hello", false);

        var completed = await Task.WhenAny(received.Task, Task.Delay(3000));
        Assert.Same(received.Task, completed);
        Assert.Equal("hello", await received.Task);
    }

    [Fact]
    public async Task TcpServer_BroadcastsToMultipleClients()
    {
        var port = GetFreeTcpPort();
        using var server = new NetworkChannel(NetworkChannelKind.TcpServer);
        using var clientA = new NetworkChannel(NetworkChannelKind.TcpClient);
        using var clientB = new NetworkChannel(NetworkChannelKind.TcpClient);

        var serverMessages = new Queue<string>();
        var serverLock = new object();
        server.DataReceived += (_, args) =>
        {
            lock (serverLock)
                serverMessages.Enqueue(Encoding.UTF8.GetString(args.Data));
        };

        var aReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        clientA.DataReceived += (_, args) => aReceived.TrySetResult(Encoding.UTF8.GetString(args.Data));
        clientB.DataReceived += (_, args) => bReceived.TrySetResult(Encoding.UTF8.GetString(args.Data));

        server.StartTcpServer(port);
        clientA.StartTcpClient("127.0.0.1", port);
        clientB.StartTcpClient("127.0.0.1", port);
        WaitUntil(() => clientA.Status == "Connected" && clientB.Status == "Connected", TimeSpan.FromSeconds(3));

        clientA.SendText("from-a", false);
        clientB.SendText("from-b", false);
        WaitUntil(() =>
        {
            lock (serverLock)
                return serverMessages.Count >= 2;
        }, TimeSpan.FromSeconds(3));

        server.SendText("broadcast", false);

        var allReceived = Task.WhenAll(aReceived.Task, bReceived.Task);
        var completed = await Task.WhenAny(allReceived, Task.Delay(3000));
        Assert.Same(allReceived, completed);
        Assert.Equal("broadcast", await aReceived.Task);
        Assert.Equal("broadcast", await bReceived.Task);
    }

    [Fact]
    public async Task UdpChannel_HexLoopback()
    {
        var localPort = GetFreeUdpPort();
        var remotePort = GetFreeUdpPort();
        using var receiver = new NetworkChannel(NetworkChannelKind.Udp);
        using var sender = new NetworkChannel(NetworkChannelKind.Udp);

        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.DataReceived += (_, args) =>
            received.TrySetResult(HexCodec.ToHex(args.Data));

        receiver.StartUdp(localPort, "127.0.0.1", remotePort);
        sender.StartUdp(remotePort, "127.0.0.1", localPort);
        sender.SendText("DE AD BE EF", true);

        var completed = await Task.WhenAny(received.Task, Task.Delay(3000));
        Assert.Same(received.Task, completed);
        Assert.Equal("DE AD BE EF", await received.Task);
    }

    [Fact]
    public async Task UdpChannel_Loopback()
    {
        var localPort = GetFreeUdpPort();
        var remotePort = GetFreeUdpPort();
        using var receiver = new NetworkChannel(NetworkChannelKind.Udp);
        using var sender = new UdpClient();

        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.DataReceived += (_, args) =>
            received.TrySetResult(Encoding.UTF8.GetString(args.Data));

        receiver.StartUdp(localPort, "127.0.0.1", remotePort);
        var payload = Encoding.UTF8.GetBytes("udp-test");
        await sender.SendAsync(payload, payload.Length, new IPEndPoint(IPAddress.Loopback, localPort));

        var completed = await Task.WhenAny(received.Task, Task.Delay(3000));
        Assert.Same(received.Task, completed);
        Assert.Equal("udp-test", await received.Task);
    }

    [Fact]
    public void ReceiveConvertService_UsesCustomScript()
    {
        var scriptDir = Path.Combine(AppContext.BaseDirectory, "user_script_recv_convert");
        Directory.CreateDirectory(scriptDir);
        var scriptPath = Path.Combine(scriptDir, "test-recv-convert.lua");
        File.WriteAllText(scriptPath, "return { 0xAA, 0xBB }");

        try
        {
            var result = ReceiveConvertService.Convert(new byte[] { 0x01 }, "test-recv-convert");
            Assert.Equal(new byte[] { 0xAA, 0xBB }, result);
        }
        finally
        {
            LuaLoader.ClearRun();
            if (File.Exists(scriptPath)) File.Delete(scriptPath);
        }
    }

    [Fact]
    public void ReceiveConvertService_DefaultReturnsOriginalData()
    {
        var data = new byte[] { 0x01, 0x02 };
        Assert.Same(data, ReceiveConvertService.Convert(data, "default"));
    }

    [Fact]
    public void SendConvertService_UsesCustomScript()
    {
        var scriptDir = Path.Combine(AppContext.BaseDirectory, "user_script_send_convert");
        Directory.CreateDirectory(scriptDir);
        var scriptPath = Path.Combine(scriptDir, "test-send-convert.lua");
        File.WriteAllText(scriptPath, "return { 0xAA, 0xBB }");

        try
        {
            var result = SendConvertService.Convert(new byte[] { 0x01 }, "test-send-convert");
            Assert.Equal(new byte[] { 0xAA, 0xBB }, result);
        }
        finally
        {
            LuaLoader.ClearRun();
            if (File.Exists(scriptPath)) File.Delete(scriptPath);
        }
    }

    [Fact]
    public void SendConvertService_AppendsExtraEnterWhenEnabled()
    {
        var original = Llcom.Arc.Tools.Global.setting.extraEnter;
        Llcom.Arc.Tools.Global.setting.extraEnter = true;
        try
        {
            var result = SendConvertService.AppendExtraEnter(new byte[] { 0x41 });
            Assert.Equal(new byte[] { 0x41, 0x0D, 0x0A }, result);
        }
        finally
        {
            Llcom.Arc.Tools.Global.setting.extraEnter = original;
        }
    }

    [Fact]
    public void SerialAutoReconnectPolicy_OnlyReconnectsWhenNeeded()
    {
        var ports = new[] { "/dev/ttyUSB0" };

        Assert.True(SerialAutoReconnectPolicy.ShouldReconnect(false, true, false, "/dev/ttyUSB0", ports));
        Assert.False(SerialAutoReconnectPolicy.ShouldReconnect(true, true, false, "/dev/ttyUSB0", ports));
        Assert.False(SerialAutoReconnectPolicy.ShouldReconnect(false, false, false, "/dev/ttyUSB0", ports));
        Assert.False(SerialAutoReconnectPolicy.ShouldReconnect(false, true, true, "/dev/ttyUSB0", ports));
        Assert.False(SerialAutoReconnectPolicy.ShouldReconnect(false, true, false, "/dev/ttyUSB1", ports));
    }

    [Fact]
    public void LuaLoader_RunDefaultSendConvertScript()
    {
        var scriptDir = Path.Combine(AppContext.BaseDirectory, "user_script_send_convert");
        Directory.CreateDirectory(scriptDir);
        var scriptPath = Path.Combine(scriptDir, "test-passthrough.lua");
        File.WriteAllText(scriptPath, "return 'lua-ok'");

        try
        {
            var result = LuaLoader.Run("test-passthrough.lua");
            Assert.NotNull(result);
            Assert.Equal("lua-ok", Encoding.UTF8.GetString(result!));
        }
        finally
        {
            LuaLoader.ClearRun();
            if (File.Exists(scriptPath)) File.Delete(scriptPath);
        }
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
