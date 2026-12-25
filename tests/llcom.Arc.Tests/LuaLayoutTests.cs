using System.Collections;
using System.Reflection;
using System.Text;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// Lua 输入/日志与在线脚本、脚本编辑器在窄工具面板中的布局回归测试：
/// 验证 TextArea 高度/滚动约束、输入框弹性宽度与操作行换行，以及日志换行规范化。
/// </summary>
public sealed class LuaLayoutTests
{
    [Fact]
    public void LuaPage_Build_ConstrainsCommandEditorAndLogBox()
    {
        var root = Build(new LuaPage());
        var command = Assert.Single(TextBoxes(root), b => b.Watermark == L("LuaSendScript", "Lua command"));
        Assert.Contains("flex:1", StyleOf(command), StringComparison.Ordinal);
        Assert.Contains("min-width:0", StyleOf(command), StringComparison.Ordinal);
        Assert.Contains("width:100%", StyleOf(command), StringComparison.Ordinal);
        var commandRow = Assert.Single(ParentsOf(root, command), n => n is StackPanel);
        Assert.Contains("flex-wrap:wrap", StyleOf(commandRow), StringComparison.Ordinal);

        var editor = Assert.Single(TextBoxes(root), b => b.Watermark == L("ArcScript", "Lua script"));
        foreach (var token in new[] { "--aw-textarea-height:280px", "overflow:auto", "align-items:flex-start", "align-self:stretch" })
            Assert.Contains(token, StyleOf(editor), StringComparison.Ordinal);

        var logBox = Assert.Single(TextBoxes(root), b => b.IsReadOnly && StyleOf(b).Contains("height:200px", StringComparison.Ordinal));
        foreach (var token in new[] { "--aw-textarea-height:200px", "overflow:auto", "align-items:flex-start", "align-self:stretch", "padding-top:6px" })
            Assert.Contains(token, StyleOf(logBox), StringComparison.Ordinal);
    }

    [Fact]
    public void LuaPage_Build_NewNameAndActionRowsWrap()
    {
        var root = Build(new LuaPage());
        var newName = Assert.Single(TextBoxes(root), b => b.Watermark == L("LuaFileName", "File name"));
        Assert.Contains("width:140px", StyleOf(newName), StringComparison.Ordinal);
        Assert.Contains("min-width:0", StyleOf(newName), StringComparison.Ordinal);

        var wrapRows = Descendants(root).OfType<StackPanel>()
            .Where(p => StyleOf(p).Contains("flex-wrap:wrap", StringComparison.Ordinal))
            .ToList();
        Assert.True(wrapRows.Count >= 4, "command/create/actions/logActions rows should all wrap");
    }

