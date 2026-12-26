using System.Collections;
using System.IO.Ports;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using LibUsbDotNet.Main;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;
using ArcButton = AwA.Arc.Button;

namespace Llcom.Arc.Tests;

/// <summary>
/// 串行口 / 串口监听 / USB / 曲线四页逐控件真实行为回归。
/// <para>通过反射驱动真实 Build() 生成的控件回调，不依赖桌面渲染后端或真实硬件；
/// 覆盖已修复的假控件（UsbPage 未连接发送、Hex 标签不可点、SerialMonitorPage 空路径复制按钮）
/// 以及旧 UI 语义对齐与平台限制的多场景交叉验证。</para>
/// </summary>
[CollectionDefinition("SerialUsbPlotUi", DisableParallelization = true)]
public sealed class SerialUsbPlotUiCollection { }

[Collection("SerialUsbPlotUi")]
public sealed class SerialUsbPlotEffectivenessTests : IDisposable
{
    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private readonly string _savedUartPort = Global.setting.uartPort;
    private readonly int _savedBaudRate = Global.setting.baudRate;
    private readonly int _savedParity = Global.setting.parity;
    private readonly int _savedDataBits = Global.setting.dataBits;
    private readonly int _savedStopBit = Global.setting.stopBit;
    private readonly bool _savedRts = Global.uart.Rts;
    private readonly bool _savedDtr = Global.uart.Dtr;
    private readonly string _savedCulture = LanguageService.Instance.Culture;

    public SerialUsbPlotEffectivenessTests()
    {
        // 固定英文文案，保证错误/状态子串断言不受其它测试切换语言的影响。
        LanguageService.Instance.Load("en-US");
        DeviceState.Shared.Clear();
        DeviceState.Shared.ClearPoints();
    }

    public void Dispose()
    {
        if (SerialConnectionService.Shared.IsOpen)
            SerialConnectionService.Shared.Disconnect();
        if (!string.IsNullOrWhiteSpace(_savedUartPort))
            SerialConnectionService.Shared.SelectPort(_savedUartPort);
        Global.setting.baudRate = _savedBaudRate;
        Global.setting.parity = _savedParity;
        Global.setting.dataBits = _savedDataBits;
        Global.setting.stopBit = _savedStopBit;
        Global.uart.Rts = _savedRts;
        Global.uart.Dtr = _savedDtr;
        Global.setting.Save();
        if (!string.Equals(LanguageService.Instance.Culture, _savedCulture, StringComparison.Ordinal))
            LanguageService.Instance.Load(_savedCulture);
        DeviceState.Shared.Clear();
        DeviceState.Shared.ClearPoints();
    }

    #region SerialPage

