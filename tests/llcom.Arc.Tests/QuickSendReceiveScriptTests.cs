using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Llcom.Arc.Tests;

/// <summary>
/// 快捷发送接收脚本临时切换与恢复链路测试（不依赖真实串口硬件）。
/// </summary>
public sealed class QuickSendReceiveScriptTests : IDisposable
{
    private readonly string _scriptDir = Path.Combine(AppContext.BaseDirectory, QuickSendReceiveScriptService.ScriptPath);
    private readonly List<string> _tempScripts = new();
    private readonly string _savedRecvScript = Global.setting.recvScript;

    public QuickSendReceiveScriptTests()
    {
        Directory.CreateDirectory(_scriptDir);
        Global.setting.recvScript = "default";
        QuickSendReceiveScriptService.UpdateBackup("default");
        QuickSendReceiveScriptService.Restore();
    }

    public void Dispose()
    {
        QuickSendReceiveScriptService.Restore();
        Global.setting.recvScript = _savedRecvScript;
        LuaLoader.ClearRun();
        foreach (var path in _tempScripts)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    private string WriteScript(string name, string content)
    {
        var path = Path.Combine(_scriptDir, name + ".lua");
        if (!File.Exists(path)) _tempScripts.Add(path);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public void ArmQuickSend_SwitchesReceiveScriptAndRestores()
    {
        WriteScript("test-qs-recv-echo", "return uartData");
        var item = new ToSendData { recvScriptPath = "test-qs-recv-echo", recvScriptPara = "PARA" };

        var ctx = QuickSendReceiveScriptService.ArmQuickSend(item);

        Assert.NotNull(ctx);
        Assert.Equal("test-qs-recv-echo", ctx!.Script);
        Assert.Equal("test-qs-recv-echo", Global.setting.recvScript);

        var converted = ReceiveConvertService.Convert(Encoding.UTF8.GetBytes("RX"));
        Assert.Equal("RX", Encoding.UTF8.GetString(converted));

        QuickSendReceiveScriptService.Restore();
        Assert.Equal("default", Global.setting.recvScript);
        Assert.False(QuickSendReceiveScriptService.TryGetActive(out _));
        Assert.Equal("RX", Encoding.UTF8.GetString(ReceiveConvertService.Convert(Encoding.UTF8.GetBytes("RX"))));
    }

    [Fact]
    public void ArmQuickSend_WithoutScriptPath_RestoresBackup()
    {
        Global.setting.recvScript = "backup-script";
        var item = new ToSendData { recvScriptPath = "", recvScriptPara = "PARA" };

        var ctx = QuickSendReceiveScriptService.ArmQuickSend(item);

        Assert.Null(ctx);
        Assert.Equal("backup-script", Global.setting.recvScript);
        Assert.False(QuickSendReceiveScriptService.TryGetActive(out _));
    }

    [Fact]
    public void ArmQuickSend_MissingScriptFile_FallsBackToDefaultAndClearsPath()
    {
        var defaultPath = Path.Combine(_scriptDir, "default.lua");
        var defaultExisted = File.Exists(defaultPath);
        var item = new ToSendData { recvScriptPath = "qs-missing-script-xyz", recvScriptPara = "PARA" };

        var ctx = QuickSendReceiveScriptService.ArmQuickSend(item);

        Assert.NotNull(ctx);
        Assert.Equal("default", ctx!.Script);
        Assert.Equal("", item.recvScriptPath);
        Assert.Equal("default", Global.setting.recvScript);
        Assert.True(File.Exists(defaultPath));
        if (!defaultExisted) _tempScripts.Add(defaultPath);
    }

    [Fact]
    public void ArmQuickSend_RejectsPathTraversal()
    {
        Global.setting.recvScript = "backup-script";
        foreach (var bad in new[] { "../evil", "sub/evil", "sub\\evil", "..", "a..b", "C:evil" })
        {
            var item = new ToSendData { recvScriptPath = bad, recvScriptPara = "PARA" };
            var ctx = QuickSendReceiveScriptService.ArmQuickSend(item);
            Assert.Null(ctx);
            Assert.Equal("backup-script", Global.setting.recvScript);
        }
    }

    [Fact]
    public void LoggerSentFrame_RestoresBackupExceptWhenSuppressed()
    {
        WriteScript("test-qs-recv-log", "return uartData");
        var item = new ToSendData { recvScriptPath = "test-qs-recv-log", recvScriptPara = "PARA" };

        QuickSendReceiveScriptService.ArmQuickSend(item);
        using (QuickSendReceiveScriptService.SuppressSendRestore())
            Logger.ShowData(new byte[] { 0x01 }, true);
        Assert.True(QuickSendReceiveScriptService.TryGetActive(out _));
        Assert.Equal("test-qs-recv-log", Global.setting.recvScript);

        Logger.ShowData(new byte[] { 0x01 }, true);
        Assert.False(QuickSendReceiveScriptService.TryGetActive(out _));
        Assert.Equal("default", Global.setting.recvScript);
    }

    [Fact]
    public void ReceiveConvertService_UsesExplicitScript()
    {
        WriteScript("test-qs-recv-explicit", "return { 0xAA, 0xBB }");
        var result = ReceiveConvertService.Convert(new byte[] { 0x01 }, "test-qs-recv-explicit");
        Assert.Equal(new byte[] { 0xAA, 0xBB }, result);
    }
}
