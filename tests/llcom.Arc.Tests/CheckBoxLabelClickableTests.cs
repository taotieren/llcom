using System.Collections;
using System.Reflection;
using System.Text;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>该集合独占运行：本组用例会写全局配置（hexSend/extraEnter/timeout/luaTestHex 等）。</summary>
[CollectionDefinition("CheckBoxLabelUi", DisableParallelization = true)]
public sealed class CheckBoxLabelUiCollection { }

/// <summary>
/// 复选框标签可点击回归。
/// <para>
/// AwAUI 的 CheckBox.Children 会被渲染成 label part（fluent.css 的 `&gt; [part="label"]` 规则），
/// 指示器与文字同属按钮点击区域：标签放进 Children 后点文字即可切换；
/// 标签留在 CheckBox 外面时只有小方块可点、点文字没有任何反应，也不匹配 aw-checkbox 的 label 样式。
/// </para>
/// <para>
/// 本组用例断言：标签已移入 CheckBox.Children，且 IsCheckedChanged 回调与配置持久化语义保持不变。
/// </para>
/// </summary>
[Collection("CheckBoxLabelUi")]
public sealed class CheckBoxLabelClickableTests : IDisposable
{
    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private readonly bool _hexSend = Global.setting.hexSend;
    private readonly bool _extraEnter = Global.setting.extraEnter;
    private readonly bool _autoReconnect = Global.setting.autoReconnect;
    private readonly bool _luaTestHex = Global.setting.luaTestHex;
    private readonly bool _luaTestHexRev = Global.setting.luaTestHexRev;
    private readonly int _timeout = Global.setting.timeout;

    public void Dispose()
    {
        Global.setting.hexSend = _hexSend;
        Global.setting.extraEnter = _extraEnter;
        Global.setting.autoReconnect = _autoReconnect;
        Global.setting.luaTestHex = _luaTestHex;
        Global.setting.luaTestHexRev = _luaTestHexRev;
        Global.setting.timeout = _timeout;
        Global.setting.Save();
    }

    [Theory]
    [InlineData("RTS", "RTS")]
    [InlineData("DTR", "DTR")]
    [InlineData("ArcContinuous", "Continuous")]
    [InlineData("ArcHexSend", "Hex send")]
    [InlineData("ArcExtraEnter", "+CRLF")]
    [InlineData("ArcEnableSymbol", "Show symbols")]
    [InlineData("ArcDisableLog", "Disable log")]
    [InlineData("ArcTerminal", "Terminal")]
    public void DataPage_QuickToggles_PutLabelInsideCheckBoxChildren(string key, string fallback)
    {
        // RTS/DTR 是固定字面量，其余走本地化文案。
        var label = key is "RTS" or "DTR" ? key : L(key, fallback);
        var root = Build(new DataPage());

        var box = Assert.Single(CheckBoxes(root), b => LabelText(b) == label);
        Assert.NotNull(box.Children);
        Assert.NotEmpty(box.Children!);
        Assert.Equal(label, LabelText(box));
        // 文字必须落在 CheckBox 内部：外面不得残留同名文本节点，否则点文字不会切换。
        Assert.Equal(0, CountTextOutsideCheckBoxes(root, label));
    }

    [Fact]
    public void SendPage_HexAndCrlfCheckBoxes_PutLabelInsideCheckBoxChildren()
    {
        var hexLabel = L("ArcHex", "HEX");
        var crlfLabel = L("ArcShortCrlf", "+CR");
        var root = Build(new SendPage());

        var boxes = CheckBoxes(root).ToArray();
        Assert.Equal(2, boxes.Length);

        var hex = Assert.Single(boxes, b => LabelText(b) == hexLabel);
        var crlf = Assert.Single(boxes, b => LabelText(b) == crlfLabel);
        Assert.NotNull(hex.Children);
        Assert.NotEmpty(hex.Children!);
        Assert.NotNull(crlf.Children);
        Assert.NotEmpty(crlf.Children!);

        Assert.Equal(0, CountTextOutsideCheckBoxes(root, hexLabel));
        Assert.Equal(0, CountTextOutsideCheckBoxes(root, crlfLabel));
    }

