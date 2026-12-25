using System.IO.Ports;
using System.Reflection;
using Llcom.Arc.Models;
using Llcom.Arc.Tools;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 运行中改波特率立即生效的纯逻辑/反射验证：
/// 不依赖真实硬件，不假设当前语言（中/英文）下的提示文案。
/// </summary>
public class UartBaudLiveTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(9600, true)]
    [InlineData(115200, true)]
    [InlineData(10_000_000, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(10_000_001, false)]
    [InlineData(int.MinValue, false)]
    public void IsBaudRateValid_MatchesStatusCounterRange(int baudRate, bool expected)
    {
        Assert.Equal(expected, Uart.IsBaudRateValid(baudRate));
    }

    [Theory]
    [InlineData(9600, 115200, 9600)]
    [InlineData(1, 921600, 1)]
    [InlineData(0, 115200, 115200)]
    [InlineData(-1, 115200, 115200)]
    public void ResolveRollbackBaudRate_PrefersActualSerialValue(int actual, int fallback, int expected)
    {
        Assert.Equal(expected, Uart.ResolveRollbackBaudRate(actual, fallback));
    }

    [Fact]
    public void TryApplyBaudRate_ClosedPort_UpdatesSettingOnlyWithoutTouchingPortName()
    {
        var setting = Global.setting;
        var originalSettingBaud = setting.baudRate;
        var originalSerialBaud = Global.uart.serial.BaudRate;
        var originalPort = Global.uart.serial.PortName;
        Assert.False(Global.uart.IsOpen());

        try
        {
            Assert.True(Global.uart.TryApplyBaudRate(234567, out var message));
            Assert.False(string.IsNullOrWhiteSpace(message));
            // 端口未打开时只写配置并保存，行为与原来一致；不触碰 SerialPort 与 PortName。
            Assert.Equal(234567, setting.baudRate);
            Assert.Equal(originalSerialBaud, Global.uart.serial.BaudRate);
            Assert.Equal(originalPort, Global.uart.serial.PortName);
        }
        finally
        {
            setting.baudRate = originalSettingBaud;
            setting.Save();
            Global.uart.serial.BaudRate = originalSerialBaud;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10_000_001)]
    public void TryApplyBaudRate_InvalidValue_LeavesSettingSerialAndPortNameUntouched(int invalidBaud)
    {
        var setting = Global.setting;
        var originalSettingBaud = setting.baudRate;
        var originalSerialBaud = Global.uart.serial.BaudRate;
        var originalPort = Global.uart.serial.PortName;
        Assert.False(Global.uart.IsOpen());
        try
        {
            Assert.False(Global.uart.TryApplyBaudRate(invalidBaud, out var message));
            Assert.False(string.IsNullOrWhiteSpace(message));
            Assert.Equal(originalSettingBaud, setting.baudRate);
            Assert.Equal(originalSerialBaud, Global.uart.serial.BaudRate);
            Assert.Equal(originalPort, Global.uart.serial.PortName);
        }
        finally
        {
            setting.baudRate = originalSettingBaud;
            setting.Save();
            Global.uart.serial.BaudRate = originalSerialBaud;
        }
    }

    [Fact]
    public void TryApplyBaudRate_NeverCallsPortNameSetter()
    {
        var methods = GetTryApplyBaudRateMethods();
        foreach (var method in methods)
        {
            Assert.DoesNotContain(
                ResolveCalls(method),
                m => m.DeclaringType == typeof(SerialPort) && m.Name == "set_PortName");
        }
    }

    [Fact]
    public void TryApplyBaudRate_HotUpdateBranchCallsBaudRateSetter()
    {
        var main = GetTryApplyBaudRateMethods()
            .Single(m => m.GetParameters().Length == 2);
        Assert.Contains(
            ResolveCalls(main),
            m => m.DeclaringType == typeof(SerialPort) && m.Name == "set_BaudRate");
    }

    private static MethodInfo[] GetTryApplyBaudRateMethods() => typeof(Uart)
        .GetMethods(BindingFlags.Instance | BindingFlags.Public)
        .Where(m => m.Name == nameof(Uart.TryApplyBaudRate))
        .ToArray();

    private static IEnumerable<MethodBase> ResolveCalls(MethodInfo method)
    {
        var body = method.GetMethodBody();
        Assert.NotNull(body);
        var il = body!.GetILAsByteArray() ?? Array.Empty<byte>();
        for (var i = 0; i < il.Length; i++)
        {
            // call(0x28) / callvirt(0x6F) 后跟 4 字节元数据 token。
            if (il[i] != 0x28 && il[i] != 0x6F) continue;
            if (i + 5 > il.Length) break;

            var token = BitConverter.ToInt32(il, i + 1);
            MethodBase? callee;
            try { callee = method.Module.ResolveMethod(token); }
            catch (ArgumentException) { callee = null; }
            if (callee != null) yield return callee;
            i += 4;
        }
    }
}
