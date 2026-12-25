using System.Reflection;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 验证“原始发送数据（RawData）”链路：UartDataRawSent -> Logger.ShowRawData
/// -> DeviceState.OnDataShow -> 带标题的 TrafficEntry。全部为纯内存测试，不打开串口。
/// </summary>
public class RawDataDisplayTests
{
    private static readonly string[] KnownRawTitles = { "Raw data", "原始数据" };

    [Fact]
    public void LoggerShowRawData_CreatesTitledTrafficEntry()
    {
        var state = DeviceState.Shared;
        var disableLog = Global.setting.DisableLog;
        Global.setting.DisableLog = false;

        // 使用固定字节，便于断言原始数据未被接收脚本改写。
        var raw = new byte[] { 0xAA, 0xBB, 0xCC, 0xDD };
        const string title = "原始数据";

        TrafficEntry? captured = null;
        EventHandler handler = (_, _) =>
        {
            var match = state.Traffic.FirstOrDefault(e =>
                e.Data.Length == raw.Length && e.Data.SequenceEqual(raw) && e.Title == title);
            if (match is not null) captured = match;
        };
        state.Changed += handler;
        try
        {
            Logger.ShowRawData(title, raw, true);
        }
        finally
        {
            state.Changed -= handler;
            Global.setting.DisableLog = disableLog;
        }

        Assert.NotNull(captured);
        Assert.Equal(title, captured!.Title);
        Assert.True(captured.Send);
        Assert.Equal(raw, captured.Data);
        Assert.Equal("AA BB CC DD", captured.Hex);
    }

    [Fact]
    public void UartRawSentEvent_CreatesTitledTrafficEntryWithoutHardware()
    {
        var state = DeviceState.Shared;
        var disableLog = Global.setting.DisableLog;
        Global.setting.DisableLog = false;

        var raw = new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55 };

        TrafficEntry? captured = null;
        EventHandler handler = (_, _) =>
        {
            var match = state.Traffic.FirstOrDefault(e =>
                e.Data.Length == raw.Length && e.Data.SequenceEqual(raw) &&
                KnownRawTitles.Contains(e.Title));
            if (match is not null) captured = match;
        };
        state.Changed += handler;
        try
        {
            // 直接触发 Uart 的事件委托，模拟 SendData 内部 showSendRaw 门控通过后的回调，
            // 无需打开真实串口。若 DeviceState 未订阅，subscribers 为 null 或不会生成条目。
            var field = typeof(Uart).GetField("UartDataRawSent", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            var subscribers = field!.GetValue(Global.uart) as Delegate;
            Assert.NotNull(subscribers);
            subscribers!.DynamicInvoke(raw, EventArgs.Empty);
        }
        finally
        {
            state.Changed -= handler;
            Global.setting.DisableLog = disableLog;
        }

        Assert.NotNull(captured);
        Assert.Contains(captured!.Title, KnownRawTitles);
        Assert.True(captured.Send);
        Assert.Equal(raw, captured.Data);
        Assert.Equal("11 22 33 44 55", captured.Hex);
    }
}
