using System.IO.Ports;
using System.Text;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 串口平台语义与参数门控回归：禁止端口静默替换、统一规范化比较、
/// Linux by-id / macOS cu 优先枚举、Unix termios 参数门控与有限读超时。
/// 纯函数测试 + 真实符号链接 + 源码断言覆盖三平台分支，不依赖真实硬件。
/// </summary>
public sealed class SerialPlatformTests
{
    private static string ReadSource(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return File.ReadAllText(candidate, Encoding.UTF8);
            dir = dir.Parent;
        }
        throw new InvalidOperationException($"source file not found: {string.Join('/', parts)}");
    }

    private static string ServiceSource => ReadSource("llcom.Arc", "Services", "SerialConnectionService.cs");
    private static string CatalogSource => ReadSource("llcom.Arc", "Services", "SerialPortCatalog.cs");
    private static string UartSource => ReadSource("llcom.Arc", "Models", "Uart.cs");
    private static string McpToolsSource => ReadSource("llcom.Arc", "Services", "McpTools.cs");
    private static string SettingsPageSource => ReadSource("llcom.Arc", "Views", "SettingsPage.cs");

    [Fact]
    public void ResolvePortSelection_PreservesExplicitPortNotInEnumeration()
    {
        var ports = new[] { "/dev/ttyUSB0", "/dev/ttyUSB1" };
        var byId = "/dev/serial/by-id/usb-FTDI_FT232R_USB_UART_A50285BI-if00-port0";

        // Linux：用户/MCP 指定的 by-id 稳定路径不在枚举列表中时不得被 ports[0] 覆盖。
        var linux = SerialConnectionService.ResolvePortSelection(false, "", ports, byId, "");
        Assert.Equal(byId, linux.SelectedPort);
        Assert.True(linux.ApplyToUart);

        var linuxCurrent = SerialConnectionService.ResolvePortSelection(false, "", ports, "/dev/ttyUSB0", byId);
        Assert.Equal(byId, linuxCurrent.SelectedPort);

        // macOS：显式指定 cu.* 时不能被默认选中的 tty.* 覆盖。
        var macPorts = new[] { "/dev/tty.usbserial-1", "/dev/cu.usbserial-1" };
        var mac = SerialConnectionService.ResolvePortSelection(false, "", macPorts, "/dev/cu.usbserial-1", "");
        Assert.Equal("/dev/cu.usbserial-1", mac.SelectedPort);

        // 已打开端口保持原语义：不回写名称。
        var opened = SerialConnectionService.ResolvePortSelection(true, "/dev/ttyUSB1", ports, byId, "");
        Assert.Equal("/dev/ttyUSB1", opened.SelectedPort);
        Assert.False(opened.ApplyToUart);
    }

    [Fact]
    public void ResolvePortSelection_UsesNormalizedComparisonAndKeepsEmptyListSemantics()
    {
        if (OperatingSystem.IsLinux())
        {
            var dir = CreateTempDeviceDir();
            try
            {
                var target = Path.Combine(dir, "ttyUSB0");
                var link = Path.Combine(dir, "usb-FTDI-if00");
                File.WriteAllText(target, "");
                File.CreateSymbolicLink(link, target);

                var selection = SerialConnectionService.ResolvePortSelection(
                    false, "", [target], "", link);
                Assert.Equal(target, selection.SelectedPort);
                Assert.True(selection.ApplyToUart);
            }
            finally { Directory.Delete(dir, true); }
        }
        else if (OperatingSystem.IsWindows())
        {
            var selection = SerialConnectionService.ResolvePortSelection(
                false, "", ["COM3"], "", "com3");
            Assert.Equal("COM3", selection.SelectedPort);
        }

        var empty = SerialConnectionService.ResolvePortSelection(false, "", [], "/dev/ttyUSB9", "");
        Assert.Equal("", empty.SelectedPort);
        Assert.False(empty.ApplyToUart);
    }

    [Fact]
    public void NormalizePortName_ResolvesUnixSymlinksAndPreservesUnknownPaths()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("com3", SerialPortCatalog.NormalizePortName("com3"));
            Assert.True(SerialPortCatalog.PortNamesEqual("COM3", "com3"));
            return;
        }

        var dir = CreateTempDeviceDir();
        try
        {
            var target = Path.Combine(dir, "ttyUSB0");
            var link = Path.Combine(dir, "by-id-symlink");
            File.WriteAllText(target, "");
            File.CreateSymbolicLink(link, target);

            Assert.Equal(target, SerialPortCatalog.NormalizePortName(link));
            Assert.True(SerialPortCatalog.PortNamesEqual(link, target));
            Assert.True(SerialPortCatalog.ContainsPort([target], link));
            Assert.False(SerialPortCatalog.PortNamesEqual(link, Path.Combine(dir, "ttyUSB1")));
            Assert.Equal("/dev/serial/by-id/absent-device",
                SerialPortCatalog.NormalizePortName("/dev/serial/by-id/absent-device"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void HasPortListChanged_UsesPlatformNormalization()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.False(SerialConnectionService.HasPortListChanged(["COM3"], ["com3"]));
            Assert.True(SerialConnectionService.HasPortListChanged(["COM3"], ["COM4"]));
            return;
        }

        var dir = CreateTempDeviceDir();
        try
        {
            var target = Path.Combine(dir, "ttyUSB0");
            var link = Path.Combine(dir, "by-id-symlink");
            File.WriteAllText(target, "");
            File.CreateSymbolicLink(link, target);

            Assert.False(SerialConnectionService.HasPortListChanged([link], [target]));
            Assert.True(SerialConnectionService.HasPortListChanged([link], [Path.Combine(dir, "ttyUSB1")]));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SerialAutoReconnectPolicy_UsesUnifiedPortComparison()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.True(SerialAutoReconnectPolicy.ShouldReconnect(false, true, false, "com3", ["COM3"]));
            Assert.False(SerialAutoReconnectPolicy.ShouldReconnect(false, true, false, "com4", ["COM3"]));
            return;
        }

        var dir = CreateTempDeviceDir();
        try
        {
            var target = Path.Combine(dir, "ttyUSB0");
            var link = Path.Combine(dir, "by-id-symlink");
            File.WriteAllText(target, "");
            File.CreateSymbolicLink(link, target);

            Assert.True(SerialAutoReconnectPolicy.ShouldReconnect(false, true, false, link, [target]));
            Assert.False(SerialAutoReconnectPolicy.ShouldReconnect(false, true, false, link, []));
        }
        finally { Directory.Delete(dir, true); }

        Assert.False(SerialAutoReconnectPolicy.ShouldReconnect(true, true, false, "/dev/ttyUSB0", ["/dev/ttyUSB0"]));
        Assert.False(SerialAutoReconnectPolicy.ShouldReconnect(false, false, false, "/dev/ttyUSB0", ["/dev/ttyUSB0"]));
    }

    [Fact]
    public void SerialPortCatalog_SortMacOsPorts_PrioritizesCuOverTty()
    {
        var input = new[]
        {
            "/dev/tty.usbserial-A", "/dev/cu.usbserial-A", "/dev/tty.Bluetooth",
            "cu.usbserial-B", "tty.usbserial-B", "/dev/other0",
        };

        var sorted = SerialPortCatalog.SortMacOsPorts(input);

        Assert.Equal(
            ["/dev/cu.usbserial-A", "cu.usbserial-B", "/dev/tty.usbserial-A",
             "/dev/tty.Bluetooth", "tty.usbserial-B", "/dev/other0"],
            sorted);
        Assert.Equal(input.Length, sorted.Length);
        Assert.Contains("/dev/tty.usbserial-A", sorted);
    }

    [Fact]
    public void SerialPortCatalog_DescribePorts_FormatsLinuxByidDisplayName()
    {
        var byId = "/dev/serial/by-id/usb-FTDI_FT232R_USB_UART_A50285BI-if00-port0";
        var described = SerialPortCatalog.DescribePorts(["COM9991", byId]);

        Assert.Equal("COM9991", described[0].Name);
        Assert.Equal("COM9991", described[0].DisplayName);

        Assert.Equal(byId, described[1].Name);
        if (OperatingSystem.IsLinux())
        {
            Assert.Contains("FTDI FT232R", described[1].DisplayName, StringComparison.Ordinal);
            Assert.NotEqual(byId, described[1].DisplayName);
        }
        else
        {
            Assert.Equal(byId, described[1].DisplayName);
        }

        var catalog = new SerialPortCatalog();
        Assert.Equal(catalog.ListPorts().Count, catalog.ListPortDetails().Count);
    }

    [Fact]
    public void SerialPortCatalog_PlatformEnumeration_WiringIsConsistentWithNormalization()
    {
        Assert.Contains("LinuxByidDir", CatalogSource);
        Assert.Contains("/dev/serial/by-id", CatalogSource);
        Assert.Contains("AppendLinuxByidPorts", CatalogSource);
        Assert.Contains("SortMacOsPorts", CatalogSource);
        Assert.Contains("OperatingSystem.IsMacOS()", CatalogSource);
        Assert.Contains("File.ResolveLinkTarget", CatalogSource);
        Assert.Contains("PortNameComparer", CatalogSource);
        // Uart 自动重连与占用判定复用统一目录，而不是仅依赖 SerialPort.GetPortNames。
        Assert.Contains("PortCatalog.ListPorts()", UartSource);
        Assert.DoesNotContain("SerialPort.GetPortNames()", UartSource);
    }

    [Fact]
    public void Uart_SerialParamGating_RejectsUnixUnsupportedValuesWithHint()
    {
        var supportsMarkSpace = OperatingSystem.IsWindows();

        Assert.Equal(supportsMarkSpace ? 5 : 3, Uart.SupportedParityValues.Length);
        Assert.Equal(supportsMarkSpace ? 3 : 2, Uart.SupportedStopBitValues.Length);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                "Parity 3 (Mark/Space) is not supported on Unix termios; use None(0), Odd(1) or Even(2).",
                Uart.GetSerialParamPlatformHint(Uart.SerialParam.Parity, 3));
            Assert.Equal(
                "StopBits.OnePointFive (3) is not supported on Unix termios; use One(1) or Two(2).",
                Uart.GetSerialParamPlatformHint(Uart.SerialParam.StopBits, 3));
            Assert.Equal("", Uart.GetSerialParamPlatformHint(Uart.SerialParam.Parity, (int)Parity.Even));
        }

        var setting = Global.setting;
        var savedParity = setting.parity;
        var savedStopBit = setting.stopBit;
        try
        {
            Assert.Equal(supportsMarkSpace,
                Global.uart.TryApplySerialParam(Uart.SerialParam.Parity, (int)Parity.Mark, out var parityMessage));
            if (!supportsMarkSpace)
            {
                Assert.Contains("termios", parityMessage, StringComparison.Ordinal);
                Assert.Equal(savedParity, setting.parity);
            }

            Assert.Equal(supportsMarkSpace,
                Global.uart.TryApplySerialParam(Uart.SerialParam.StopBits, (int)StopBits.OnePointFive, out var stopMessage));
            if (!supportsMarkSpace)
            {
                Assert.Contains("termios", stopMessage, StringComparison.Ordinal);
                Assert.Equal(savedStopBit, setting.stopBit);
            }
        }
        finally
        {
            setting.parity = savedParity;
            setting.stopBit = savedStopBit;
            setting.Save();
        }
    }

    [Fact]
    public void Uart_MacOsBaudRateHint_IsActionableForNonStandardRates()
    {
        Assert.Equal(0, Uart.GetMacOsBaudRateHint(115200).Length);
        Assert.Equal(0, Uart.GetMacOsBaudRateHint(230400).Length);
        Assert.Equal(0, Uart.GetMacOsBaudRateHint(0).Length);
        Assert.Equal(0, Uart.GetMacOsBaudRateHint(10_000_001).Length);

        var hint = Uart.GetMacOsBaudRateHint(234567);
        Assert.Contains("234567", hint, StringComparison.Ordinal);
        Assert.Contains("macOS", hint, StringComparison.Ordinal);
        Assert.Contains("115200", hint, StringComparison.Ordinal);
        Assert.Contains("230400", hint, StringComparison.Ordinal);
        Assert.True(Uart.IsMacOsStandardBaudRate(115200));
        Assert.False(Uart.IsMacOsStandardBaudRate(234567));
    }

    [Fact]
    public void Uart_ReadTimeoutAndHandshakeLogging_AreWiredForUnix()
    {
        Assert.Equal(300, Uart.ReadTimeoutMs);
        Assert.Contains("serial.ReadTimeout = ReadTimeoutMs", UartSource);
        Assert.Contains("catch (TimeoutException)", UartSource);
        Assert.Contains("Logger.AddUartLogDebug($\"[setRtsEnable]", UartSource, StringComparison.Ordinal);
        Assert.Contains("Logger.AddUartLogDebug($\"[setDtrEnable]", UartSource, StringComparison.Ordinal);
        Assert.Contains("GetMacOsBaudRateHint(baudRate)", UartSource);
        Assert.Contains("SerialPortCatalog.PortNamesEqual(serial.PortName, name)", UartSource);
        Assert.Contains("SerialPortCatalog.ContainsPort(current, serial.PortName)", UartSource);
        // Unix 回退不支持的持久化参数，避免原生层静默降级。
        Assert.Contains("unsupported parity", UartSource, StringComparison.Ordinal);
        Assert.Contains("unsupported stopBit", UartSource, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsPage_SerialOptions_ArePlatformGated()
    {
        var supportsMarkSpace = OperatingSystem.IsWindows();
        var (parityValues, parityLabels) = SettingsPage.GetParityOptions();
        var (stopBitValues, stopBitLabels) = SettingsPage.GetStopBitOptions();

        Assert.Equal(supportsMarkSpace ? [0, 1, 2, 3, 4] : [0, 1, 2], parityValues);
        Assert.Equal(parityValues.Length, parityLabels.Length);
        Assert.Equal(supportsMarkSpace ? [1, 2, 3] : [1, 2], stopBitValues);
        Assert.Equal(stopBitValues.Length, stopBitLabels.Length);
        Assert.Equal("1", stopBitLabels[0]);
        Assert.Equal("2", stopBitLabels[1]);
        if (supportsMarkSpace) Assert.Equal("1.5", stopBitLabels[2]);

        Assert.Contains("GetParityOptions()", SettingsPageSource);
        Assert.Contains("GetStopBitOptions()", SettingsPageSource);
        Assert.Contains("Uart.SupportedParityValues", SettingsPageSource);
        Assert.Contains("Uart.SupportedStopBitValues", SettingsPageSource);
    }

    [Fact]
    public void McpTools_OpenSerialPortSchema_IsPlatformGated()
    {
        var tool = Assert.Single(McpTools.Shared.ListTools(), t => t.Name == "open_serial_port");
        var schema = JObject.Parse(tool.InputSchemaJson);
        var parity = schema["properties"]!["parity"]!;
        var stopBit = schema["properties"]!["stopBit"]!;
        var supportsMarkSpace = OperatingSystem.IsWindows();

        Assert.Equal(supportsMarkSpace ? 4 : 2, parity["maximum"]!.Value<int>());
        Assert.Contains(supportsMarkSpace ? "3=Mark, 4=Space" : "Mark/Space unsupported on Unix termios",
            parity["description"]!.Value<string>(), StringComparison.Ordinal);
        Assert.Equal(supportsMarkSpace ? "1=One, 2=Two, 3=OnePointFive" : "1=One, 2=Two (OnePointFive unsupported on Unix termios)",
            stopBit["description"]!.Value<string>());
        var enumValues = stopBit["enum"]!.Values<int>().ToArray();
        Assert.Equal(supportsMarkSpace ? [1, 2, 3] : [1, 2], enumValues);

        Assert.Contains("SerialPortCatalog.PortNamesEqual(serial.SelectedPort, port)", McpToolsSource);
        Assert.Contains("BuildOpenSerialPortSchema()", McpToolsSource);
    }

    private static string CreateTempDeviceDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "llcom-serial-platform-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
