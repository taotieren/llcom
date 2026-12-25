using System.Globalization;
using System.IO.Ports;
using System.Reflection;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 第二轮对齐改动的低成本回归测试（无硬件/网络依赖，优先公开 API，必要时反射）。
/// </summary>
public sealed class ArcParityRegressionTests2
{
    private static readonly MethodInfo ToQosMethod = typeof(MqttChannel).GetMethod(
        "ToQos", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static readonly Type HexSendInputType = typeof(TrafficFormatter).Assembly
        .GetType("Llcom.Arc.Services.HexSendInput", throwOnError: true)!;

    private static readonly MethodInfo HexParseMethod = HexSendInputType.GetMethod(
        "Parse", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;

    private static readonly MethodInfo HexSanitizeMethod = HexSendInputType.GetMethod(
        "Sanitize", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;

    private static readonly int MaxInputLength = (int)HexSendInputType.GetField(
        "MaxInputLength", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(null)!;

    private static readonly MethodInfo IsValidListenIpMethod = typeof(NetworkPage).GetMethod(
        "IsValidListenIp", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;

    [Fact]
    public void TrafficTextBuilder_PacketMode_UsesFullTimestampFormat()
    {
        var time = new DateTime(2026, 1, 2, 3, 4, 5, 678);
        var entries = new[] { new TrafficEntry(time, true, "TX", "", "41", new byte[] { 0x41 }) };
        var expected = TrafficFormatter.FormatTimestamp(time);

        var packet = TrafficTextBuilder.Build(entries, 0, true, false, "empty");
        Assert.Equal($"{expected} TX <- A\n    HEX: 41", packet);

        var textOnly = TrafficTextBuilder.Build(entries, 1, true, false, "empty");
        Assert.Equal($"{expected} TX <- A", textOnly);

        Assert.Contains("[2026/01/02 03:04:05.678]", packet);
        Assert.DoesNotContain("[03:04:05.678]", packet);
        Assert.Equal("41", TrafficTextBuilder.Build(entries, 2, true, true, "empty"));
    }

    [Fact]
    public void TrafficFormatter_FormatTimestamp_UsesInvariantFullFormat()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("[2026/12/23 09:08:07.123]",
                TrafficFormatter.FormatTimestamp(new DateTime(2026, 12, 23, 9, 8, 7, 123)));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void Uart_IsSerialParamValid_CoversParityDataBitsStopBitsBoundaries()
    {
        var supportsMarkSpace = OperatingSystem.IsWindows();

        Assert.True(Uart.IsSerialParamValid(Uart.SerialParam.Parity, (int)Parity.None));
        Assert.True(Uart.IsSerialParamValid(Uart.SerialParam.Parity, (int)Parity.Odd));
        Assert.True(Uart.IsSerialParamValid(Uart.SerialParam.Parity, (int)Parity.Even));
        Assert.Equal(supportsMarkSpace, Uart.IsSerialParamValid(Uart.SerialParam.Parity, (int)Parity.Mark));
        Assert.Equal(supportsMarkSpace, Uart.IsSerialParamValid(Uart.SerialParam.Parity, (int)Parity.Space));
        Assert.False(Uart.IsSerialParamValid(Uart.SerialParam.Parity, -1));
        Assert.False(Uart.IsSerialParamValid(Uart.SerialParam.Parity, (int)Parity.Space + 1));

        for (var bits = 5; bits <= 8; bits++)
            Assert.True(Uart.IsSerialParamValid(Uart.SerialParam.DataBits, bits));
        Assert.False(Uart.IsSerialParamValid(Uart.SerialParam.DataBits, 4));
        Assert.False(Uart.IsSerialParamValid(Uart.SerialParam.DataBits, 9));

        Assert.True(Uart.IsSerialParamValid(Uart.SerialParam.StopBits, (int)StopBits.One));
        Assert.True(Uart.IsSerialParamValid(Uart.SerialParam.StopBits, (int)StopBits.Two));
        Assert.Equal(supportsMarkSpace, Uart.IsSerialParamValid(Uart.SerialParam.StopBits, (int)StopBits.OnePointFive));
        Assert.False(Uart.IsSerialParamValid(Uart.SerialParam.StopBits, (int)StopBits.None));
        Assert.False(Uart.IsSerialParamValid(Uart.SerialParam.StopBits, 4));
        Assert.False(Uart.IsSerialParamValid((Uart.SerialParam)99, 1));
    }

    [Fact]
    public void MqttChannel_ToQos_ClampsNumbersAndFallsBackForNonNumeric()
    {
        Assert.Equal(1, InvokeToQos(1.0d));
        Assert.Equal(0, InvokeToQos(0.4d));
        Assert.Equal(2, InvokeToQos(1.6d));
        Assert.Equal(2, InvokeToQos(99.0d));
        Assert.Equal(0, InvokeToQos(-3.0d));
        Assert.Equal(0, InvokeToQos(double.NaN));
        Assert.Equal(0, InvokeToQos(double.PositiveInfinity));
        Assert.Equal(1, InvokeToQos(1.0f));
        Assert.Equal(0, InvokeToQos(float.NaN));
        Assert.Equal(2, InvokeToQos(2.0m));
        Assert.Equal(2, InvokeToQos(long.MaxValue));
        Assert.Equal(0, InvokeToQos(long.MinValue));
        Assert.Equal(2, InvokeToQos(ulong.MaxValue));
        Assert.Equal(0, InvokeToQos(-1));
        Assert.Equal(1, InvokeToQos((short)1));
        Assert.Equal(2, InvokeToQos((byte)2));
        Assert.Equal(0, InvokeToQos("2"));
        Assert.Equal(0, InvokeToQos(null));
    }

    [Fact]
    public void HexSendInput_Parse_ToleratesGarbageOddTailAndOversizedInput()
    {
        Assert.Equal(new byte[] { 0x41, 0x0D }, (byte[])HexParseMethod.Invoke(null, new object?[] { "41 zz 0D" })!);
        Assert.Equal(new byte[] { 0xAB }, (byte[])HexParseMethod.Invoke(null, new object?[] { "ABC" })!);
        Assert.Empty((byte[])HexParseMethod.Invoke(null, new object?[] { "XYZ" })!);
        Assert.Empty((byte[])HexParseMethod.Invoke(null, new object?[] { null })!);
        Assert.Equal("", (string)HexSanitizeMethod.Invoke(null, new object?[] { "" })!);

        var huge = new string('A', MaxInputLength + 16) + "BB";
        var parsed = (byte[])HexParseMethod.Invoke(null, new object?[] { huge })!;
        Assert.Equal(MaxInputLength / 2, parsed.Length);
        Assert.All(parsed, b => Assert.Equal(0xAA, b));
    }

    [Fact]
    public void NetworkPage_IsValidListenIp_AcceptsIpLiteralsAndRejectsHostnamesAndInjection()
    {
        foreach (var valid in new[] { "127.0.0.1", "0.0.0.0", "8.8.8.8", "::1", "::", "2001:db8::1", " 192.168.1.5 " })
            Assert.True(InvokeIsValidListenIp(valid), valid);

        foreach (var invalid in new[]
                 {
                     "", "   ", "localhost", "example.com", "127.0.0.1:8080",
                     "127.0.0.1\r\nX", "1.2.3.4;drop", "999.999.999.999", "1.2.3",
                     new string('1', 46),
                 })
            Assert.False(InvokeIsValidListenIp(invalid), invalid);
        Assert.False(InvokeIsValidListenIp(null));
    }

    [Fact]
    public void ScriptFileStore_CreateChecked_ReportsEmptyInvalidAndDuplicateNames()
    {
        var kind = "__arc_regression_createchecked_" + Guid.NewGuid().ToString("N");
        var dir = Path.Combine(Global.ProfilePath, kind);
        try
        {
            Assert.Equal(ScriptFileStore.CreateStatus.EmptyName,
                ScriptFileStore.CreateChecked(kind, null, out var nullName, out var nullError));
            Assert.Null(nullName);
            Assert.NotNull(nullError);
            Assert.Equal(ScriptFileStore.CreateStatus.EmptyName,
                ScriptFileStore.CreateChecked(kind, "   ", out _, out _));

            foreach (var bad in new[] { "../escape", "a/b", "a\\b", "a\0b", ".." })
                Assert.Equal(ScriptFileStore.CreateStatus.InvalidName,
                    ScriptFileStore.CreateChecked(kind, bad, out _, out _));
            Assert.False(Directory.Exists(dir));

            Assert.Equal(ScriptFileStore.CreateStatus.Success,
                ScriptFileStore.CreateChecked(kind, "sample.lua", out var created, out var error));
            Assert.Equal("sample", created);
            Assert.Null(error);
            var path = ScriptFileStore.GetPath(kind, "sample");
            Assert.True(File.Exists(path));
            Assert.Equal("-- sample\r\n", File.ReadAllText(path));

            Assert.Equal(ScriptFileStore.CreateStatus.Exists,
                ScriptFileStore.CreateChecked(kind, "sample", out var dupName, out var dupError));
            Assert.Null(dupName);
            Assert.NotNull(dupError);
            Assert.Equal("-- sample\r\n", File.ReadAllText(path));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private static int InvokeToQos(object? value) =>
        (int)ToQosMethod.Invoke(null, new[] { value })!;

    private static bool InvokeIsValidListenIp(string? text) =>
        (bool)IsValidListenIpMethod.Invoke(null, new object?[] { text })!;
}
