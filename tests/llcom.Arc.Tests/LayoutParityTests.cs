using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 其余窗口输入/显示内容错位回归：多行 TextBox 固定高度与 --aw-textarea-height 同步覆写、
/// 操作行 flex-wrap、标签与下拉分组、长 topic 换行，以及串口显示/保存文本换行与 TAB 规范化。
/// AwAUI Fluent 主题 .aw-textbox[data-multiline="true"] > [part="input"] 的
/// min-height: var(--aw-textarea-height)（默认 80px/紧凑 64px）不会被自动裁切，
/// 因此外壳必须给出一致高度、overflow:auto 与 align-items:flex-start。
/// </summary>
public sealed class LayoutParityTests : IDisposable
{
    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static readonly MethodInfo BuildSaveTextMethod = typeof(DataPage).GetMethod(
        "BuildSaveText", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static readonly MethodInfo NormalizeResultMethod = typeof(SendPage).GetMethod(
        "NormalizeResult", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;

    private readonly int _timeout = Global.setting.timeout;
    private readonly bool _enableSymbol = Global.setting.EnableSymbol;
    private readonly int _encoding = Global.setting.encoding;
    private readonly bool _disableLog = Global.setting.DisableLog;

    public LayoutParityTests()
    {
        Global.setting.timeout = 50;
        Global.setting.EnableSymbol = false;
        Global.setting.encoding = 65001;
        Global.setting.DisableLog = false;
        QuickSendReceiveScriptService.Restore();
        DeviceState.Shared.Clear();
    }

    public void Dispose()
    {
        Global.setting.timeout = _timeout;
        Global.setting.EnableSymbol = _enableSymbol;
        Global.setting.encoding = _encoding;
        Global.setting.DisableLog = _disableLog;
        var channel = MqttChannel.Shared;
        typeof(MqttChannel).GetMethod("ClearSubscriptions", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.Invoke(channel, null);
        DeviceState.Shared.Clear();
    }

    private static Node Build(Component page) => (Node)BuildMethod.Invoke(page, null)!;

    private static string StyleOf(object obj) =>
        obj.GetType().GetProperty("Style", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj)?.ToString() ?? "";

    private static string? StringProp(object obj, string name) =>
        obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj) as string;

    private static bool BoolProp(object obj, string name) =>
        obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj) is true;

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static IEnumerable<Node> Walk(Node node)
    {
        yield return node;
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable children)
            yield break;
        foreach (var child in children)
        {
            if (child is Node childNode)
            {
                foreach (var descendant in Walk(childNode))
                    yield return descendant;
            }
            else if (child is IEnumerable nested && child is not string)
            {
                foreach (var item in nested)
                {
                    if (item is Node nestedNode)
                        foreach (var descendant in Walk(nestedNode))
                            yield return descendant;
                }
            }
        }
    }

    private static Node[] Children(Node node) =>
        node.GetType().GetProperty("Children")?.GetValue(node) is IEnumerable list
            ? list.Cast<object>().OfType<Node>().ToArray()
            : Array.Empty<Node>();

    private static string TextOf(Node node) =>
        string.Concat(Walk(node).OfType<TextNode>().Select(n =>
            n.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(n) as string ?? ""));

    private static TextBox FindMultiLineTextBox(Node root, string? watermark = null)
    {
        var candidates = Walk(root).OfType<TextBox>()
            .Where(b => BoolProp(b, "AcceptsReturn"))
            .Where(b => watermark is null || StringProp(b, "Watermark") == watermark)
            .ToArray();
        return Assert.Single(candidates);
    }

    /// <summary>确认多行 TextBox 外壳高度与 Fluent --aw-textarea-height 一致并可滚动、顶部对齐。</summary>
    private static void AssertBoundedMultiLine(TextBox box, string expectedHeight, string message)
    {
        var style = StyleOf(box);
        var shellHeight = Regex.Match(style, @"(?:^|;)\s*height:\s*([^;]+)").Groups[1].Value.Trim();
        var textareaHeight = Regex.Match(style, @"(?:^|;)\s*--aw-textarea-height:\s*([^;]+)").Groups[1].Value.Trim();
        Assert.Equal(expectedHeight, shellHeight);
        Assert.Equal(shellHeight, textareaHeight);
        Assert.Contains("overflow:auto", style);
        Assert.Contains("align-items:flex-start", style);
        Assert.Contains("align-self:stretch", style);
    }

