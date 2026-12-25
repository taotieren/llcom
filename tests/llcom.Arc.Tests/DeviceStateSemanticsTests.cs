using System.Reflection;
using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 验证 DeviceState 两处数据区语义：
/// 1) 接收脚本只作用于普通串口接收（DataShowPara），带标题 Raw 条目不转换；
/// 2) ClearPoints() 只清曲线点，Clear() 按旧 UI 清日志语义只清收发显示而保留曲线点。
/// </summary>
public sealed class DeviceStateSemanticsTests : IDisposable
{
    private readonly DeviceState _state = DeviceState.Shared;
    private readonly string _savedRecvScript = Global.setting.recvScript;
    private readonly bool _savedDisableLog = Global.setting.DisableLog;
    private readonly string _scriptDir = Path.Combine(Global.ProfilePath, QuickSendReceiveScriptService.ScriptPath);
    private readonly List<string> _tempScripts = new();

    public DeviceStateSemanticsTests()
    {
        QuickSendReceiveScriptService.Restore();
        Global.setting.DisableLog = false;
        _state.Clear();
        _state.ClearPoints();
    }

    public void Dispose()
    {
        QuickSendReceiveScriptService.Restore();
        Global.setting.recvScript = _savedRecvScript;
        Global.setting.DisableLog = _savedDisableLog;
        LuaLoader.ClearRun();
        _state.Clear();
        _state.ClearPoints();
        foreach (var path in _tempScripts)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    private string WriteReceiveScript(string name, string content)
    {
        Directory.CreateDirectory(_scriptDir);
        var path = Path.Combine(_scriptDir, name + ".lua");
        if (!File.Exists(path)) _tempScripts.Add(path);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        Global.setting.recvScript = name;
        return path;
    }

    [Fact]
    public void DataShowRaw_ReceiveDirection_DoesNotRunReceiveConvertScript()
    {
        WriteReceiveScript("test-devstate-sem-raw", "return { 0xAA, 0xBB }");
        var raw = new byte[] { 0x01, 0x02, 0x03 };
        const string title = "NetLab";

        TrafficEntry? captured = null;
        EventHandler handler = (_, _) =>
            captured = _state.Traffic.FirstOrDefault(e => e.Title == title && e.IsRaw);
        _state.Changed += handler;
        try
        {
            Logger.ShowRawData(title, raw, false);
        }
        finally
        {
            _state.Changed -= handler;
        }

        Assert.NotNull(captured);
        Assert.False(captured!.Send);
        Assert.True(captured.IsRaw);
        Assert.Equal(raw, captured.Data);
        Assert.Equal("01 02 03", captured.Hex);
    }

    [Fact]
    public void DataShowPara_ReceiveDirection_RunsReceiveConvertScript()
    {
        WriteReceiveScript("test-devstate-sem-para", "return { 0xAA, 0xBB }");
        var input = new byte[] { 0x01, 0x02, 0x03 };

        TrafficEntry? captured = null;
        EventHandler handler = (_, _) =>
            captured = _state.Traffic.FirstOrDefault(e => e.Title == "RX" && !e.IsRaw);
        _state.Changed += handler;
        try
        {
            Logger.ShowData(input, false);
        }
        finally
        {
            _state.Changed -= handler;
        }

        Assert.NotNull(captured);
        Assert.False(captured!.Send);
        Assert.False(captured.IsRaw);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, captured.Data);
        Assert.Equal("AA BB", captured.Hex);
    }

    [Fact]
    public void ClearPoints_OnlyClearsPlotPoints()
    {
        LuaApis.AddPoint(1.5, 0);
        Logger.ShowData(new byte[] { 0x41, 0x42 }, true);

        Assert.NotEmpty(_state.Points);
        Assert.NotEmpty(_state.Entries);
        Assert.NotEmpty(_state.Traffic);
        var entries = _state.Entries;
        var traffic = _state.Traffic;

        _state.ClearPoints();

        Assert.Empty(_state.Points);
        Assert.Equal(entries, _state.Entries);
        Assert.Equal(traffic, _state.Traffic);
    }

    [Fact]
    public void PlotPage_ClearPlot_OnlyClearsPlotPoints()
    {
        LuaApis.AddPoint(2.5, 1);
        Logger.ShowData(new byte[] { 0x41, 0x42 }, true);
        var entries = _state.Entries;
        var traffic = _state.Traffic;

        var page = new PlotPage();
        var clearPlot = typeof(PlotPage).GetMethod("ClearPlot", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(clearPlot);
        clearPlot!.Invoke(page, null);

        Assert.Empty(_state.Points);
        Assert.Equal(entries, _state.Entries);
        Assert.Equal(traffic, _state.Traffic);
    }

    [Fact]
    public void Clear_ClearsEntriesAndTrafficButKeepsPlotPoints()
    {
        LuaApis.AddPoint(3.5, 2);
        Logger.ShowData(new byte[] { 0x41, 0x42 }, true);
        var points = _state.Points;

        // 旧 UI MainWindow.xaml.cs:730-733 -> Logger.cs:19-22 -> DataShowPage.xaml.cs:49-53：
        // 清日志只清收发显示，曲线点由 PlotPage 独立清零。
        Logger.ClearData();

        Assert.Empty(_state.Entries);
        Assert.Empty(_state.Traffic);
        Assert.Equal(points, _state.Points);

        // PlotPage 专用清空才把曲线点清零。
        _state.ClearPoints();
        Assert.Empty(_state.Points);
    }
}
