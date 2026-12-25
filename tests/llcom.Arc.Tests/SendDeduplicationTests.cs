using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 主发送链路去重与事件驱动展示验证（不依赖真实串口硬件）。
/// 对齐旧 UI llcom/Model/Uart.cs:199-225 与 MainWindow.xaml.cs:335-351,797-841：
/// 发送只产生一次 TX 条目，showSendRaw 开启且原始数据与发送数据不同时额外产生一条 Raw 条目。
/// </summary>
public sealed class SendDeduplicationTests : IDisposable
{
    private static readonly string[] KnownRawTitles = { "Raw data", "原始数据" };

    private readonly bool _savedShowSend = Global.setting.showSend;
    private readonly bool _savedShowSendRaw = Global.setting.showSendRaw;
    private readonly bool _savedDisableLog = Global.setting.DisableLog;
    private readonly bool _savedExtraEnter = Global.setting.extraEnter;
    private readonly string _savedSendScript = Global.setting.sendScript;
    private readonly string _savedRecvScript = Global.setting.recvScript;
    private readonly List<string> _tempScripts = new();

    public SendDeduplicationTests()
    {
        Global.setting.DisableLog = false;
        Global.setting.extraEnter = false;
        Global.setting.sendScript = "default";
        QuickSendReceiveScriptService.Restore();
        QuickSendReceiveScriptService.UpdateBackup("default");
        DeviceState.Shared.Clear();
    }

    public void Dispose()
    {
        QuickSendReceiveScriptService.Restore();
        QuickSendReceiveScriptService.UpdateBackup("default");
        Global.setting.showSend = _savedShowSend;
        Global.setting.showSendRaw = _savedShowSendRaw;
        Global.setting.DisableLog = _savedDisableLog;
        Global.setting.extraEnter = _savedExtraEnter;
        Global.setting.sendScript = _savedSendScript;
        Global.setting.recvScript = _savedRecvScript;
        LuaLoader.ClearRun();
        foreach (var path in _tempScripts)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    private string WriteRecvScript(string name, string content)
    {
        var dir = Path.Combine(Global.ProfilePath, QuickSendReceiveScriptService.ScriptPath);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".lua");
        if (!File.Exists(path)) _tempScripts.Add(path);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return name;
    }

    private static int CountDataShowEvents(Action action)
    {
        var count = 0;
        EventHandler<DataShow> handler = (_, _) => count++;
        Logger.DataShowTask += handler;
        try { action(); }
        finally { Logger.DataShowTask -= handler; }
        return count;
    }

    [Fact]
    public void ShouldEmitRaw_DeduplicatesIdenticalPayload()
    {
        var data = new byte[] { 0x41, 0x42, 0x0D, 0x0A };

        Assert.False(Uart.ShouldEmitRaw(data, null));
        Assert.False(Uart.ShouldEmitRaw(data, data));
        Assert.False(Uart.ShouldEmitRaw(data, new byte[] { 0x41, 0x42, 0x0D, 0x0A }));
        Assert.False(Uart.ShouldEmitRaw(Array.Empty<byte>(), Array.Empty<byte>()));
        Assert.True(Uart.ShouldEmitRaw(data, new byte[] { 0x41, 0x42 }));
        Assert.True(Uart.ShouldEmitRaw(data, new byte[] { 0x41, 0x42, 0x0D, 0x0B }));
    }

    [Fact]
    public void EmitSentData_IdenticalDataAndRaw_ProducesSingleTxEntry()
    {
        Global.setting.showSend = true;
        Global.setting.showSendRaw = true;
        DeviceState.Shared.Clear();

        var data = new byte[] { 0x41, 0x42, 0x43 };
        var raw = new byte[] { 0x41, 0x42, 0x43 };

        var events = CountDataShowEvents(() => Global.uart.EmitSentData(data, raw));
        var traffic = DeviceState.Shared.Traffic;

        Assert.Equal(1, events);
        Assert.Single(traffic);
        Assert.Equal("TX", traffic[0].Title);
        Assert.True(traffic[0].Send);
        Assert.False(traffic[0].IsRaw);
        Assert.Equal(data, traffic[0].Data);
        Assert.DoesNotContain(traffic, e => KnownRawTitles.Contains(e.Title));
    }