    [Fact]
    public void EncodingFixPage_MultiLineBoxesBounded_AndEncodingPairUsesTwoLabeledColumns()
    {
        var root = Build(new EncodingFixPage());

        var input = FindMultiLineTextBox(root, L("ArcInput", "Input"));
        var output = FindMultiLineTextBox(root, L("ArcOutput", "Output"));
        AssertBoundedMultiLine(input, "76px", "EncodingFix input");
        AssertBoundedMultiLine(output, "76px", "EncodingFix manualOutput");

        var pairRow = Walk(root).OfType<StackPanel>().First(p =>
            StyleOf(p).Contains("flex-wrap:wrap", StringComparison.Ordinal)
            && Children(p).Length == 2
            && Children(p).All(c => c is StackPanel));

        var columns = Children(pairRow);
        Assert.All(columns, c => Assert.Contains("flex:1; min-width:0;", StyleOf(c)));
        foreach (var column in columns)
        {
            var children = Children(column);
            Assert.Equal(2, children.Length);
            Assert.IsType<Span>(children[0]);
            Assert.IsType<ComboBox>(children[1]);
            Assert.Contains("flex:1; min-width:0;", StyleOf(children[1]));
        }
    }

    [Fact]
    public void MqttPage_ActionAndTopicRowsWrap_AndSubscriptionTopicBreaksWords()
    {
        var add = typeof(MqttChannel).GetMethod("AddSubscription", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(add);
        add!.Invoke(MqttChannel.Shared, new object[] { "llcom/very/long/topic/name/that/must/not/push/button", 1 });

        var root = Build(new MqttPage());

        var actions = Walk(root).OfType<StackPanel>().First(p =>
            StyleOf(p).Contains("flex-wrap:wrap", StringComparison.Ordinal)
            && Walk(p).OfType<AwA.Arc.Button>().Count() == 4);
        Assert.Contains("flex-wrap:wrap", StyleOf(actions));

        var topicRows = Walk(root).OfType<StackPanel>()
            .Where(p => StyleOf(p).Contains("flex-wrap:wrap; align-items:center;", StringComparison.Ordinal)
                        && Children(p).OfType<ComboBox>().Any()
                        && Children(p).OfType<TextBox>().Any())
            .ToArray();
        Assert.Equal(2, topicRows.Length);
        foreach (var row in topicRows)
            Assert.Contains("flex:1; min-width:0;", StyleOf(Children(row).OfType<TextBox>().Single()));

        var subscriptionRow = Walk(root).OfType<StackPanel>().First(p =>
            Children(p).OfType<Span>().Any(s => TextOf(s).Contains("llcom/very/long/topic", StringComparison.Ordinal)));
        Assert.Contains("flex-wrap:wrap", StyleOf(subscriptionRow));
        var topicSpan = Walk(subscriptionRow).OfType<Span>()
            .First(s => TextOf(s).Contains("llcom/very/long/topic", StringComparison.Ordinal));
        Assert.Contains("word-break:break-word", StyleOf(topicSpan));
    }

    [Fact]
    public void ConvertPage_InputAndOutputAreBoundedMultiLineBoxes()
    {
        var root = Build(new ConvertPage());
        var input = FindMultiLineTextBox(root, L("ArcInput", "Input"));
        var output = FindMultiLineTextBox(root, L("ArcOutput", "Output"));
        AssertBoundedMultiLine(input, "76px", "ConvertPage input");
        AssertBoundedMultiLine(output, "76px", "ConvertPage output");
    }

    [Fact]
    public void NetLabNetworkUsbMcp_MultiLineBoxesAreBounded_AndActionRowsWrap()
    {
        var netLab = Build(new NetLabPage());
        AssertBoundedMultiLine(FindMultiLineTextBox(netLab, L("ArcPayload", "Payload")), "90px", "NetLab payload");
        Assert.Contains(Walk(netLab).OfType<StackPanel>(), p =>
            StyleOf(p).Contains("flex-wrap:wrap", StringComparison.Ordinal)
            && Walk(p).OfType<TextBox>().Count(b => BoolProp(b, "IsReadOnly")) == 2);

        var network = Build(new NetworkPage());
        AssertBoundedMultiLine(FindMultiLineTextBox(network, L("ArcPayload", "Payload")), "90px", "Network payload");
        var reconnectRow = Walk(network).OfType<StackPanel>().First(p =>
            StyleOf(p).Contains("flex-wrap:wrap", StringComparison.Ordinal)
            && Children(p).OfType<TextBox>().Any());
        var interval = Children(reconnectRow).OfType<TextBox>().Single();
        var intervalStyle = StyleOf(interval);
        Assert.Contains("width:80px", intervalStyle);
        Assert.Contains("flex:0 0 80px", intervalStyle);
        Assert.Contains("min-width:0", intervalStyle);

        var usb = Build(new UsbPage());
        AssertBoundedMultiLine(FindMultiLineTextBox(usb, L("ArcPayload", "USB payload")), "90px", "Usb payload");
        Assert.Contains(Walk(usb).OfType<StackPanel>(), p =>
            StyleOf(p).Contains("flex-wrap:wrap", StringComparison.Ordinal)
            && Walk(p).OfType<AwA.Arc.Button>().Count() == 4);

        var mcp = Build(new McpPage());
        AssertBoundedMultiLine(FindMultiLineTextBox(mcp, L("ArcMcpClientResult", "Result")), "120px", "Mcp result");
    }

    [Fact]
    public void DataPage_ContinuousDisplayOverridesTextareaHeightAndAlignsTop()
    {
        Global.setting.timeout = -1;
        var root = Build(new DataPage());
        var display = Walk(root).OfType<TextBox>()
            .First(b => StyleOf(b).Contains("font-family:monospace", StringComparison.Ordinal));
        var style = StyleOf(display);
        Assert.Contains("--aw-textarea-height:0;", style);
        Assert.Contains("align-items:flex-start", style);
        Assert.Contains("overflow:auto", style);
        Assert.Contains("font-family:monospace", style);
    }

    [Theory]
    [InlineData("A\r\nB\tC\rD", "A\nB    C\rD")]
    [InlineData("41 0D 0A 09", "41 0D 0A 09")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void TrafficTextBuilder_NormalizeDisplayText_HandlesCrlfAndTabOnly(string? input, string expected)
    {
        Assert.Equal(expected, TrafficTextBuilder.NormalizeDisplayText(input));
    }

    [Fact]
    public void SerialCrLfAndTab_AreNormalizedConsistentlyAcrossDisplayAndSave()
    {
        var bytes = Encoding.UTF8.GetBytes("A\r\nB\tC");
        Logger.ShowRawData("RAW", bytes, false);
        var entries = DeviceState.Shared.Traffic.ToArray();
        Assert.NotEmpty(entries);

        // 连续模式：显示文本与保存文本同源，CRLF -> LF、TAB -> 4 空格。
        Global.setting.timeout = -1;
        var continuousDisplay = Build(new DataPage());
        var displayText = Walk(continuousDisplay).OfType<TextBox>()
            .First(b => StyleOf(b).Contains("font-family:monospace", StringComparison.Ordinal)).Text;
        var continuousSave = (string)BuildSaveTextMethod.Invoke(null, new object[] { entries, 0, false })!;
        Assert.Equal("A\nB    C", displayText);
        Assert.Equal(displayText, continuousSave);
        Assert.DoesNotContain("\r", continuousSave, StringComparison.Ordinal);
        Assert.DoesNotContain("\t", continuousSave, StringComparison.Ordinal);

        // 分包模式：Build/BuildSaveText 的可读文本也必须规范化，HEX 行保持不变。
        var packet = TrafficTextBuilder.Build(entries, 0, false, false, "empty");
        Assert.Contains("A\nB    C", packet);
        Assert.Contains("HEX: 41 0D 0A 42 09 43", packet);
        Assert.DoesNotContain("\r\n", packet, StringComparison.Ordinal);
        Assert.DoesNotContain("\t", packet, StringComparison.Ordinal);

        Global.setting.timeout = 50;
        var packetSave = (string)BuildSaveTextMethod.Invoke(null, new object[] { entries, 0, false })!;
        Assert.Contains("A\nB    C", packetSave);
        Assert.DoesNotContain("\r\n", packetSave, StringComparison.Ordinal);
        Assert.DoesNotContain("\t", packetSave, StringComparison.Ordinal);
        Assert.Equal("410D0A420943", TrafficTextBuilder.Build(entries, 2, false, true, "empty"));
    }

    [Fact]
    public void SendPage_StatusRowWraps_AndResultTextIsNormalizedAndTruncated()
    {
        Assert.NotNull(NormalizeResultMethod);
        var normalized = (string)NormalizeResultMethod!.Invoke(null, new object[] { "line1\r\nline2\rline3\tcol" })!;
        Assert.Equal("line1\nline2\nline3    col", normalized);

        var tooLong = new string('x', 400);
        var truncated = (string)NormalizeResultMethod.Invoke(null, new object[] { tooLong })!;
        Assert.EndsWith("...", truncated, StringComparison.Ordinal);
        Assert.True(truncated.Length < tooLong.Length);

        var page = new SendPage();
        var resultField = typeof(SendPage).GetField("_result", BindingFlags.Instance | BindingFlags.NonPublic)!;
        resultField.SetValue(page, $"{L("ErrorSendFail", "Serial port data send failed! Please check connection!")}\r\n{tooLong}");
        var root = Build(page);

        var status = Walk(root).OfType<StackPanel>().First(p => StyleOf(p).Contains("flex-wrap:wrap", StringComparison.Ordinal));
        Assert.Contains("flex-wrap:wrap", StyleOf(status));
        var resultSpan = Walk(status).OfType<Span>()
            .First(s => StyleOf(s).Contains("color:var(--arc-text-secondary)", StringComparison.Ordinal));
        Assert.Contains("word-break:break-word", StyleOf(resultSpan));
        var resultText = TextOf(resultSpan);
        Assert.Contains("\n", resultText, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", resultText, StringComparison.Ordinal);
        Assert.True(resultText.Length <= 305);
        Assert.Contains(Walk(status).OfType<Span>(), s => StyleOf(s).Contains("color:var(--arc-text-muted)", StringComparison.Ordinal));
    }
}
