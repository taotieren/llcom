using System.Collections;
using System.Reflection;
using System.Text;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 旧 WPF UI 与 Arc 数据区语义对齐回归（独占测试文件）：
/// 1) 清日志只清收发显示，不清曲线点（MainWindow.xaml.cs:730-733 / Logger.cs:19-22 / DataShowPage.xaml.cs:49-53）；
/// 2) 收发历史无 200 条静默截断，显示与保存路径一致（DataShowPage.xaml.cs:106-126,259-289）；
/// 3) 锁定只停自动滚动、仍追加新数据，解锁恢复自动滚动（DataShowPage.xaml.cs:40,109-110,123-124,139-142）；
/// 4) 常规发送无条件恢复备份接收脚本，快捷发送抑制范围不受影响（MainWindow.xaml.cs:843-848）。
/// </summary>
public sealed class DataDisplayParityTests : IDisposable
{
    private static readonly MethodInfo BuildMethod =
        typeof(Component).GetMethod("Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static readonly MethodInfo BuildSaveTextMethod =
        typeof(DataPage).GetMethod("BuildSaveText", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo ShouldAutoScrollMethod =
        typeof(DataPage).GetMethod("ShouldAutoScroll", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo SendMethod =
        typeof(SendPage).GetMethod("Send", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly (int timeout, int showHexFormat, bool EnableSymbol, bool DisableLog, int encoding,
        bool showSend, bool showSendRaw, bool extraEnter, string sendScript, string recvScript, string dataToSend) _saved;
    private readonly List<string> _tempScripts = new();

    public DataDisplayParityTests()
    {
        var s = Global.setting;
        _saved = (s.timeout, s.showHexFormat, s.EnableSymbol, s.DisableLog, s.encoding,
            s.showSend, s.showSendRaw, s.extraEnter, s.sendScript, s.recvScript, s.dataToSend);
        s.timeout = 50;
        s.showHexFormat = 0;
        s.EnableSymbol = true;
        s.DisableLog = false;
        s.encoding = 65001;
        s.showSend = false;
        s.showSendRaw = false;
        s.extraEnter = false;
        s.sendScript = "default";
        QuickSendReceiveScriptService.Restore();
        DeviceState.Shared.Clear();
        DeviceState.Shared.ClearPoints();
    }

    public void Dispose()
    {
        QuickSendReceiveScriptService.Restore();
        var s = Global.setting;
        s.timeout = _saved.timeout;
        s.showHexFormat = _saved.showHexFormat;
        s.EnableSymbol = _saved.EnableSymbol;
        s.DisableLog = _saved.DisableLog;
        s.encoding = _saved.encoding;
        s.showSend = _saved.showSend;
        s.showSendRaw = _saved.showSendRaw;
        s.extraEnter = _saved.extraEnter;
        s.sendScript = _saved.sendScript;
        s.recvScript = _saved.recvScript;
        s.dataToSend = _saved.dataToSend;
        SerialConnectionService.Shared.PendingSends.ClearPending();
        LuaLoader.ClearRun();
        DeviceState.Shared.Clear();
        DeviceState.Shared.ClearPoints();
        foreach (var path in _tempScripts)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void ClearLog_ClearsTrafficAndEntries_ButKeepsPlotPoints()
    {
        // 旧 UI MainWindow.xaml.cs:730-733 只调用 Logger.ClearData()，DataShowPage 清列表/文本框，
        // PlotPage 曲线点不在 DataClearEvent 订阅者中。
        LuaApis.AddPoint(1.5, 0);
        EmitRaw("CLEAR-ME");
        DeviceState.Shared.Add("status-entry");
        Assert.NotEmpty(DeviceState.Shared.Points);
        Assert.NotEmpty(DeviceState.Shared.Traffic);
        Assert.NotEmpty(DeviceState.Shared.Entries);

        Logger.ClearData();

        Assert.Empty(DeviceState.Shared.Entries);
        Assert.Empty(DeviceState.Shared.Traffic);
        Assert.Single(DeviceState.Shared.Points);

        // PlotPage 专用清空仍只清曲线点。
        DeviceState.Shared.ClearPoints();
        Assert.Empty(DeviceState.Shared.Points);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(-1)]
    public void TrafficHistory_HasNo200EntryCap_AndDisplayMatchesSave(int timeout)
    {
        Global.setting.timeout = timeout;
        const int count = 260; // 超过旧实现的 200 静默截断
        for (var i = 0; i < count; i++)
            EmitRaw($"M{i:D3}");

        Assert.Equal(count, DeviceState.Shared.Traffic.Count);
        Assert.Contains("M000", TrafficFormatter.Format(DeviceState.Shared.Traffic[^1].Data, true));
        Assert.Contains($"M{count - 1:D3}", TrafficFormatter.Format(DeviceState.Shared.Traffic[0].Data, true));

        var displayText = DisplayText(BuildPage(new DataPage()));
        Assert.Contains("M000", displayText);
        Assert.Contains($"M{count - 1:D3}", displayText);

        var entries = DeviceState.Shared.Traffic.ToArray();
        var saveText = (string)BuildSaveTextMethod.Invoke(null, new object[] { entries, 0, true })!;
        Assert.Contains("M000", saveText);
        Assert.Contains($"M{count - 1:D3}", saveText);
        // 连续模式下保存文本与屏幕文本同源（emptyText 为空）。
        if (timeout < 0)
            Assert.Equal(TrafficTextBuilder.Build(entries, 0, true, true, ""), saveText);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(-1)]
    public void DisplayAndSaveText_NormalizeSerialCrLfAndTabConsistently(int timeout)
    {
        Global.setting.timeout = timeout;
        Global.setting.EnableSymbol = false;
        EmitRaw("A\r\nB\tC");

        var displayText = DisplayText(BuildPage(new DataPage()));
        var entries = DeviceState.Shared.Traffic.ToArray();
        var saveText = (string)BuildSaveTextMethod.Invoke(null, new object[] { entries, 0, false })!;

        Assert.Contains("A\nB    C", displayText);
        Assert.DoesNotContain("\r\n", displayText, StringComparison.Ordinal);
        Assert.DoesNotContain("\t", displayText, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\n", saveText, StringComparison.Ordinal);
        Assert.DoesNotContain("\t", saveText, StringComparison.Ordinal);
        if (timeout < 0)
            Assert.Equal(displayText, saveText);
        else
            Assert.Contains("A\nB    C", saveText);
    }

    [Fact]
    public void Lock_StopsAutoScrollOnly_AppendsDataUntilUnlock()
    {
        // 纯逻辑：锁定只关自动滚动（旧 UI LockLog 仅门控 ScrollToEnd），不冻结数据。
        Assert.False((bool)ShouldAutoScrollMethod.Invoke(null, new object[] { true })!);
        Assert.True((bool)ShouldAutoScrollMethod.Invoke(null, new object[] { false })!);

        EmitRaw("BEFORE-LOCK");
        var page = new DataPage();
        SetField(page, "_locked", true);
        Assert.Contains("BEFORE-LOCK", DisplayText(BuildPage(page)));

        // 锁定期间新数据仍追加到显示与保存源，而不是被冻结快照挡住。
        EmitRaw("AFTER-LOCK");
        var lockedText = DisplayText(BuildPage(page));
        Assert.Contains("BEFORE-LOCK", lockedText);
        Assert.Contains("AFTER-LOCK", lockedText);

        // UI 侧滚动由 AfterLayoutScrollToEnd 在 Root.RequestAfterLayout 后调用
        // ScrollController.ScrollTo(..., ScrollAnimation.Instant)，并以 ShouldAutoScroll(_locked) 门控；
        // 无 UI 宿主时此处验证按钮解锁语义与数据追加语义。
        InvokeClick(FindButton(BuildPage(page), "Unlock")!);
        Assert.False((bool)GetField(page, "_locked")!);
        var unlockedText = DisplayText(BuildPage(page));
        Assert.Contains("BEFORE-LOCK", unlockedText);
        Assert.Contains("AFTER-LOCK", unlockedText);
    }

    [Fact]
    public void RegularSend_RestoresBackupScript_EvenWhenShowSendDisabled()
    {
        // 旧 UI MainWindow.xaml.cs:843-848：常规发送无条件 setting.recvScript = recvScriptBackup。
        // Arc 中 showSend=false 时 Uart.EmitSentData (Models/Uart.cs:420) 跳过 Logger.ShowData，
        // 因此不能只依赖 Logger.DataShowTask 兜底恢复。
        Global.setting.showSend = false;
        Global.setting.recvScript = "backup-recv";
        QuickSendReceiveScriptService.UpdateBackup("backup-recv");
        WriteScript(QuickSendReceiveScriptService.ScriptPath, "test-parity-recv", "return uartData");
        WriteScript("user_script_send_convert/", "test-parity-halt-send", "error('halt-send')");
        Global.setting.sendScript = "test-parity-halt-send";

        var item = new ToSendData { recvScriptPath = "test-parity-recv" };
        QuickSendReceiveScriptService.ArmQuickSend(item);
        Assert.Equal("test-parity-recv", Global.setting.recvScript);

        // 快捷发送自身的抑制范围：即使同线程调用 Restore() 也不得恢复备份脚本。
        using (QuickSendReceiveScriptService.SuppressSendRestore())
        {
            QuickSendReceiveScriptService.Restore();
            Assert.Equal("test-parity-recv", Global.setting.recvScript);
            Assert.True(QuickSendReceiveScriptService.TryGetActive(out _));
        }

        // 常规发送路径（发送脚本故意抛错以避开真实串口连接）仍无条件恢复备份脚本。
        var page = new SendPage();
        SetField(page, "_message", "PING");
        SendMethod.Invoke(page, null);

        Assert.Equal("backup-recv", Global.setting.recvScript);
        Assert.False(QuickSendReceiveScriptService.TryGetActive(out _));
    }

    private void WriteScript(string relativeDir, string name, string content)
    {
        var dir = Path.Combine(Global.ProfilePath, relativeDir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".lua");
        if (!File.Exists(path)) _tempScripts.Add(path);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static void EmitRaw(string marker) =>
        Logger.ShowRawData("RAW", Encoding.UTF8.GetBytes(marker), false);

    private static object BuildPage(DataPage page) => BuildMethod.Invoke(page, null)!;

    private static string DisplayText(object root)
    {
        var display = AllNodes(root).First(n => n.GetType().GetProperty("Id")?.GetValue(n) as string == DataPage.TerminalDisplayId);
        var children = Children(display);
        Assert.Single(children);
        var node = children[0];
        return node.GetType().Name == "TextBox"
            ? node.GetType().GetProperty("Text")?.GetValue(node)?.ToString() ?? ""
            : string.Concat(AllNodes(node).Where(n => n.GetType().Name == "Span").Select(SpanText));
    }

    private static string SpanText(object node) =>
        string.Concat(Children(node).Select(c =>
            c is string s ? s :
            c.GetType().GetProperty("Text")?.GetValue(c)?.ToString()
            ?? (c.GetType().Name == "Span" ? SpanText(c) : "")));

    private static IReadOnlyList<object> Children(object node)
    {
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable list)
            return Array.Empty<object>();
        return list.Cast<object>().Where(o => o is not null).ToArray()!;
    }

    private static IEnumerable<object> AllNodes(object node)
    {
        yield return node;
        foreach (var child in Children(node))
            foreach (var item in AllNodes(child))
                yield return item;
    }

    private static object? FindButton(object root, string label) =>
        AllNodes(root).FirstOrDefault(n =>
            n.GetType().Name == "Button" &&
            n.GetType().GetProperty("OnClick") is not null &&
            string.Equals(SpanText(n), label, StringComparison.Ordinal));

    private static void InvokeClick(object button)
    {
        var callback = button.GetType().GetProperty("OnClick")?.GetValue(button) as Delegate;
        Assert.NotNull(callback);
        callback!.DynamicInvoke(new object?[] { null });
    }

    private static object? GetField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target);

    private static void SetField(object target, string name, object? value)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field!.SetValue(target, value);
    }
}
