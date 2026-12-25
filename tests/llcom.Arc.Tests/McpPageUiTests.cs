using System.Collections;
using System.Reflection;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>MCP 独立工具页的类型契约、菜单注册与挂载/退订生命周期回归。</summary>
public sealed class McpPageUiTests
{
    [Fact]
    public void McpPage_IsPublicSealedParameterlessComponent()
    {
        var type = typeof(McpPage);
        Assert.True(type.IsPublic);
        Assert.True(type.IsSealed);
        Assert.True(typeof(Component).IsAssignableFrom(type));
        Assert.NotNull(type.GetConstructor(Type.EmptyTypes));
    }

    [Fact]
    public void MainPage_RegistersMcpAsEleventhUtilityToolWithMcpPage()
    {
        var toolType = typeof(MainPage).GetNestedType("Tool", BindingFlags.NonPublic)!;
        Assert.True(Enum.IsDefined(toolType, "Mcp"));
        var mcpTool = Enum.Parse(toolType, "Mcp");

        var utilityTools = typeof(MainPage)
            .GetField("UtilityTools", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null) as IEnumerable;
        Assert.NotNull(utilityTools);
        var items = utilityTools!.Cast<object>().ToList();
        Assert.Equal(11, items.Count);
        var last = items[^1];
        Assert.Equal("ArcMcpToolLabel", Prop<string>(last, "LabelKey"));
        Assert.Equal("MCP", Prop<string>(last, "LabelFallback"));
        Assert.Equal(mcpTool, Prop<object>(last, "Tool"));

        var create = typeof(MainPage).GetMethod("CreateToolPage", BindingFlags.Static | BindingFlags.NonPublic)!;
        var page = create.Invoke(null, new[] { mcpTool });
        Assert.IsType<McpPage>(page);
    }

    [Fact]
    public void McpPage_OnMountAndOnUnmount_SubscribeAndUnsubscribeBothEvents()
    {
        var stateField = typeof(McpHttpServer).GetField("StateChanged",
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var settingsField = typeof(Settings).GetField("Changed",
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(stateField);
        Assert.NotNull(settingsField);

        var stateTarget = stateField!.IsStatic ? null : McpHttpServer.Shared;
        var stateBefore = CountListeners(stateField.GetValue(stateTarget) as Delegate);
        var settingsBefore = CountListeners(settingsField.GetValue(null) as Delegate);

        var page = new McpPage();
        var mount = typeof(Component).GetMethod("OnMount", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var unmount = typeof(Component).GetMethod("OnUnmount", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            mount.Invoke(page, null);
            Assert.Equal(stateBefore + 1, CountListeners(stateField.GetValue(stateTarget) as Delegate));
            Assert.Equal(settingsBefore + 1, CountListeners(settingsField.GetValue(null) as Delegate));
        }
        finally
        {
            unmount.Invoke(page, null);
        }

        Assert.Equal(stateBefore, CountListeners(stateField.GetValue(stateTarget) as Delegate));
        Assert.Equal(settingsBefore, CountListeners(settingsField.GetValue(null) as Delegate));
    }

    [Fact]
    public void LlcomArcApp_Lifecycle_StillStartsMcpServerIfEnabled()
    {
        var appSource = File.ReadAllText(Path.Combine(
            FindRepoRoot(), "llcom.Arc", "LlcomArcApp.cs"));
        Assert.Contains("McpHttpServer.Shared.StartIfEnabled();", appSource, StringComparison.Ordinal);
        Assert.Contains("McpHttpServer.Shared.Stop();", appSource, StringComparison.Ordinal);
    }

    private static T? Prop<T>(object obj, string name) where T : class =>
        obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj) as T;

    private static int CountListeners(Delegate? d) => d?.GetInvocationList().Length ?? 0;

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "llcom.Arc", "llcom.Arc.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
