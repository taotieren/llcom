using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Llcom.Arc.Services;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// Unix PTY 平台加固回归测试：FD_CLOEXEC、poll revents 分类、主串口独占性检查。
/// 纯逻辑与 fcntl 用例在任意平台可运行；真实 devpts 用例仅在 /dev/ptmx 可用时执行。
/// </summary>
public sealed class PtyBridgePlatformTests : IDisposable
{
    private const BindingFlags NestedFlags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly Type NativePtyType = typeof(PtyBridgeService)
        .GetNestedType("NativePty", BindingFlags.NonPublic)!;

    private static readonly Type IoActionType = typeof(PtyBridgeService)
        .GetNestedType("IoAction", BindingFlags.NonPublic)!;

    private readonly string _savedCulture = LanguageService.Instance.Culture;

    public void Dispose()
    {
        if (!string.Equals(LanguageService.Instance.Culture, _savedCulture, StringComparison.Ordinal))
            LanguageService.Instance.Load(_savedCulture);
    }

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int Fcntl(int fd, int cmd, int arg);

    private static object Call(string methodName, params object?[] args)
    {
        var method = NativePtyType.GetMethod(methodName, NestedFlags)
            ?? throw new MissingMethodException($"NativePty.{methodName} not found");
        return method.Invoke(null, args)!;
    }

    private static object CallService(string methodName, params object?[] args)
    {
        var method = typeof(PtyBridgeService).GetMethod(methodName, NestedFlags)
            ?? throw new MissingMethodException($"PtyBridgeService.{methodName} not found");
        return method.Invoke(null, args)!;
    }

    private static string IoActionName(object value) => Enum.GetName(IoActionType, value) ?? value.ToString() ?? "";