    [Fact]
    public void SerialPage_PortSelectionRefreshAndOpenClose_DriveRealUartWithFailureFeedback()
    {
        Assert.False(SerialConnectionService.Shared.IsOpen);
        var serial = SerialConnectionService.Shared;
        var page = new SerialPage();
        Call(page, "OnMount");
        try
        {
            // 显式指定不存在的端口，避免宿主机存在真实串口时被意外打开。
            // SelectPort 会把显式端口加入可见列表；不在 SelectPort 之后调用 RefreshPorts，
            // 因为无物理串口时 RefreshPorts 会将可见列表收敛为空（属于既有服务行为）。
            const string fakePort = "LLCOM_NONEXISTENT_TEST_PORT_9999";
            const string otherPort = "LLCOM_NONEXISTENT_TEST_PORT_8888";
            serial.SelectPort(fakePort);

            var root = Build(page);
            var port = FindPortCombo(root);
            var items = ItemsOf(port);
            var info = Assert.Single(items, i => GetProp<string>(i!, "Name") == fakePort);
            Assert.Equal(fakePort, GetProp<string>(info!, "Name"));
            Assert.True(port.ItemText is not null);
            Assert.Equal(fakePort, serial.SelectedPort);
            Assert.Equal(fakePort, Global.uart.GetName());
            Assert.Equal(fakePort, Global.setting.uartPort);

            // 端口下拉选择真实调用 SelectPort -> Global.uart.SetName + 持久化。
            serial.SelectPort(otherPort);
            root = Build(page);
            port = FindPortCombo(root);
            var fakeIndex = Array.FindIndex(ItemsOf(port), i => GetProp<string>(i!, "Name") == fakePort);
            Assert.True(fakeIndex >= 0);
            SelectCombo(port, fakeIndex);
            Assert.Equal(fakePort, serial.SelectedPort);
            Assert.Equal(fakePort, Global.uart.GetName());
            Assert.Equal(fakePort, Global.setting.uartPort);

            // 刷新按钮真实触发 SerialConnectionService.RefreshPorts()，并保留显式选中的端口名。
            var refreshes = 0;
            EventHandler onChanged = (_, _) => refreshes++;
            serial.Changed += onChanged;
            try
            {
                Click(FindButton(root, L("ArcRefresh", "Refresh")));
            }
            finally
            {
                serial.Changed -= onChanged;
            }
            Assert.True(refreshes >= 1);
            // 无物理串口时 ResolvePortSelection 返回空 SelectedPort 且不改写 uart 端口名。
            Assert.True(string.IsNullOrEmpty(serial.SelectedPort) || serial.SelectedPort == fakePort);
            Assert.Equal(fakePort, Global.uart.GetName());

            // 打开不存在端口时给出真实失败反馈（本页可见），且不伪造连接状态。
            // 有物理串口时 ConnectCore 尝试打开并报 "Open serial port failed"；
            // 无物理串口时 RefreshPorts 收敛列表后报 "No serial port available"。
            var openLabel = L("ArcOpenPort", "Open serial port");
            Click(FindButton(Build(page), openLabel));
            Assert.False(serial.IsOpen);
            var failure = DeviceState.Shared.Entries[0];
            Assert.True(failure.Contains("Open serial port failed", StringComparison.Ordinal)
                || failure.Contains(L("ArcNoSerialPort", "No serial port available"), StringComparison.Ordinal));
            var afterFail = Build(page);
            Assert.NotNull(FindButton(afterFail, openLabel));
            Assert.Contains(failure, TextOf(afterFail), StringComparison.Ordinal);
            // 刷新后清除过期错误提示。
            Click(FindButton(afterFail, L("ArcRefresh", "Refresh")));
            Assert.DoesNotContain(failure, TextOf(Build(page)), StringComparison.Ordinal);
        }
        finally
        {
            Call(page, "OnUnmount");
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(5, true)]
    [InlineData(8, true)]
    [InlineData(10_000_001, false)]
    [InlineData(int.MaxValue, false)]
    public void SerialPage_BaudRateBoundaries_ApplyToUartSettingOrReportFailure(int baudRate, bool expectedOk)
    {
        var saved = Global.setting.baudRate;
        try
        {
            var ok = Global.uart.TryApplyBaudRate(baudRate, out var message);
            Assert.Equal(expectedOk, ok);
            Assert.False(string.IsNullOrWhiteSpace(message));
            if (expectedOk)
                Assert.Equal(baudRate, Global.setting.baudRate);
            else
                Assert.Equal(saved, Global.setting.baudRate);
        }
        finally
        {
            Global.setting.baudRate = saved;
        }
    }

    [Theory]
    [InlineData(Uart.SerialParam.Parity, 0, true)]
    [InlineData(Uart.SerialParam.Parity, 1, true)]
    [InlineData(Uart.SerialParam.Parity, 2, true)]
    [InlineData(Uart.SerialParam.Parity, 99, false)]
    [InlineData(Uart.SerialParam.DataBits, 4, false)]
    [InlineData(Uart.SerialParam.DataBits, 5, true)]
    [InlineData(Uart.SerialParam.DataBits, 8, true)]
    [InlineData(Uart.SerialParam.DataBits, 9, false)]
    [InlineData(Uart.SerialParam.StopBits, 1, true)]
    [InlineData(Uart.SerialParam.StopBits, 2, true)]
    [InlineData(Uart.SerialParam.StopBits, 99, false)]
    public void SerialPage_LegacyUartParameters_ActOnUartSettingWithFailureFeedback(
        Uart.SerialParam param, int value, bool expectedOk)
    {
        var ok = Global.uart.TryApplySerialParam(param, value, out var message);
        Assert.Equal(expectedOk, ok);
        Assert.False(string.IsNullOrWhiteSpace(message));
        if (expectedOk)
        {
            Assert.Equal(value, param switch
            {
                Uart.SerialParam.Parity => Global.setting.parity,
                Uart.SerialParam.DataBits => Global.setting.dataBits,
                Uart.SerialParam.StopBits => Global.setting.stopBit,
                _ => throw new ArgumentOutOfRangeException(nameof(param)),
            });
        }
        else
        {
            Assert.True(Uart.IsSerialParamValid(param, param switch
            {
                Uart.SerialParam.Parity => Global.setting.parity,
                Uart.SerialParam.DataBits => Global.setting.dataBits,
                Uart.SerialParam.StopBits => Global.setting.stopBit,
                _ => throw new ArgumentOutOfRangeException(nameof(param)),
            }));
        }
    }

    [Fact]
    public void SerialPage_PlatformUnsupportedParityAndStopBits_ReportActionableHint()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.False(Uart.SupportsMarkSpaceParity);
        Assert.False(Uart.SupportsOnePointFiveStopBits);
        foreach (var value in new[] { (int)Parity.Mark, (int)Parity.Space })
        {
            Assert.False(Global.uart.TryApplySerialParam(Uart.SerialParam.Parity, value, out var message));
            Assert.Contains("Unix termios", message, StringComparison.Ordinal);
        }
        Assert.False(Global.uart.TryApplySerialParam(Uart.SerialParam.StopBits, (int)StopBits.OnePointFive, out var stopMessage));
        Assert.Contains("Unix termios", stopMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void SerialPage_RtsAndDtr_WriteRealUartLines(bool rts, bool dtr)
    {
        Global.uart.Rts = rts;
        Global.uart.Dtr = dtr;
        Assert.Equal(rts, Global.uart.Rts);
        Assert.Equal(dtr, Global.uart.Dtr);
        // 串口关闭时仅暂存电平，等待 OpenOnce 的 TrySetHandshakeLines 应用，不伪造硬件状态。
        Assert.False(Global.uart.IsOpen());
    }

    #endregion

    #region SerialMonitorPage

    [Fact]
    public void SerialMonitorPage_Linux_NoFakePidMonitorControls_CopyPathDisabledWithoutBridge()
    {
        if (OperatingSystem.IsWindows()) return;
        var status = SerialMonitorService.Detect();
        Assert.False(status.CanEnumerate);
        Assert.False(status.NativeCallsEnabled);
        Assert.Equal(SerialMonitorAvailability.UnsupportedPlatform, status.Availability);

        var page = new SerialMonitorPage();
        Call(page, "OnMount");
        try
        {
            var root = Build(page);
            var allText = TextOf(root);
            Assert.Contains(status.Summary, allText, StringComparison.Ordinal);
            Assert.Contains(status.Reason, allText, StringComparison.Ordinal);
            Assert.Contains(status.Suggestion, allText, StringComparison.Ordinal);
            // 旧版 PID 输入与启动/停止监听按钮不存在；没有可点却无行为的假刷新按钮。
            Assert.DoesNotContain(Walk(root).OfType<ArcButton>(),
                b => TextOf(b) == L("SerialMonitorRefresh", "Refresh process and serial list"));
            Assert.DoesNotContain(Walk(root).OfType<ArcButton>(),
                b => TextOf(b) == L("SerialMonitorStart", "Start monitor"));
            Assert.DoesNotContain(Walk(root).OfType<ComboBox>(),
                c => ItemsOf(c).Any(i => i is string s && s.Contains('[') && s.Contains(']')));

            var bridge = FindSection(root, L("ArcPtyBridgeSection", "PTY bridge"));
            var copy = FindButton(bridge, L("ArcPtyBridgeCopyPath", "Copy path"));
            var expectedPorts = new SerialPortCatalog().ListPorts();
            var start = FindButton(bridge, L("ArcPtyBridgeStart", "Start PTY bridge"));
            Assert.Equal(PtyBridgeService.IsNativePtyAvailable && expectedPorts.Count > 0, !Disabled(start));
            Assert.Equal(string.IsNullOrWhiteSpace(PtyBridgeService.Shared.Status.SlavePath), Disabled(copy));
            Assert.NotNull(FindButton(bridge, L("ArcPtyBridgeStop", "Stop PTY bridge")));
        }
        finally
        {
            Call(page, "OnUnmount");
        }
    }

    [Fact]
    public void SerialMonitorPage_CopyPath_EnabledOnlyWhenSlavePathExists()
    {
        if (!PtyBridgeService.IsPlatformSupported) return;
        var shared = PtyBridgeService.Shared;
        var stateField = FieldOf(shared, "_state");
        var pathField = FieldOf(shared, "_slavePath");
        var savedState = stateField.GetValue(shared);
        var savedPath = pathField.GetValue(shared);
        try
        {
            stateField.SetValue(shared, PtyBridgeState.Running);
            pathField.SetValue(shared, "/dev/pts/7");
            var root = Build(new SerialMonitorPage());
            var bridge = FindSection(root, L("ArcPtyBridgeSection", "PTY bridge"));
            Assert.False(Disabled(FindButton(bridge, L("ArcPtyBridgeCopyPath", "Copy path"))));
            Assert.Contains("/dev/pts/7", TextOf(bridge), StringComparison.Ordinal);

            pathField.SetValue(shared, "  ");
            root = Build(new SerialMonitorPage());
            bridge = FindSection(root, L("ArcPtyBridgeSection", "PTY bridge"));
            Assert.True(Disabled(FindButton(bridge, L("ArcPtyBridgeCopyPath", "Copy path"))));

            pathField.SetValue(shared, null);
            root = Build(new SerialMonitorPage());
            bridge = FindSection(root, L("ArcPtyBridgeSection", "PTY bridge"));
            Assert.True(Disabled(FindButton(bridge, L("ArcPtyBridgeCopyPath", "Copy path"))));
        }
        finally
        {
            stateField.SetValue(shared, savedState);
            pathField.SetValue(shared, savedPath);
        }
    }

    [Fact]
    public void SerialMonitorService_Evaluate_PlatformAndDllMatrix_StaysHonest()
    {
        var env = new SerialMonitorEnvironment(true, Architecture.X86, true, false, "Windows");
        var enabled = SerialMonitorService.Evaluate(env);
        Assert.Equal(SerialMonitorAvailability.NativeCallsNotEnabled, enabled.Availability);
        Assert.True(enabled.CanEnumerate);
        Assert.Contains("not enabled", enabled.Summary, StringComparison.OrdinalIgnoreCase);

        foreach (var candidate in new[]
                 {
                     new SerialMonitorEnvironment(false, Architecture.X86, true, false, "Linux"),
                     new SerialMonitorEnvironment(true, Architecture.X64, true, false, "Windows"),
                     new SerialMonitorEnvironment(true, Architecture.Arm64, true, false, "Windows"),
                 })
        {
            var result = SerialMonitorService.Evaluate(candidate);
            Assert.Equal(SerialMonitorAvailability.UnsupportedPlatform, result.Availability);
            Assert.False(result.CanEnumerate);
            Assert.False(result.NativeCallsEnabled);
        }

        var missing = SerialMonitorService.Evaluate(
            new SerialMonitorEnvironment(true, Architecture.X86, false, false, "Windows"));
        Assert.Equal(SerialMonitorAvailability.NativeDllMissing, missing.Availability);
        Assert.False(missing.CanEnumerate);
    }

    #endregion

    #region UsbPage

    [Fact]
    public void UsbPage_HexCheckBox_LabelInsideChildrenAndCallbackUpdatesPayloadMode()
    {
        var page = new UsbPage();
        var root = Build(page);
        var expectedLabel = L("ArcHexSend", "Hex payload");
        var box = Assert.Single(Walk(root).OfType<CheckBox>());
        Assert.NotNull(box.Children);
        Assert.NotEmpty(box.Children!);
        Assert.Equal(expectedLabel, TextOf(box));
        Assert.Equal(0, Walk(root).OfType<TextNode>().Count(t => t.Text == expectedLabel && !IsInside<CheckBox>(t, root)));
        Assert.Equal((bool?)false, box.DefaultIsChecked);

        SetChecked(box, true);
        Assert.True(GetField<bool>(page, "_hex"));
        Assert.Equal((bool?)true, Assert.Single(Walk(Build(page)).OfType<CheckBox>()).DefaultIsChecked);

        SetChecked(box, false);
        Assert.False(GetField<bool>(page, "_hex"));
    }

    [Fact]
    public void UsbPage_DisconnectedSend_DoesNotEnqueueOrShowFakeTx()
    {
        var usb = UsbChannel.Shared;
        Assert.False(usb.IsConnected);
        var queue = (Queue<byte[]>)FieldOf(usb, "_sendQueue").GetValue(usb)!;
        lock (queue) queue.Clear();
        DeviceState.Shared.Clear();

        var page = new UsbPage();
        var root = Build(page);
        var send = FindButton(root, L("ArcSendAction", "Send"));
        Assert.True(Disabled(send));

        SetText(Assert.Single(Walk(root).OfType<TextBox>()), "4142");
        SetChecked(Assert.Single(Walk(root).OfType<CheckBox>()), true);
        // 即使绕过禁用态直接触发回调，也不能缓存数据或伪报发送成功。
        Click(send);

        lock (queue) Assert.Empty(queue);
        Assert.Empty(DeviceState.Shared.Traffic);
        Assert.Contains(DeviceState.Shared.Entries,
            e => e.Contains("USB send error", StringComparison.Ordinal) &&
                 e.Contains("not connected", StringComparison.Ordinal));
        Assert.DoesNotContain(DeviceState.Shared.Entries, e => e.Contains("USB queued", StringComparison.Ordinal));
    }

    [Fact]
    public void UsbPage_ConnectedSend_TextAndHexPayloadsReachUsbChannel()
    {
        var usb = UsbChannel.Shared;
        var connectedField = FieldOf(usb, "_isConnected");
        var statusField = FieldOf(usb, "_status");
        var queue = (Queue<byte[]>)FieldOf(usb, "_sendQueue").GetValue(usb)!;
        var savedConnected = connectedField.GetValue(usb);
        var savedStatus = statusField.GetValue(usb);
        lock (queue) queue.Clear();
        DeviceState.Shared.Clear();
        try
        {
            connectedField.SetValue(usb, true);
            statusField.SetValue(usb, "Connected");

            var page = new UsbPage();
            var root = Build(page);
            Assert.False(Disabled(FindButton(root, L("ArcSendAction", "Send"))));
            Assert.True(Disabled(FindButton(root, L("ArcRefresh", "Refresh"))));
            Assert.True(Disabled(FindButton(root, L("ArcConnect", "Connect"))));
            Assert.False(Disabled(FindButton(root, L("ArcDisconnect", "Disconnect"))));
            Assert.All(Walk(root).OfType<ComboBox>(), c => Assert.True(Disabled(c)));

            var payload = Assert.Single(Walk(root).OfType<TextBox>());
            var hex = Assert.Single(Walk(root).OfType<CheckBox>());
            var send = FindButton(root, L("ArcSendAction", "Send"));

            // 文本模式：按当前编码写入 UsbChannel 并展示 TX 条目。
            SetChecked(hex, false);
            SetText(payload, "HI");
            Click(send);
            byte[] textBytes;
            lock (queue) textBytes = Assert.Single(queue);
            Assert.Equal(Encoding.UTF8.GetBytes("HI"), textBytes);
            Assert.Contains(DeviceState.Shared.Entries, e => e.Contains("USB queued 2 bytes", StringComparison.Ordinal));
            Assert.Contains(DeviceState.Shared.Traffic, t => t.Send && t.Hex == "48 49");

            // HEX 模式：解析十六进制后写入 UsbChannel。
            lock (queue) queue.Clear();
            SetChecked(hex, true);
            SetText(payload, "41 42");
            Click(send);
            byte[] hexBytes;
            lock (queue) hexBytes = Assert.Single(queue);
            Assert.Equal(new byte[] { 0x41, 0x42 }, hexBytes);
            Assert.Contains(DeviceState.Shared.Traffic, t => t.Send && t.Hex == "41 42");

            // 非法 HEX 输入给出明确错误反馈，不入队。
            lock (queue) queue.Clear();
            SetText(payload, "ZZ");
            Click(send);
            lock (queue) Assert.Empty(queue);
            Assert.Contains(DeviceState.Shared.Entries, e => e.Contains("USB send error", StringComparison.Ordinal));
        }
        finally
        {
            connectedField.SetValue(usb, savedConnected);
            statusField.SetValue(usb, savedStatus);
            lock (queue) queue.Clear();
            DeviceState.Shared.Clear();
        }
    }

    [Fact]
    public void UsbPage_DeviceVidPidAndEndpointSelection_ValidateAgainstUsbChannel()
    {
        var page = new UsbPage();
        try
        {
            // 注入真实 UsbDeviceDescriptor，验证 VID/PID 显示与端点归属校验（无硬件亦可覆盖全链路）。
            var descriptor = new UsbDeviceDescriptor
            {
                Name = "Vendor IF",
                Vid = 0x1234,
                Pid = 0x5678,
                SerialNumber = "SN-USB-TEST",
                Interface = 0,
            };
            descriptor.SendEndpoints.Add(((WriteEndpointID)0x01, 64));
            descriptor.ReceiveEndpoints.Add(((ReadEndpointID)0x81, 64));
            SetField(page, "_devices", new[] { descriptor });
            SelectDevice(page, 0);

            var root = Build(page);
            var combos = Walk(root).OfType<ComboBox>().ToArray();
            Assert.Equal(3, combos.Length);
            var deviceCombo = combos[0];
            var readCombo = combos[1];
            var writeCombo = combos[2];
            Assert.Single(ItemsOf(deviceCombo));
            Assert.Contains("VID 1234 PID 5678", ItemsOf(deviceCombo)[0]!.ToString(), StringComparison.Ordinal);
            Assert.Equal<object?>(new object?[] { (ReadEndpointID)0x81 }, ItemsOf(readCombo));
            Assert.Equal<object?>(new object?[] { (WriteEndpointID)0x01 }, ItemsOf(writeCombo));
            Assert.True(Invoke<bool>(page, "HasValidEndpoints"));
            Assert.False(Disabled(FindButton(root, L("ArcConnect", "Connect"))));

            SelectCombo(readCombo, 0);
            SelectCombo(writeCombo, 0);
            Assert.True(Invoke<bool>(page, "HasValidEndpoints"));

            // 边界：越界索引清空所选设备与端点，连接被禁用且无底层连接尝试。
            SelectDevice(page, -1);
            Assert.False(Invoke<bool>(page, "HasValidEndpoints"));
            root = Build(page);
            Assert.True(Disabled(FindButton(root, L("ArcConnect", "Connect"))));

            // 端点不属于所选设备时直接触发回调也给出错误反馈，不启动 UsbChannel 连接循环。
            SetField(page, "_devices", new[] { descriptor });
            SelectDevice(page, 0);
            SetField(page, "_readEndpoint", (ReadEndpointID)0x82);
            DeviceState.Shared.Clear();
            Click(FindButton(Build(page), L("ArcConnect", "Connect")));
            Assert.Contains(DeviceState.Shared.Entries, e => e.Contains("endpoint does not belong", StringComparison.Ordinal));
            Assert.Null(FieldOf(UsbChannel.Shared, "_loopTask").GetValue(UsbChannel.Shared));
        }
        finally
        {
            Call(page, "OnUnmount");
        }
    }

    [Fact]
    public void UsbPage_OnMountEnumeratesAndUnmountUnwiresBridge()
    {
        var dataField = FieldOf(UsbChannel.Shared, "DataReceived");
        var before = CountListeners(dataField.GetValue(UsbChannel.Shared) as Delegate);
        var page = new UsbPage();
        Assert.Equal(before + 1, CountListeners(dataField.GetValue(UsbChannel.Shared) as Delegate));
        Call(page, "OnMount");
        try
        {
            Assert.True(GetField<bool>(page, "_enumerated"));
        }
        finally
        {
            Call(page, "OnUnmount");
        }
        Assert.Equal(before, CountListeners(dataField.GetValue(UsbChannel.Shared) as Delegate));
    }

    #endregion

    #region PlotPage

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void PlotPage_ThemeButton_CyclesFourRealThemes(int clicks)
    {
        DeviceState.Shared.ClearPoints();
        LuaApis.AddPoint(1.5, 0);
        LuaApis.AddPoint(3.5, 1);

        var page = new PlotPage();
        Call(page, "OnMount");
        try
        {
            for (var i = 0; i < clicks; i++)
                Click(FindButton(Build(page), L("PlotTheme", "Theme")));

            var expected = clicks % 4;
            Assert.Equal(expected, GetField<int>(page, "_themeIndex"));
            var chart = Assert.Single(Walk(Build(page)), n => n.GetType().Name == "LineChart");
            Assert.Equal($"plot-theme-{expected}", GetProp<string>(chart, "Class"));
            var style = GetProp<AwAUI.UI.AttributeDictionary>(chart, "Rest")?["style"]?.ToString() ?? "";
            if (expected == 0)
                Assert.Equal("", style);
            else
                Assert.Contains("--arc-background:", style, StringComparison.Ordinal);
        }
        finally
        {
            Call(page, "OnUnmount");
            DeviceState.Shared.ClearPoints();
        }
    }

    [Fact]
    public void PlotPage_ClearButton_ClearsOnlyPlotPointsAndLivePointsRebuildChart()
    {
        DeviceState.Shared.Clear();
        DeviceState.Shared.ClearPoints();
        Logger.ShowRawData("KEEP-TRAFFIC", Encoding.UTF8.GetBytes("AB"), false);
        LuaApis.AddPoint(2.5, 0);
        LuaApis.AddPoint(4.5, 2);

        var page = new PlotPage();
        Call(page, "OnMount");
        try
        {
            var root = Build(page);
            var buttons = Walk(root).OfType<ArcButton>().ToArray();
            Assert.Equal(2, buttons.Length);
            Assert.Equal(new[]
            {
                L("ArcClear", "Clear"),
                L("PlotTheme", "Theme"),
            }, buttons.Select(ButtonText));
            // 旧版 Fit 与十字光标因 LineChart 无对应 API 已移除，不得恢复假按钮。
            Assert.DoesNotContain(buttons, b => ButtonText(b) == L("PlotFit", "Fit"));

            var chart = Assert.Single(Walk(root), n => n.GetType().Name == "LineChart");
            Assert.Equal(2, ((IEnumerable)GetProp<object>(chart, "Series")!).Cast<object>().Count());
            Assert.Equal(2, DeviceState.Shared.Points.Count);

            Click(FindButton(root, L("ArcClear", "Clear")));
            Assert.Empty(DeviceState.Shared.Points);
            // 不清主收发日志与流量条目（对齐旧 UI PlotPage.ClearButton_Click）。
            Assert.Single(DeviceState.Shared.Traffic);
            Assert.Contains(DeviceState.Shared.Entries, e => e.Contains("KEEP-TRAFFIC", StringComparison.Ordinal));
            var emptyRoot = Build(page);
            Assert.DoesNotContain(Walk(emptyRoot), n => n.GetType().Name == "LineChart");
            Assert.Contains(L("ArcNoPlotPoints", "No plot points yet"), TextOf(emptyRoot), StringComparison.Ordinal);

            // 实时打点通过 PointsChanged 触发重绘，生成新的 LineChart。
            LuaApis.AddPoint(7.25, 0);
            Call(page, "OnStateChanged", null, EventArgs.Empty);
            var updated = Build(page);
            Assert.Single(Walk(updated), n => n.GetType().Name == "LineChart");
        }
        finally
        {
            Call(page, "OnUnmount");
            DeviceState.Shared.Clear();
            DeviceState.Shared.ClearPoints();
        }
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(1, 2, 3)]
    [InlineData(9, 50, 51)]
    [InlineData(9, 0, 10)]
    public void PlotPage_PointBoundaries_ProduceChartWithData(int line, double firstValue, double secondValue)
    {
        DeviceState.Shared.ClearPoints();
        try
        {
            LuaApis.AddPoint(firstValue, line);
            LuaApis.AddPoint(secondValue, line);
            Assert.Equal(2, DeviceState.Shared.Points.Count);
            var data = PlotRenderService.Build(DeviceState.Shared.Points);
            Assert.Equal(2, data.PointCount);
            var series = Assert.Single(data.Series);
            Assert.Equal(line, series.Line);
            Assert.Equal(new[] { firstValue, secondValue }, series.Values);
            var chart = PlotPage.CreateChart(data, "Curve", "Lua line plot points");
            Assert.Single(chart.Series);
            Assert.True(chart.ShowDots);
        }
        finally
        {
            DeviceState.Shared.ClearPoints();
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10)]
    public void PlotPage_InvalidLineNumbers_ProduceNoSeries(int line)
    {
        DeviceState.Shared.ClearPoints();
        try
        {
            LuaApis.AddPoint(1, line);
            LuaApis.AddPoint(2, line);
            var data = PlotRenderService.Build(DeviceState.Shared.Points);
            Assert.Equal(2, data.PointCount);
            Assert.Empty(data.Series);
            var chart = PlotPage.CreateChart(data, "Curve", "Lua line plot points");
            Assert.Empty(chart.Series);
        }
        finally
        {
            DeviceState.Shared.ClearPoints();
        }
    }

    #endregion

    #region Helpers

    private static Node Build(Component page) => (Node)BuildMethod.Invoke(page, null)!;

    private static void Call(Component page, string method)
    {
        var m = page.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(m);
        m!.Invoke(page, null);
    }

    private static void Call(object target, string method, params object?[] args)
    {
        var m = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(m);
        m!.Invoke(target, args.Length == 0 ? null : args);
    }

    private static T Invoke<T>(object target, string method)
    {
        var m = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(m);
        return (T)m!.Invoke(target, null)!;
    }

    private static void SelectDevice(object page, int index) => Call(page, "SelectDevice", index);

    private static FieldInfo FieldOf(object target, string name)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(field);
        return field!;
    }

    private static T GetField<T>(object target, string name) => (T)FieldOf(target, name).GetValue(target)!;

    private static void SetField(object target, string name, object? value) => FieldOf(target, name).SetValue(target, value);

    private static object? GetProp(object obj, string name) => obj.GetType()
        .GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        ?.GetValue(obj);

    private static T? GetProp<T>(object obj, string name) => GetProp(obj, name) is T typed ? typed : default;

    private static bool Disabled(object control)
    {
        var prop = control.GetType().GetProperty("Disabled", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(prop);
        return prop!.GetValue(control) is true;
    }

    private static object?[] ItemsOf(ComboBox combo) =>
        (GetProp(combo, "ItemsSource") as IEnumerable)?.Cast<object?>().ToArray() ?? Array.Empty<object?>();

    private static IEnumerable<Node> Walk(Node node)
    {
        yield return node;
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable children)
            yield break;
        foreach (var child in children)
        {
            if (child is Node childNode)
            {
                foreach (var descendant in Walk(childNode))
                    yield return descendant;
            }
            else if (child is IEnumerable nested && child is not string)
            {
                foreach (var item in nested)
                    if (item is Node nestedNode)
                        foreach (var descendant in Walk(nestedNode))
                            yield return descendant;
            }
        }
    }

    private static bool IsInside<T>(Node node, Node root) where T : Node =>
        Walk(root).OfType<T>().Any(container => Walk(container).Any(n => ReferenceEquals(n, node)));

    private static string TextOf(Node node) =>
        string.Concat(Walk(node).OfType<TextNode>().Select(n => n.Text));

    private static string ButtonText(ArcButton button) => TextOf(button);

    private static ArcButton FindButton(Node root, string label) =>
        Walk(root).OfType<ArcButton>().FirstOrDefault(b => ButtonText(b) == label)
        ?? throw new InvalidOperationException($"Button '{label}' not found");

    private static Card FindSection(Node root, string title) =>
        Walk(root).OfType<Card>().FirstOrDefault(c => TextOf(c).Contains(title, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"Section '{title}' not found");

    private static ComboBox FindPortCombo(Node root) =>
        Walk(root).OfType<ComboBox>().First(c => c.ItemText is not null);

    private static void Click(ArcButton button)
    {
        var onClick = GetProp(button, "OnClick") as Delegate;
        Assert.NotNull(onClick);
        var args = onClick!.Method.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray();
        onClick.DynamicInvoke(args);
    }

    private static void SelectCombo(ComboBox combo, int index)
    {
        var changed = GetProp(combo, "SelectedIndexChanged") as Action<int>;
        Assert.NotNull(changed);
        changed!(index);
    }

    private static void SetChecked(CheckBox box, bool value)
    {
        var changed = GetProp(box, "IsCheckedChanged") as Delegate;
        Assert.NotNull(changed);
        changed!.DynamicInvoke(new object?[] { value });
    }

    private static void SetText(TextBox box, string text)
    {
        var changed = GetProp(box, "TextChanged") as Action<string>;
        Assert.NotNull(changed);
        changed!(text);
    }

    private static int CountListeners(Delegate? d) => d?.GetInvocationList().Length ?? 0;

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    #endregion
}