    [Fact]
    public void LuaPage_LuaLogBox_NormalizesCrLfAndCrBeforeJoining()
    {
        var logsField = typeof(DeviceState).GetField("_luaLogs", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(logsField);
        var logs = (List<string>)logsField!.GetValue(DeviceState.Shared)!;
        var saved = logs.ToArray();
        try
        {
            logs.Clear();
            logs.Add("first\r\nline\rsecond");
            logs.Add("third\r\nline");
            var root = Build(new LuaPage());
            var logBox = Assert.Single(TextBoxes(root), b => b.IsReadOnly && StyleOf(b).Contains("height:200px", StringComparison.Ordinal));

            Assert.DoesNotContain("\r", logBox.Text, StringComparison.Ordinal);
            Assert.Contains("first\nline\nsecond\nthird\nline", logBox.Text, StringComparison.Ordinal);
        }
        finally
        {
            logs.Clear();
            logs.AddRange(saved);
        }
    }

    [Fact]
    public void OnlineScriptsPage_DetailAndDownloadControls_AreConstrainedAndWrap()
    {
        var page = new OnlineScriptsPage();
        SetField(page, "_scripts", new List<OnlineScript> { new("- Alice\n- Echo\n- desc\n- 1\n- note\n\n```lua\nprint(1)\n```") });
        var list = Build(page);
        InvokeClick(Buttons(list).First(b => TextOf(b).Contains("Echo", StringComparison.Ordinal)));

        var detail = Build(page);
        var source = Assert.Single(TextBoxes(detail), b => b.IsReadOnly && b.AcceptsReturn);
        foreach (var token in new[] { "--aw-textarea-height:260px", "overflow:auto", "align-items:flex-start" })
            Assert.Contains(token, StyleOf(source), StringComparison.Ordinal);

        InvokeClick(Buttons(detail).First(b => TextOf(b).Contains(L("OnlineScriptDownload", "Download this script"), StringComparison.Ordinal)));
        var download = Build(page);
        var downloadBox = Assert.Single(TextBoxes(download), b => b.Watermark == L("OnlineScriptDownloadSaveNotice", "Please input a file name:"));
        Assert.Contains("flex:1", StyleOf(downloadBox), StringComparison.Ordinal);
        Assert.Contains("min-width:0", StyleOf(downloadBox), StringComparison.Ordinal);
        Assert.Contains("width:100%", StyleOf(downloadBox), StringComparison.Ordinal);
        Assert.Contains(Descendants(download).OfType<StackPanel>(),
            p => StyleOf(p).Contains("flex-wrap:wrap", StringComparison.Ordinal));
    }

    [Fact]
    public void ScriptEditorPanel_Editor_ConstrainsHeightAndScrolls()
    {
        var panel = new ScriptEditorPanel("user_script_send_convert", "default");
        var root = Build(panel);
        var editor = Assert.Single(TextBoxes(root), b => b.Watermark == "-- Lua script");
        foreach (var token in new[] { "--aw-textarea-height:180px", "overflow:auto", "align-items:flex-start", "align-self:stretch" })
            Assert.Contains(token, StyleOf(editor), StringComparison.Ordinal);
    }

    private static string StyleOf(Node node) =>
        node.GetType().GetProperty("Style")?.GetValue(node)?.ToString() ?? "";

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static Node Build(object component)
    {
        var method = typeof(Component).GetMethod(
            "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(method);
        return (Node)method!.Invoke(component, null)!;
    }

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static void InvokeClick(AwA.Arc.Button button)
    {
        var onClick = button.GetType().GetProperty("OnClick")?.GetValue(button) as Delegate;
        Assert.NotNull(onClick);
        onClick!.DynamicInvoke(onClick.Method.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray());
    }

    private static IEnumerable<AwA.Arc.Button> Buttons(Node root) => Descendants(root).OfType<AwA.Arc.Button>();

    private static IEnumerable<TextBox> TextBoxes(Node root) => Descendants(root).OfType<TextBox>();

    private static IEnumerable<Node> ParentsOf(Node root, Node target)
    {
        var children = root.GetType().GetProperty("Children")?.GetValue(root) as IEnumerable;
        if (children is null) yield break;
        foreach (var child in children)
        {
            if (child is not Node node) continue;
            if (ReferenceEquals(node, target)) yield return root;
            foreach (var parent in ParentsOf(node, target)) yield return parent;
        }
    }

    private static IEnumerable<Node> Descendants(Node node)
    {
        yield return node;
        var children = node.GetType().GetProperty("Children")?.GetValue(node) as IEnumerable;
        if (children is null) yield break;
        foreach (var child in children)
            if (child is Node childNode)
                foreach (var descendant in Descendants(childNode))
                    yield return descendant;
    }

    private static string TextOf(Node root)
    {
        var sb = new StringBuilder();
        foreach (var node in Descendants(root))
        {
            var type = node.GetType();
            var text = type.GetProperty("Text")?.GetValue(node) as string
                       ?? type.GetProperty("Content")?.GetValue(node) as string;
            if (!string.IsNullOrEmpty(text)) sb.Append(text);
        }
        return sb.ToString();
    }
}