    [Fact]
    public void EmitSentData_DifferentDataAndRaw_ProducesRawAndTxOnceEach()
    {
        Global.setting.showSend = true;
        Global.setting.showSendRaw = true;
        DeviceState.Shared.Clear();

        var raw = new byte[] { 0x41, 0x42 };
        var data = new byte[] { 0x41, 0x42, 0x0D, 0x0A };

        var events = CountDataShowEvents(() => Global.uart.EmitSentData(data, raw));
        var traffic = DeviceState.Shared.Traffic;

        Assert.Equal(2, events);
        Assert.Equal(2, traffic.Count);

        var rawEntry = Assert.Single(traffic, e => e.IsRaw);
        Assert.Contains(rawEntry.Title, KnownRawTitles);
        Assert.True(rawEntry.Send);
        Assert.Equal(raw, rawEntry.Data);
        Assert.Equal("41 42", rawEntry.Hex);

        var txEntry = Assert.Single(traffic, e => !e.IsRaw);
        Assert.Equal("TX", txEntry.Title);
        Assert.True(txEntry.Send);
        Assert.Equal(data, txEntry.Data);
        Assert.Equal("41 42 0D 0A", txEntry.Hex);
    }

    [Fact]
    public void EmitSentData_RespectsShowSendAndShowSendRawGates()
    {
        var raw = new byte[] { 0x11, 0x22 };
        var data = new byte[] { 0x11, 0x22, 0x33 };

        Global.setting.showSend = false;
        Global.setting.showSendRaw = true;
        DeviceState.Shared.Clear();
        Global.uart.EmitSentData(data, raw);
        var rawOnly = DeviceState.Shared.Traffic;
        var rawEntry = Assert.Single(rawOnly);
        Assert.True(rawEntry.IsRaw);
        Assert.Equal(raw, rawEntry.Data);

        Global.setting.showSend = true;
        Global.setting.showSendRaw = false;
        DeviceState.Shared.Clear();
        Global.uart.EmitSentData(data, raw);
        var txOnly = DeviceState.Shared.Traffic;
        var txEntry = Assert.Single(txOnly);
        Assert.False(txEntry.IsRaw);
        Assert.Equal("TX", txEntry.Title);
        Assert.Equal(data, txEntry.Data);

        Global.setting.showSend = false;
        Global.setting.showSendRaw = false;
        DeviceState.Shared.Clear();
        var events = CountDataShowEvents(() => Global.uart.EmitSentData(data, raw));
        Assert.Equal(0, events);
        Assert.Empty(DeviceState.Shared.Traffic);
    }

    [Fact]
    public void EmitSentData_RawEntryBypassesReceiveScript()
    {
        var script = WriteRecvScript("test-send-dedup-recv", "return { 0x99, 0x99 }");
        QuickSendReceiveScriptService.UpdateBackup(script);
        Global.setting.showSend = true;
        Global.setting.showSendRaw = true;
        DeviceState.Shared.Clear();

        var raw = new byte[] { 0xAA, 0xBB };
        var data = new byte[] { 0xAA, 0xBB, 0x0D, 0x0A };
        Assert.Equal(new byte[] { 0x99, 0x99 }, ReceiveConvertService.Convert(raw));

        Global.uart.EmitSentData(data, raw);
        var traffic = DeviceState.Shared.Traffic;

        var rawEntry = Assert.Single(traffic, e => e.IsRaw);
        Assert.Equal(raw, rawEntry.Data);
        Assert.Equal("AA BB", rawEntry.Hex);

        var txEntry = Assert.Single(traffic, e => !e.IsRaw);
        Assert.Equal(data, txEntry.Data);
        Assert.Equal("AA BB 0D 0A", txEntry.Hex);
    }

    [Fact]
    public void EmitSentData_QuickSendSuppressionAndRegularRestoreStillWork()
    {
        var script = WriteRecvScript("test-send-dedup-qs", "return uartData");
        var item = new ToSendData { recvScriptPath = script };
        Global.setting.showSend = true;
        Global.setting.showSendRaw = true;
        DeviceState.Shared.Clear();

        var raw = new byte[] { 0x31 };
        var data = new byte[] { 0x31, 0x0D, 0x0A };

        using (QuickSendReceiveScriptService.SuppressSendRestore())
        {
            Assert.NotNull(QuickSendReceiveScriptService.ArmQuickSend(item));
            Global.uart.EmitSentData(data, raw);
            Assert.True(QuickSendReceiveScriptService.TryGetActive(out var active));
            Assert.Equal(script, active!.Script);
            Assert.Equal(script, QuickSendReceiveScriptService.EffectiveScript);
        }

        Global.uart.EmitSentData(data, raw);
        Assert.False(QuickSendReceiveScriptService.TryGetActive(out _));
        Assert.Equal("default", QuickSendReceiveScriptService.EffectiveScript);
    }
}