    [Fact]
    public void SettingsPage_CheckBoxes_PutLabelInsideCheckBoxChildren()
    {
        var root = Build(new SettingsPage());
        var boxes = CheckBoxes(root).ToArray();

        // 设置页共 10 个复选框（MCP 服务端开关已迁至独立 MCP 工具页；脚本面板是子组件，其内容在组件自身 Build 时才展开）。
        Assert.Equal(10, boxes.Length);
        foreach (var box in boxes)
        {
            Assert.NotNull(box.Children);
            Assert.NotEmpty(box.Children!);
            Assert.False(string.IsNullOrEmpty(LabelText(box)));
        }

        (string Key, string Fallback)[] expected =
        {
            ("ArcAutoReconnect", "Auto reconnect"),
            ("ArcHexSend", "Hex send"),
            ("ArcExtraEnter", "+CRLF"),
            ("ArcShowSend", "Show sent data"),
            ("ArcShowSendRaw", "Show raw send"),
            ("ArcBitDelay", "Split by timeout"),
            ("ArcTerminal", "Terminal mode"),
            ("ArcEnableSymbol", "Show symbols"),
            ("ArcDisableLog", "Disable log"),
            ("ArcTopmost", "Always on top"),
        };
        foreach (var (key, fallback) in expected)
        {
            var label = L(key, fallback);
            Assert.Single(boxes, b => LabelText(b) == label);
            Assert.Equal(0, CountTextOutsideCheckBoxes(root, label));
        }
    }

    [Theory]
    [InlineData("user_script_send_convert")]
    [InlineData("user_script_recv_convert")]
    public void ScriptEditorPanel_TestHexCheckBox_PutsLabelInsideCheckBoxChildren(string kind)
    {
        var label = L("ArcHex", "HEX");
        var panel = new ScriptEditorPanel(kind, kind == "user_script_send_convert"
            ? Global.setting.sendScript
            : Global.setting.recvScript);
        var root = Build(panel);

        var box = Assert.Single(CheckBoxes(root));
        Assert.NotNull(box.Children);
        Assert.NotEmpty(box.Children!);
        Assert.Equal(label, LabelText(box));
        Assert.Equal(0, CountTextOutsideCheckBoxes(root, label));
    }

    /// <summary>
    /// 统一守卫：本轮迁移的页面上不允许再出现"没有标签的复选框"或"标签留在外面"的写法。
    /// </summary>
    [Fact]
    public void MigratedPages_EveryCheckBox_HasLabelInsideChildren()
    {
        Component[] pages =
        {
            new DataPage(),
            new SendPage(),
            new SettingsPage(),
            new StatusBar(),
            new ScriptEditorPanel("user_script_send_convert", Global.setting.sendScript),
            new ScriptEditorPanel("user_script_recv_convert", Global.setting.recvScript),
        };

        var total = 0;
        foreach (var page in pages)
        {
            var root = Build(page);
            foreach (var box in CheckBoxes(root))
            {
                total++;
                Assert.NotNull(box.Children);
                Assert.NotEmpty(box.Children!);
                Assert.False(string.IsNullOrEmpty(LabelText(box)));
            }
        }

        // DataPage 8 个 + SendPage 2 个 + SettingsPage 10 个 + 脚本面板 1 个 + 1 个。
        Assert.Equal(22, total);
    }

    [Fact]
    public void DataPage_QuickToggleCallback_StillPersistsSetting()
    {
        var root = Build(new DataPage());
        var box = CheckBoxes(root).Single(b => LabelText(b) == L("ArcHexSend", "Hex send"));

        SetChecked(box, !_hexSend);

        Assert.Equal(!_hexSend, Global.setting.hexSend);
    }

    [Fact]
    public void SendPage_CheckBoxCallbacks_StillPersistSettings()
    {
        var root = Build(new SendPage());
        var boxes = CheckBoxes(root).ToArray();
        var hex = boxes.Single(b => LabelText(b) == L("ArcHex", "HEX"));
        var crlf = boxes.Single(b => LabelText(b) == L("ArcShortCrlf", "+CR"));

        SetChecked(hex, !_hexSend);
        SetChecked(crlf, !_extraEnter);

        Assert.Equal(!_hexSend, Global.setting.hexSend);
        Assert.Equal(!_extraEnter, Global.setting.extraEnter);
    }

