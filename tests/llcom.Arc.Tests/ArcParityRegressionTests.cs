using System.Collections;
using System.Reflection;
using AwA.Arc;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 本轮 Arc 与旧 UI 对齐改动的低成本回归测试（无硬件/网络依赖）。
/// </summary>
public sealed class ArcParityRegressionTests
{
    [Fact]
    public void DeviceState_OnDataShow_TrafficEntryHexIsNotTruncatedTo64Bytes()
    {
        var state = DeviceState.Shared;
        var savedDisableLog = Global.setting.DisableLog;
        var data = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();
        const string title = "RegressionHex100";
        TrafficEntry? captured = null;
        EventHandler handler = (_, _) =>
            captured = state.Traffic.FirstOrDefault(e => e.Title == title && e.IsRaw);
        try
        {
            Global.setting.DisableLog = false;
            state.Clear();
            state.Changed += handler;
            Logger.ShowRawData(title, data, false);
        }
        finally
        {
            state.Changed -= handler;
            Global.setting.DisableLog = savedDisableLog;
            state.Clear();
        }

        Assert.NotNull(captured);
        Assert.Equal(data, captured!.Data);
        Assert.Equal(Global.Byte2Hex(data, " ", data.Length), captured.Hex);
        Assert.Equal(100, captured.Hex.Split(' ').Length);
        Assert.Contains("63", captured.Hex.Split(' '));
    }

    [Theory]
    [InlineData("custom_run_script", "custom_run_script.lua")]
    [InlineData("already.lua", "already.lua")]
    [InlineData("", "example.lua")]
    public void LuaPage_InitialScript_FollowsRunScriptSetting(string configured, string expected)
    {
        var setting = Global.setting;
        var saved = setting.runScript;
        try
        {
            setting.runScript = configured;
            var page = new LuaPage();
            var field = typeof(LuaPage).GetField("_script",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            Assert.Equal(expected, field!.GetValue(page));
        }
        finally
        {
            setting.runScript = saved;
        }
    }

    [Fact]
    public void DataPage_DisplayHost_HasTerminalDisplayIdAndIsFocusable()
    {
        var root = BuildPage(new DataPage());
        var host = CollectNodes(root).FirstOrDefault(n =>
            n.GetType().GetProperty("Id")?.GetValue(n) as string == DataPage.TerminalDisplayId);
        Assert.NotNull(host);
        Assert.Equal(0, host!.GetType().GetProperty("TabIndex")?.GetValue(host));
        Assert.NotNull(host.GetType().GetProperty("OnFocus")?.GetValue(host));
        Assert.NotNull(host.GetType().GetProperty("OnBlur")?.GetValue(host));
    }

    private static object BuildPage(Component page)
    {
        var build = typeof(Component).GetMethod(
            "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(build);
        return build!.Invoke(page, null)!;
    }

    private static List<object> CollectNodes(object node)
    {
        var collected = new List<object>();
        CollectNodes(node, collected);
        return collected;
    }

    private static void CollectNodes(object node, List<object> collected)
    {
        collected.Add(node);
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable children) return;
        foreach (var child in children)
            if (child is not null) CollectNodes(child, collected);
    }
}
