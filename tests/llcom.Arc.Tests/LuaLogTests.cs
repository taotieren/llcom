using System.Reflection;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

public class LuaLogTests
{
    [Fact]
    public void LuaApis_PrintLog_DeliversRealTextToDeviceState()
    {
        var state = DeviceState.Shared;
        state.ClearLuaLogs();
        state.LuaLogPaused = false;
        try
        {
            LuaApis.PrintLog("hello from Lua print");
            Assert.Contains(state.LuaLogs, line =>
                line.EndsWith("hello from Lua print", StringComparison.Ordinal) &&
                line.StartsWith("[", StringComparison.Ordinal));
        }
        finally
        {
            state.ClearLuaLogs();
        }
    }

    [Fact]
    public void DeviceState_LuaLogPaused_DropsNewLogsAndKeepsOldOnes()
    {
        var state = DeviceState.Shared;
        state.ClearLuaLogs();
        state.LuaLogPaused = false;
        try
        {
            LuaApis.PrintLog("before-pause");
            state.LuaLogPaused = true;
            LuaApis.PrintLog("during-pause");

            Assert.Contains(state.LuaLogs, line => line.EndsWith("before-pause", StringComparison.Ordinal));
            Assert.DoesNotContain(state.LuaLogs, line => line.EndsWith("during-pause", StringComparison.Ordinal));

            state.LuaLogPaused = false;
            LuaApis.PrintLog("after-pause");
            Assert.Contains(state.LuaLogs, line => line.EndsWith("after-pause", StringComparison.Ordinal));
        }
        finally
        {
            state.LuaLogPaused = false;
            state.ClearLuaLogs();
        }
    }

    [Fact]
    public void DeviceState_ClearLuaLogs_KeepsTrafficAndEntries()
    {
        var state = DeviceState.Shared;
        state.ClearLuaLogs();
        state.LuaLogPaused = false;
        state.Add("status-entry-marker");
        Logger.ShowData(new byte[] { 0x41 }, true);
        try
        {
            LuaApis.PrintLog("lua-log-marker");
            Assert.Contains(state.LuaLogs, line => line.EndsWith("lua-log-marker", StringComparison.Ordinal));

            state.ClearLuaLogs();
            Assert.Empty(state.LuaLogs);
            Assert.Contains(state.Entries, entry => entry.Contains("status-entry-marker", StringComparison.Ordinal));
            Assert.NotEmpty(state.Traffic);
        }
        finally
        {
            state.ClearLuaLogs();
        }
    }

    [Fact]
    public void DeviceState_LuaLog_EnforcesLineCap()
    {
        var state = DeviceState.Shared;
        state.ClearLuaLogs();
        state.LuaLogPaused = false;
        try
        {
            for (var i = 0; i < 1005; i++)
                LuaApis.PrintLog($"cap-line-{i}");

            var logs = state.LuaLogs;
            Assert.Contains(logs, line => line.Contains("Lua log too long, auto clear.", StringComparison.Ordinal));
            Assert.Contains(logs, line => line.EndsWith("cap-line-1004", StringComparison.Ordinal));
            Assert.True(logs.Count <= 1002);
        }
        finally
        {
            state.ClearLuaLogs();
        }
    }

    [Fact]
    public void LuaApis_InputBox_UsesRegisteredHandler()
    {
        var original = LuaApis.InputBoxHandler;
        try
        {
            LuaApis.InputBoxHandler = (prompt, def, title) =>
            {
                Assert.Equal("prompt-text", prompt);
                Assert.Equal("default-text", def);
                Assert.Equal("title-text", title);
                return Task.FromResult((true, "typed-text"));
            };
            Assert.True(LuaApis.InputBox("prompt-text", out var value, "default-text", "title-text"));
            Assert.Equal("typed-text", value);

            LuaApis.InputBoxHandler = null;
            Assert.False(LuaApis.InputBox("p", out var fallback, "def"));
            Assert.Equal("def", fallback);

            LuaApis.InputBoxHandler = (_, _, _) => throw new InvalidOperationException("dialog unavailable");
            Assert.False(LuaApis.InputBox("p", out var safeFallback, "def2"));
            Assert.Equal("def2", safeFallback);
        }
        finally
        {
            LuaApis.InputBoxHandler = original;
        }
    }

    [Fact]
    public void LuaPage_Build_ShowsRealLuaLogs()
    {
        var state = DeviceState.Shared;
        state.ClearLuaLogs();
        state.LuaLogPaused = false;
        try
        {
            LuaApis.PrintLog("lua-page-visible-marker");
            var page = new LuaPage();
            var build = typeof(Component).GetMethod(
                "Build",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(build);

            var node = build!.Invoke(page, null);
            Assert.NotNull(node);

            var logBoxes = CollectTextBoxes((Node)node!).Where(box => box.IsReadOnly).ToArray();
            Assert.NotEmpty(logBoxes);
            Assert.Contains(logBoxes, box =>
                box.Text is not null && box.Text.Contains("lua-page-visible-marker", StringComparison.Ordinal));
        }
        finally
        {
            state.ClearLuaLogs();
        }
    }

    private static IEnumerable<TextBox> CollectTextBoxes(Node node)
    {
        if (node is TextBox box) yield return box;

        var children = node.GetType().GetProperty("Children")?.GetValue(node);
        if (children is not IEnumerable<Node> nodes) yield break;

        foreach (var child in nodes)
            foreach (var found in CollectTextBoxes(child))
                yield return found;
    }
}