    [Fact]
    public void SettingsPage_CheckBoxCallback_StillPersistsSetting()
    {
        var root = Build(new SettingsPage());
        var box = CheckBoxes(root).Single(b => LabelText(b) == L("ArcAutoReconnect", "Auto reconnect"));

        SetChecked(box, !_autoReconnect);

        Assert.Equal(!_autoReconnect, Global.setting.autoReconnect);
    }

    [Fact]
    public void ScriptEditorPanel_TestHexCallback_StillPersistsSetting()
    {
        var panel = new ScriptEditorPanel("user_script_send_convert", Global.setting.sendScript);
        var root = Build(panel);
        var box = Assert.Single(CheckBoxes(root));

        SetChecked(box, !_luaTestHex);

        Assert.Equal(!_luaTestHex, Global.setting.luaTestHex);
    }

    /// <summary>
    /// 其它控件的基础样式前置条件：复选框指示器尺寸、输入框与下拉框的几何只存在于 fluent.css，
    /// 由 Program.cs 里的 UseFluentTheme() 显式启用（Arc 主题只接管 token）。
    /// 基础样式缺失时这些控件会退化成看不见也点不动的裸元素。
    /// </summary>
    [Fact]
    public void FluentBaseStyles_ProvideGeometryForCheckBoxTextBoxAndComboBox()
    {
        var css = FluentStyleSheetText();
        Assert.Contains(".aw-checkbox", css);
        Assert.Contains(".aw-textbox", css);
        Assert.Contains(".aw-combobox", css);
        Assert.Contains("> [part=\"label\"]", css);
        Assert.Contains("> [part=\"indicator\"]", css);
    }

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static Node Build(object component)
    {
        Assert.NotNull(BuildMethod);
        return (Node)BuildMethod.Invoke(component, null)!;
    }

    private static void SetChecked(CheckBox box, bool value)
    {
        var changed = typeof(CheckBox).GetProperty("IsCheckedChanged")?.GetValue(box) as Delegate;
        Assert.NotNull(changed);
        changed!.DynamicInvoke(new object?[] { value });
    }

    private static IEnumerable<CheckBox> CheckBoxes(Node root) => Walk(root).OfType<CheckBox>();

    /// <summary>复选框 Children 里的标签文本（AwAUI 渲染为 label part）。</summary>
    private static string LabelText(CheckBox box) => TextOf(box);

    private static string TextOf(Node node)
    {
        var builder = new StringBuilder();
        AppendText(node, builder);
        return builder.ToString();

        static void AppendText(Node node, StringBuilder builder)
        {
            foreach (var child in ChildrenOf(node))
            {
                if (child is TextNode text) builder.Append(text.Text);
                else AppendText(child, builder);
            }
        }
    }

    /// <summary>统计"不在任何 CheckBox 内部"的同名文本节点：迁移后应为 0。</summary>
    private static int CountTextOutsideCheckBoxes(Node root, string label)
    {
        var count = 0;
        Count(root, false);
        return count;

        void Count(Node node, bool insideCheckBox)
        {
            var inside = insideCheckBox || node is CheckBox;
            if (!inside && node is TextNode text && text.Text == label) count++;
            foreach (var child in ChildrenOf(node)) Count(child, inside);
        }
    }

    private static IReadOnlyList<Node> ChildrenOf(Node node)
    {
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable children)
            return Array.Empty<Node>();
        var list = new List<Node>();
        foreach (var child in children)
            if (child is Node childNode) list.Add(childNode);
        return list;
    }

    private static IEnumerable<Node> Walk(Node node)
    {
        yield return node;
        foreach (var child in ChildrenOf(node))
            foreach (var descendant in Walk(child))
                yield return descendant;
    }

    /// <summary>
    /// 反射读取 Fluent 基础样式表文本（避免在测试工程里直接引用主题程序集）。
    /// </summary>
    private static string FluentStyleSheetText()
    {
        var theme = Type.GetType("AwAUI.Themes.Fluent.FluentTheme, AwAUI.Themes.Fluent");
        Assert.NotNull(theme);
        var sheet = theme!.GetProperty("StyleSheet", BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
        Assert.NotNull(sheet);
        var text = sheet!.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public)?.GetValue(sheet) as string;
        Assert.NotNull(text);
        return text!;
    }
}