    private static bool WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(20);
        }
        return condition();
    }

    private static byte[] ReadWithTimeout(Stream stream, int expectedLength, int timeoutMs = 3000)
    {
        var buffer = new byte[expectedLength];
        var task = Task.Run(() =>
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
        Assert.True(task.Wait(timeoutMs), "Timed out waiting for bytes from PTY slave.");
        return task.Result;
    }

    private static void SetBusyDetector(Func<string, bool>? detector)
    {
        var field = typeof(PtyBridgeService).GetField("MainSerialPortBusyDetector", NestedFlags);
        Assert.NotNull(field);
        field!.SetValue(null, detector);
    }

    [Fact]
    public void FdCloexecHelper_SetsFlagOnUnixFd()
    {
        if (!PtyBridgeService.IsPlatformSupported) return;

        using var file = File.OpenRead("/dev/null");
        var fd = file.SafeFileHandle.DangerousGetHandle().ToInt32();
        Assert.True(fd >= 0);

        // 先清除已有 FD_CLOEXEC，再验证生产 helper 确实把它置上。
        Assert.Equal(0, Fcntl(fd, 2, 0));
        Assert.False(Convert.ToBoolean(Call("HasCloseOnExec", fd)));
        Call("SetCloseOnExec", fd);
        Assert.True(Convert.ToBoolean(Call("HasCloseOnExec", fd)));
        Assert.Equal(1, Fcntl(fd, 1, 0) & 1);
    }

    [Fact]
    public void OpenRawPtyCore_SetsCloseOnExecOnBothMasterAndSlave()
    {
        if (!PtyBridgeService.IsNativePtyAvailable) return;

        var result = Call("OpenRawPtyCore");
        var master = (int)result.GetType().GetField("MasterFd")!.GetValue(result)!;
        var slave = (int)result.GetType().GetField("SlaveFd")!.GetValue(result)!;
        try
        {
            Assert.True(master >= 0 && slave >= 0);
            Assert.True(Convert.ToBoolean(Call("HasCloseOnExec", master)), "master fd missing FD_CLOEXEC");
            Assert.True(Convert.ToBoolean(Call("HasCloseOnExec", slave)), "slave fd missing FD_CLOEXEC");

            var fGetFl = (int)NativePtyType.GetField("FGetFl", NestedFlags)!.GetValue(null)!;
            var oNonBlock = OperatingSystem.IsMacOS()
                ? (int)NativePtyType.GetField("ONonBlockMacOs", NestedFlags)!.GetValue(null)!
                : (int)NativePtyType.GetField("ONonBlockLinux", NestedFlags)!.GetValue(null)!;
            Assert.NotEqual(0, Fcntl(master, fGetFl, 0) & oNonBlock);
        }
        finally
        {
            Call("Close", slave);
            Call("Close", master);
        }
    }

    [Fact]
    public void ValidatePollRevents_PollNvalIsFatalWhileHangupIsWaiting()
    {
        var pollNval = (short)NativePtyType.GetField("PollNval", NestedFlags)!.GetValue(null)!;
        var pollHup = (short)NativePtyType.GetField("PollHup", NestedFlags)!.GetValue(null)!;
        var pollErr = (short)NativePtyType.GetField("PollErr", NestedFlags)!.GetValue(null)!;
        var pollIn = (short)NativePtyType.GetField("PollIn", NestedFlags)!.GetValue(null)!;

        Assert.Contains("POLLNVAL", Convert.ToString(CallService("ValidatePollRevents", pollNval)));
        Assert.Contains("POLLNVAL", Convert.ToString(CallService("ValidatePollRevents", (short)((ushort)pollIn | (ushort)pollNval))));
        Assert.Null(CallService("ValidatePollRevents", pollHup));
        Assert.Null(CallService("ValidatePollRevents", pollErr));
        Assert.Null(CallService("ValidatePollRevents", (short)((ushort)pollHup | (ushort)pollErr | (ushort)pollIn)));
    }

    [Fact]
    public void ClassifyMasterRead_DistinguishesWaitingFromFatal()
    {
        var eio = (int)NativePtyType.GetField("Eio", NestedFlags)!.GetValue(null)!;
        var ebadf = (int)NativePtyType.GetField("Ebadf", NestedFlags)!.GetValue(null)!;
        var eagainLinux = (int)NativePtyType.GetField("EagainLinux", NestedFlags)!.GetValue(null)!;
        var eagainMacOs = (int)NativePtyType.GetField("EagainMacOs", NestedFlags)!.GetValue(null)!;

        Assert.Equal("Data", ReadAction(4, 0, 0x1, false));
        Assert.Equal("Data", ReadAction(5000, 0, 0x11, true));
        Assert.Equal("Wait", ReadAction(-1, eio, 0x19, true));
        Assert.Equal("Wait", ReadAction(-1, eagainLinux, 0x10, true));
        Assert.Equal("Wait", ReadAction(-1, eagainMacOs, 0x10, true));
        Assert.Equal("Wait", ReadAction(0, 0, 0x10, true));
        Assert.StartsWith("Fail", ReadAction(-1, ebadf, 0x20, true));
        Assert.StartsWith("Fail", ReadAction(-1, 6, 0x8, true));
    }

    private static string ReadAction(nint read, int errno, short revents, bool hangup)
    {
        var args = new object?[] { read, errno, revents, hangup, null };
        var action = CallService("ClassifyMasterRead", args);
        return IoActionName(action) + (args[4] is string msg ? ":" + msg : "");
    }

    [Fact]
    public void ClassifyMasterWrite_DistinguishesWaitingFromFatal()
    {
        var eio = (int)NativePtyType.GetField("Eio", NestedFlags)!.GetValue(null)!;
        var ebadf = (int)NativePtyType.GetField("Ebadf", NestedFlags)!.GetValue(null)!;
        var eagainLinux = (int)NativePtyType.GetField("EagainLinux", NestedFlags)!.GetValue(null)!;
        var eagainMacOs = (int)NativePtyType.GetField("EagainMacOs", NestedFlags)!.GetValue(null)!;

        Assert.Equal("Data", WriteAction(3, 0));
        Assert.Equal("Wait", WriteAction(0, 0));
        Assert.Equal("Wait", WriteAction(-1, eio));
        Assert.Equal("Wait", WriteAction(-1, eagainLinux));
        Assert.Equal("Wait", WriteAction(-1, eagainMacOs));
        Assert.StartsWith("Fail", WriteAction(-1, ebadf));
        Assert.StartsWith("Fail", WriteAction(-1, 6));
    }

    private static string WriteAction(nint written, int errno)
    {
        var args = new object?[] { written, errno, null };
        var action = CallService("ClassifyMasterWrite", args);
        return IoActionName(action) + (args[2] is string msg ? ":" + msg : "");
    }

    [Theory]
    [InlineData("/dev/ttyUSB0", "/dev/ttyUSB0", true)]
    [InlineData("/dev/ttyUSB0", " /dev/ttyUSB0 ", true)]
    [InlineData("/dev/ttyUSB0", "/dev/ttyUSB1", false)]
    [InlineData("", "/dev/ttyUSB0", false)]
    [InlineData(null, "/dev/ttyUSB0", false)]
    public void IsSameOpenPort_ComparesNormalizedPortNames(string? openPort, string requestedPort, bool expected)
    {
        Assert.Equal(expected, Convert.ToBoolean(CallService("IsSameOpenPort", openPort, requestedPort)));
    }

    [Theory]
    [InlineData("zh-CN", "请先断开主串口连接")]
    [InlineData("en-US", "disconnect the main serial connection")]
    public void Start_BusyMainSerialPort_RejectsWithActionableLocalizedError(string culture, string expectedText)
    {
        LanguageService.Instance.Load(culture);
        SetBusyDetector(_ => true);
        try
        {
            using var service = PtyBridgeService.CreateInstance();
            using var fake = new FakeSerialTransport();
            Assert.False(service.Start("/dev/null", 115200, 0, 8, 1, fake));
            Assert.Equal(PtyBridgeState.Error, service.Status.State);
            Assert.Null(service.Status.SlavePath);
            Assert.Contains(expectedText, service.Status.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("/dev/null", service.Status.Error, StringComparison.Ordinal);
            Assert.True(fake.IsOpen, "Busy port must be rejected before opening the transport.");
        }
        finally
        {
            SetBusyDetector(null);
        }
    }

    [Fact]
    public void Start_WhenMainSerialPortIsFree_ProceedsToNativePty()
    {
        SetBusyDetector(_ => false);
        try
        {
            using var service = PtyBridgeService.CreateInstance();
            using var fake = new FakeSerialTransport();
            var started = service.Start("/dev/null", 115200, 0, 8, 1, fake);
            Assert.Equal(PtyBridgeService.IsNativePtyAvailable, started);
            if (started)
            {
                Assert.Equal(PtyBridgeState.Running, service.Status.State);
                service.Stop();
                Assert.Equal(PtyBridgeState.Idle, service.Status.State);
            }
            else
            {
                Assert.Equal(PtyBridgeState.Error, service.Status.State);
                Assert.Contains("open(/dev/ptmx) failed", service.Status.Error, StringComparison.Ordinal);
            }
        }
        finally
        {
            SetBusyDetector(null);
        }
    }

    [Fact]
    public void RealPty_PollNval_MarksSessionErrorInsteadOfStayingRunning()
    {
        if (!PtyBridgeService.IsNativePtyAvailable) return;

        using var service = PtyBridgeService.CreateInstance();
        using var fake = new FakeSerialTransport();
        Assert.True(service.Start("/dev/null", 115200, 0, 8, 1, fake), service.Status.Error);

        var sessionField = typeof(PtyBridgeService).GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var session = sessionField.GetValue(service)!;
        var masterFdField = session.GetType().GetField("MasterFd")!;
        var fd = (int)masterFdField.GetValue(session)!;
        masterFdField.SetValue(session, -1);
        Call("Close", fd);

        Assert.True(WaitUntil(() => service.Status.State == PtyBridgeState.Error),
            "Invalid master fd should transition the bridge to Error state.");
        Assert.Contains("POLLNVAL", service.Status.Error, StringComparison.Ordinal);

        service.Stop();
        Assert.Equal(PtyBridgeState.Idle, service.Status.State);
    }

    [Fact]
    public void RealPty_SlaveTemporarilyDisconnected_RemainsRunningAndRecovers()
    {
        if (!PtyBridgeService.IsNativePtyAvailable) return;

        using var service = PtyBridgeService.CreateInstance();
        using var fake = new FakeSerialTransport();
        Assert.True(service.Start("/dev/null", 115200, 0, 8, 1, fake), service.Status.Error);
        var slavePath = service.Status.SlavePath;
        Assert.NotNull(slavePath);

        var targetToDevice = Encoding.ASCII.GetBytes("AT\r\n");
        var deviceToTarget = Encoding.ASCII.GetBytes("OK\r\n");

        using (var first = new FileStream(slavePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            first.Write(targetToDevice, 0, targetToDevice.Length);
            first.Flush();
            Assert.True(WaitUntil(() => fake.WrittenBytes.AsSpan().SequenceEqual(targetToDevice)));
        }

        // slave 关闭后 master 会经历 POLLHUP/EIO 等待态，不能误判为致命错误。
        Thread.Sleep(250);
        Assert.Equal(PtyBridgeState.Running, service.Status.State);

        using (var second = new FileStream(slavePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            fake.RaiseDataReceived(deviceToTarget);
            Assert.Equal(deviceToTarget, ReadWithTimeout(second, deviceToTarget.Length));
        }

        Assert.Equal(PtyBridgeState.Running, service.Status.State);
        service.Stop();
        Assert.Equal(PtyBridgeState.Idle, service.Status.State);
    }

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
}
