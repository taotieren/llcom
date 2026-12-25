using System.Text;
using Llcom.Arc.Services;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>PTY 桥接状态机与真实 Unix PTY 双向转发回归测试。</summary>
public sealed class PtyBridgeTests
{
    private sealed class FakeSerialTransport : IPtySerialTransport
    {
        private readonly object _gate = new();
        private readonly List<byte> _written = new();

        public bool IsOpen { get; private set; } = true;

        public event EventHandler<byte[]>? DataReceived;

        public byte[] WrittenBytes
        {
            get { lock (_gate) return _written.ToArray(); }
        }

        public void Write(byte[] data)
        {
            if (data == null || data.Length == 0) return;
            lock (_gate) _written.AddRange(data);
        }

        public void RaiseDataReceived(byte[] data) => DataReceived?.Invoke(this, data);

        public void Dispose() => IsOpen = false;
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(20);
        }
        return condition();
    }

    private static byte[] ReadWithTimeout(Stream stream, int expectedLength, int timeoutMs = 5000)
    {
        var buffer = new byte[expectedLength];
        var readTask = Task.Run(() =>
        {
            var total = 0;
            while (total < expectedLength)
            {
                var read = stream.Read(buffer, total, expectedLength - total);
                if (read <= 0) break;
                total += read;
            }
            return buffer[..total];
        });
        Assert.True(readTask.Wait(timeoutMs), "Timed out waiting for bytes from PTY slave.");
        return readTask.Result;
    }

    [Fact]
    public void IsPlatformSupported_MatchesCurrentOs()
    {
        Assert.Equal(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), PtyBridgeService.IsPlatformSupported);
        Assert.Equal(
            PtyBridgeService.IsPlatformSupported && File.Exists("/dev/ptmx"),
            PtyBridgeService.IsNativePtyAvailable);
    }

    [Fact]
    public void Start_InvalidPort_EntersErrorWithoutThrowing()
    {
        using var service = PtyBridgeService.CreateInstance();
        Assert.Equal(PtyBridgeState.Idle, service.Status.State);
        Assert.Null(service.Status.SlavePath);
        Assert.Null(service.Status.Error);

        // 不注入 transportOverride，逼迫生产路径打开不存在串口/或不支持平台，Start 必须吞掉异常。
        var started = service.Start("/dev/llcom-nonexistent-pty-test-port", 115200, 0, 8, 1);
        Assert.False(started);
        Assert.Equal(PtyBridgeState.Error, service.Status.State);
        Assert.Null(service.Status.SlavePath);
        Assert.False(string.IsNullOrWhiteSpace(service.Status.Error));

        service.Stop();
        Assert.Equal(PtyBridgeState.Idle, service.Status.State);
        Assert.Null(service.Status.SlavePath);
        Assert.Null(service.Status.Error);
    }

    [Fact]
    public void Start_WithoutNativePty_ReportsPtmxFailureReason()
    {
        if (PtyBridgeService.IsNativePtyAvailable) return;

        using var service = PtyBridgeService.CreateInstance();
        using var fake = new FakeSerialTransport();
        Assert.False(service.Start("/dev/null", 115200, 0, 8, 1, fake));
        Assert.Equal(PtyBridgeState.Error, service.Status.State);
        Assert.Null(service.Status.SlavePath);
        Assert.Contains(
            PtyBridgeService.IsPlatformSupported ? "open(/dev/ptmx) failed" : "requires Linux or macOS",
            service.Status.Error,
            StringComparison.Ordinal);
    }

    [Fact]
    public void StartStop_StateMachine_IsIdempotent()
    {
        using var service = PtyBridgeService.CreateInstance();
        var changes = 0;
        service.StatusChanged += (_, _) => Interlocked.Increment(ref changes);

        using var fake = new FakeSerialTransport();
        var started = service.Start("/dev/null", 115200, 0, 8, 1, fake);
        Assert.Equal(PtyBridgeService.IsNativePtyAvailable, started);

        if (started)
        {
            Assert.Equal(PtyBridgeState.Running, service.Status.State);
            Assert.Null(service.Status.Error);
            Assert.NotNull(service.Status.SlavePath);
            Assert.True(
                service.Status.SlavePath.StartsWith("/dev/pts/", StringComparison.Ordinal)
                || service.Status.SlavePath.StartsWith("/dev/ttys", StringComparison.Ordinal),
                $"Unexpected slave path: {service.Status.SlavePath}");
        }
        else
        {
            Assert.Equal(PtyBridgeState.Error, service.Status.State);
            Assert.False(string.IsNullOrWhiteSpace(service.Status.Error));
        }
        var afterStart = Volatile.Read(ref changes);
        Assert.True(afterStart >= 1);

        service.Stop();
        Assert.Equal(PtyBridgeState.Idle, service.Status.State);
        Assert.Null(service.Status.SlavePath);
        Assert.Null(service.Status.Error);
        var afterStop = Volatile.Read(ref changes);

        service.Stop();
        Assert.Equal(PtyBridgeState.Idle, service.Status.State);
        Assert.Equal(afterStop, Volatile.Read(ref changes));

        if (PtyBridgeService.IsNativePtyAvailable)
        {
            using var second = new FakeSerialTransport();
            Assert.True(service.Start("/dev/null", 9600, 0, 8, 1, second));
            Assert.Equal(PtyBridgeState.Running, service.Status.State);
            service.Stop();
            Assert.Equal(PtyBridgeState.Idle, service.Status.State);
        }
    }

    [Fact]
    public void RealPty_RoundTrip_ForwardsBothDirectionsAndCountsBytes()
    {
        // 受限容器（如无 devpts 挂载）不提供 /dev/ptmx，此时无法进行原生 PTY 集成测试。
        if (!PtyBridgeService.IsNativePtyAvailable) return;

        var display = new List<(byte[] Data, bool Send)>();
        var displayGate = new object();
        using var service = PtyBridgeService.CreateInstance((data, send) =>
        {
            lock (displayGate) display.Add((data, send));
        });
        using var fake = new FakeSerialTransport();

        Assert.True(service.Start("/dev/null", 115200, 0, 8, 1, fake), $"Start failed: {service.Status.Error}");
        var slavePath = service.Status.SlavePath;
        Assert.NotNull(slavePath);

        var targetToDevice = Encoding.ASCII.GetBytes("AT+RST\r\n");
        var deviceToTarget = Encoding.ASCII.GetBytes("OK\r\nREADY\n");

        using (var slave = new FileStream(slavePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            slave.Write(targetToDevice, 0, targetToDevice.Length);
            slave.Flush();

            Assert.True(WaitUntil(() => fake.WrittenBytes.AsSpan().SequenceEqual(targetToDevice)),
                "Target bytes did not reach the serial transport.");
            Assert.Equal(targetToDevice.Length, service.Status.TargetToDeviceBytes);

            fake.RaiseDataReceived(deviceToTarget);
            var received = ReadWithTimeout(slave, deviceToTarget.Length);
            Assert.Equal(deviceToTarget, received);
            Assert.Equal(deviceToTarget.Length, service.Status.DeviceToTargetBytes);
        }

        lock (displayGate)
        {
            Assert.Contains(display, item => item.Send && item.Data.AsSpan().SequenceEqual(targetToDevice));
            Assert.Contains(display, item => !item.Send && item.Data.AsSpan().SequenceEqual(deviceToTarget));
        }

        service.Stop();
        Assert.Equal(PtyBridgeState.Idle, service.Status.State);
        Assert.Null(service.Status.SlavePath);
        Assert.Null(service.Status.Error);
    }
}
