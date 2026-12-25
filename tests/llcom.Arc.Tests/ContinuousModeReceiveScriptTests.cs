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
/// 对齐旧 UI DataShowPage.xaml.cs:81,99-112,189-211 的接收脚本门控：
/// 连续模式（timeout &lt; 0）直接显示原始字节，不运行 recvScript；
/// 仅分包模式（timeout &gt;= 0）的普通接收条目执行接收转换脚本；
/// 带标题的 DataShowRaw 始终不转换。全部为纯内存测试，不依赖串口硬件。
/// </summary>
public sealed class ContinuousModeReceiveScriptTests : IDisposable
{
    private const string RewriteScript = "return { 0xAA, 0xBB }";
    private const string ClearScript = "return {}";

    private readonly DeviceState _state = DeviceState.Shared;
    private readonly int _savedTimeout = Global.setting.timeout;
    private readonly string _savedRecvScript = Global.setting.recvScript;
    private readonly bool _savedDisableLog = Global.setting.DisableLog;
    private readonly string _scriptDir = Path.Combine(Global.ProfilePath, QuickSendReceiveScriptService.ScriptPath);
    private readonly List<string> _tempScripts = new();

    public ContinuousModeReceiveScriptTests()
    {
        QuickSendReceiveScriptService.Restore();
        Global.setting.DisableLog = false;
        _state.Clear();
    }

    public void Dispose()
    {
        QuickSendReceiveScriptService.Restore();
        Global.setting.timeout = _savedTimeout;
        Global.setting.recvScript = _savedRecvScript;
        Global.setting.DisableLog = _savedDisableLog;
        LuaLoader.ClearRun();
        _state.Clear();
        foreach (var path in _tempScripts)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    private void UseReceiveScript(string name, string content)
    {
        Directory.CreateDirectory(_scriptDir);
        var path = Path.Combine(_scriptDir, name + ".lua");
        if (!File.Exists(path)) _tempScripts.Add(path);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        Global.setting.recvScript = name;
        QuickSendReceiveScriptService.UpdateBackup(name);
    }

    private TrafficEntry CaptureSingleEntry(Action emit)
    {
        _state.Clear();
        var changed = false;
        EventHandler handler = (_, _) => changed = true;
        _state.Changed += handler;
        try
        {
            emit();
        }
        finally
        {
            _state.Changed -= handler;
        }

        Assert.True(changed);
        return Assert.Single(_state.Traffic);
    }

    [Theory]
    [InlineData(RewriteScript)]
    [InlineData(ClearScript)]
    public void ContinuousMode_Receive_KeepsRawBytesWithoutRunningReceiveScript(string script)
    {
        Global.setting.timeout = -1;
        UseReceiveScript("test-cont-mode-rx", script);
        var input = new byte[] { 0x41, 0x42, 0x43 };

        var entry = CaptureSingleEntry(() => Logger.ShowData(input, false));

        Assert.Equal("RX", entry.Title);
        Assert.False(entry.Send);
        Assert.False(entry.IsRaw);
        Assert.Equal(input, entry.Data);
        Assert.Equal("41 42 43", entry.Hex);
    }

    [Fact]
    public void ContinuousMode_SendEcho_KeepsRawBytes()
    {
        Global.setting.timeout = -1;
        UseReceiveScript("test-cont-mode-tx", RewriteScript);
        var input = new byte[] { 0x54, 0x58, 0x31 };

        var entry = CaptureSingleEntry(() => Logger.ShowData(input, true));

        Assert.Equal("TX", entry.Title);
        Assert.True(entry.Send);
        Assert.False(entry.IsRaw);
        Assert.Equal(input, entry.Data);
        Assert.Equal("54 58 31", entry.Hex);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    public void PackagedMode_Receive_RunsReceiveConvertScript(int timeout)
    {
        Global.setting.timeout = timeout;
        UseReceiveScript("test-pack-mode-rx", RewriteScript);
        var input = new byte[] { 0x01, 0x02, 0x03 };

        var entry = CaptureSingleEntry(() => Logger.ShowData(input, false));

        Assert.Equal("RX", entry.Title);
        Assert.False(entry.Send);
        Assert.False(entry.IsRaw);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, entry.Data);
        Assert.Equal("AA BB", entry.Hex);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(50)]
    public void RawEntry_ReceiveDirection_NeverRunsReceiveConvertScript(int timeout)
    {
        Global.setting.timeout = timeout;
        UseReceiveScript("test-raw-mode-rx", RewriteScript);
        var input = new byte[] { 0x01, 0x02, 0x03 };
        const string title = "NetLab";

        var entry = CaptureSingleEntry(() => Logger.ShowRawData(title, input, false));

        Assert.Equal(title, entry.Title);
        Assert.False(entry.Send);
        Assert.True(entry.IsRaw);
        Assert.Equal(input, entry.Data);
        Assert.Equal("01 02 03", entry.Hex);
    }

    [Fact]
    public void ContinuousMode_DisplayText_ShowsOriginalReceivedBytes()
    {
        Global.setting.timeout = -1;
        UseReceiveScript("test-cont-mode-display", ClearScript);
        var input = Encoding.UTF8.GetBytes("ABC");

        CaptureSingleEntry(() => Logger.ShowData(input, false));

        var buildDisplay = typeof(DataPage).GetMethod(
            "BuildDisplay", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(buildDisplay);
        var display = buildDisplay!.Invoke(null, new object[] { _state.Traffic.ToArray(), 0, true });
        Assert.NotNull(display);
        Assert.Equal("TextBox", display!.GetType().Name);
        var text = display.GetType().GetProperty("Text")?.GetValue(display) as string;
        Assert.Equal("ABC", text);
    }
}
