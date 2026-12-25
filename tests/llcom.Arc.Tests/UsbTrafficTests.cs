using System.Reflection;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 验证 UsbPage 对 UsbChannel.DataReceived 的订阅桥接：
/// 接收数据经 UsbTrafficBridge -> Logger.ShowRawData -> DeviceState 生成带时间/方向/文本/HEX 的 Raw 条目；
/// 发送数据不在桥接中重复显示（发送由 UsbPage 按钮的 Logger.ShowData(data, true) 负责）。
/// 全部为纯内存测试，不打开真实 USB 设备。
/// </summary>
public class UsbTrafficTests
{
    private static readonly byte[] RxPayload = { 0x41, 0x42, 0x43, 0x44 };
    private static readonly byte[] TxPayload = { 0xD1, 0xD2, 0xD3 };

    [Fact]
    public void Wire_ReceivedData_ShowsRawTrafficEntry()
    {
        var state = DeviceState.Shared;
        var disableLog = Global.setting.DisableLog;
        Global.setting.DisableLog = false;

        TrafficEntry? captured = null;
        EventHandler handler = (_, _) =>
        {
            var match = state.Traffic.FirstOrDefault(e =>
                e.Data.Length == RxPayload.Length && e.Data.SequenceEqual(RxPayload));
            if (match is not null) captured = match;
        };
        state.Changed += handler;
        try
        {
            using var channel = UsbChannel.Create();
            UsbTrafficBridge.Wire(channel);
            RaiseDataReceived(channel, RxPayload, sent: false);
        }
        finally
        {
            state.Changed -= handler;
            Global.setting.DisableLog = disableLog;
        }

        Assert.NotNull(captured);
        Assert.False(captured!.Send);
        Assert.Contains("USB RX", captured.Title);
        Assert.Equal(RxPayload, captured.Data);
        Assert.Equal("41 42 43 44", captured.Hex);
    }

    [Fact]
    public void Wire_SentData_DoesNotShowRawEntry()
    {
        // 发送方向的 DataReceived 不应经桥接产生 Raw 条目，避免与发送按钮的 Logger.ShowData 重复显示。
        var state = DeviceState.Shared;
        var disableLog = Global.setting.DisableLog;
        Global.setting.DisableLog = false;

        var raised = false;
        EventHandler handler = (_, _) =>
        {
            if (state.Traffic.Any(e => e.Data.Length == TxPayload.Length &&
                                       e.Data.SequenceEqual(TxPayload) &&
                                       e.Title.Contains("USB")))
                raised = true;
        };
        state.Changed += handler;
        try
        {
            using var channel = UsbChannel.Create();
            UsbTrafficBridge.Wire(channel);
            RaiseDataReceived(channel, TxPayload, sent: true);
        }
        finally
        {
            state.Changed -= handler;
            Global.setting.DisableLog = disableLog;
        }

        Assert.False(raised);
    }

    [Fact]
    public void Wire_NullData_ShowsEmptyRawEntry()
    {
        // 边界：DataReceived 携带 null 数据时桥接不抛异常，显示一条空 Raw 条目。
        var state = DeviceState.Shared;
        var disableLog = Global.setting.DisableLog;
        Global.setting.DisableLog = false;

        var raised = false;
        EventHandler handler = (_, _) =>
        {
            if (state.Traffic.Any(e => e.Title.Contains("USB RX (0 bytes)")))
                raised = true;
        };
        state.Changed += handler;
        try
        {
            using var channel = UsbChannel.Create();
            UsbTrafficBridge.Wire(channel);
            RaiseDataReceived(channel, null, sent: false);
        }
        finally
        {
            state.Changed -= handler;
            Global.setting.DisableLog = disableLog;
        }

        Assert.True(raised);
    }

    [Fact]
    public void UsbPageConstructor_WiresSharedChannel()
    {
        // 验证 UsbPage 构造时确实订阅了共享通道的 DataReceived。
        var field = typeof(UsbChannel).GetField("DataReceived", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var before = (field!.GetValue(UsbChannel.Shared) as Delegate)?.GetInvocationList().Length ?? 0;

        _ = new UsbPage();

        var after = (field.GetValue(UsbChannel.Shared) as Delegate)?.GetInvocationList().Length ?? 0;
        Assert.True(after > before, "UsbPage 应在构造时订阅共享 UsbChannel.DataReceived");
    }

    private static void RaiseDataReceived(UsbChannel channel, byte[]? data, bool sent)
    {
        var field = typeof(UsbChannel).GetField("DataReceived", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var subscribers = field!.GetValue(channel) as Delegate;
        Assert.NotNull(subscribers);
        subscribers!.DynamicInvoke(channel, new UsbDataEventArgs(data!, sent));
    }
}
