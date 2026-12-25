using System.Reflection;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 发送/接收转换脚本编辑器的自动保存语义：切换脚本与卸载组件时不丢编辑内容。
/// 测试不依赖 UI 窗口，直接验证 ScriptFileStore 与 ScriptEditorPanel 的回调逻辑。
/// </summary>
public sealed class ScriptEditorSaveTests : IDisposable
{
    private const string SendKind = "user_script_send_convert";
    private const string RecvKind = "user_script_recv_convert";

    private readonly List<string> _tempScripts = new();
    private readonly string _savedSendScript = Global.setting.sendScript;
    private readonly string _savedRecvScript = Global.setting.recvScript;

    public void Dispose()
    {
        Global.setting.sendScript = _savedSendScript;
        Global.setting.recvScript = _savedRecvScript;
        Global.setting.Save();
        foreach (var path in _tempScripts)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
        Llcom.Arc.LuaEnv.LuaLoader.ClearRun();
    }

    private string CreateScript(string kind, string content)
    {
        var name = $"test-save-{Guid.NewGuid():N}";
        _tempScripts.Add(ScriptFileStore.GetPath(kind, name));
        ScriptFileStore.Write(kind, name, content);
        return name;
    }

    /// <summary>
    /// 纯 ScriptFileStore 逻辑：切换脚本前按“文本是否变化”保存旧脚本，再读取新脚本。
    /// </summary>
    [Theory]
    [InlineData(SendKind)]
    [InlineData(RecvKind)]
    public void ScriptFileStore_SwitchWithDirtyCheck_SavesPreviousAndLoadsNext(string kind)
    {
        var first = CreateScript(kind, "-- first\r\n");
        var second = CreateScript(kind, "-- second\r\n");

        var savedText = ScriptFileStore.Read(kind, first);
        var currentText = "-- first edited\r\n";
        if (!string.Equals(savedText, currentText, StringComparison.Ordinal))
        {
            ScriptFileStore.Write(kind, first, currentText);
            savedText = currentText;
        }

        var nextText = ScriptFileStore.Read(kind, second);
        Assert.Equal("-- first edited\r\n", File.ReadAllText(ScriptFileStore.GetPath(kind, first)));
        Assert.Equal("-- second\r\n", nextText);
        Assert.Equal(savedText, currentText);
    }

    /// <summary>
    /// 下拉框切换脚本前，旧脚本未保存的编辑必须写盘；之后卸载时保存新脚本的编辑。
    /// </summary>
    [Theory]
    [InlineData(SendKind)]
    [InlineData(RecvKind)]
    public void ScriptEditorPanel_ComboBoxSwitchAndUnmount_SaveUnsavedEdits(string kind)
    {
        var first = CreateScript(kind, "-- first\r\n");
        var second = CreateScript(kind, "-- second\r\n");

        var panel = new ScriptEditorPanel(kind, first);
        var root = Build(panel);
        var editor = FindEditor(root);
        var combo = Assert.Single(Descendants(root).OfType<ComboBox>());
        var scripts = (IEnumerable<string>)combo.ItemsSource!;
        var secondIndex = scripts.ToList().IndexOf(second);
        Assert.True(secondIndex >= 0);

        SetText(editor, "-- first edited\r\n");
        InvokeHandler(combo.SelectedIndexChanged, secondIndex);

        Assert.Equal("-- first edited\r\n", File.ReadAllText(ScriptFileStore.GetPath(kind, first)));
        Assert.Equal(second, GetField<string>(panel, "_script"));
        Assert.Equal("-- second\r\n", GetField<string>(panel, "_text"));

        SetField(panel, "_text", "-- second edited\r\n");
        InvokeOnUnmount(panel);

        Assert.Equal("-- second edited\r\n", File.ReadAllText(ScriptFileStore.GetPath(kind, second)));
    }

    /// <summary>
    /// 切到其他工具页签或关闭程序触发 OnUnmount 时，当前未保存内容自动写盘。
    /// </summary>
    [Theory]
    [InlineData(SendKind)]
    [InlineData(RecvKind)]
    public void ScriptEditorPanel_OnUnmount_SavesCurrentEdits(string kind)
    {
        var name = CreateScript(kind, "-- original\r\n");
        var panel = new ScriptEditorPanel(kind, name);
        var editor = FindEditor(Build(panel));

        SetText(editor, "-- unsaved on unmount\r\n");
        InvokeOnUnmount(panel);

        Assert.Equal("-- unsaved on unmount\r\n", File.ReadAllText(ScriptFileStore.GetPath(kind, name)));
    }

    private static Node Build(object component)
    {
        var method = typeof(Component).GetMethod(
            "Build",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(method);
        return (Node)method!.Invoke(component, null)!;
    }

    private static void InvokeOnUnmount(object component)
    {
        var method = typeof(Component).GetMethod(
            "OnUnmount",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(method);
        method!.Invoke(component, null);
    }

    private static TextBox FindEditor(Node root) =>
        Descendants(root).OfType<TextBox>().First(b => b.Watermark == "-- Lua script");

    private static IEnumerable<Node> Descendants(Node node)
    {
        yield return node;
        var children = node.GetType().GetProperty("Children")?.GetValue(node) as System.Collections.IEnumerable;
        if (children is null) yield break;
        foreach (var child in children)
            if (child is Node childNode)
                foreach (var descendant in Descendants(childNode))
                    yield return descendant;
    }

    private static void SetText(TextBox box, string text)
    {
        var handler = typeof(TextBox).GetProperty("TextChanged")?.GetValue(box) as Delegate;
        Assert.NotNull(handler);
        handler!.DynamicInvoke(text);
    }

    private static void InvokeHandler(object? handler, params object?[] args)
    {
        Assert.NotNull(handler);
        var invoke = handler!.GetType().GetMethod("Invoke");
        Assert.NotNull(invoke);
        invoke!.Invoke(handler, args);
    }

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
}
