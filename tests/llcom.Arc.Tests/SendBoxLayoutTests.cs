using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;
using ArcButton = AwA.Arc.Button;

namespace Llcom.Arc.Tests;

/// <summary>
/// 发送区布局回归：对齐旧 WPF UI MainWindow.xaml:103-123 的 toSendDataTextBox，
/// 输入框独占全宽一行、顶部对齐；打开/关闭串口、更多设置、清日志、HEX、+CR、发送按钮留在独立的
/// flex-wrap 操作行，工作区宽度变化时不再与输入框互相挤压错位。
/// </summary>
[Collection("LeftWorkspaceUi")]
public sealed class SendBoxLayoutTests : IDisposable
{
    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private readonly string _savedDataToSend = Global.setting.dataToSend;
    private readonly bool _savedHexSend = Global.setting.hexSend;
    private readonly bool _savedExtraEnter = Global.setting.extraEnter;
    private readonly string _savedCulture = LanguageService.Instance.Culture;

    public void Dispose()
    {
        Global.setting.dataToSend = _savedDataToSend;
        Global.setting.hexSend = _savedHexSend;
        Global.setting.extraEnter = _savedExtraEnter;
        Global.setting.Save();
        if (!string.Equals(LanguageService.Instance.Culture, _savedCulture, StringComparison.Ordinal))
            LanguageService.Instance.Load(_savedCulture);
        SerialConnectionService.Shared.PendingSends.ClearPending();
        DeviceState.Shared.Clear();
    }

    private static Node Build(Component page) => (Node)BuildMethod.Invoke(page, null)!;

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
                    {
                        foreach (var descendant in Walk(nestedNode))
                            yield return descendant;
                    }
                }
            }
        }
    }

    private static string StyleOf(object obj) =>
        obj.GetType().GetProperty("Style", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj)?.ToString() ?? "";

    private static T? Prop<T>(object obj, string name) where T : class =>
        obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj) as T;

    private static string TextOf(Node node) =>
        string.Concat(Walk(node).OfType<TextNode>().Select(n =>
            n.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(n) as string ?? ""));

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static void Call(Component page, string method)
    {
        var m = page.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(m);
        m!.Invoke(page, null);
    }

    private static T? Field<T>(object instance, string name)
    {
        var field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return (T?)field!.GetValue(instance);
    }

    private static void SetField(object instance, string name, object? value)
    {
        var field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field!.SetValue(instance, value);
    }

    private static void Click(ArcButton button)
    {
        var onClick = Prop<Delegate>(button, "OnClick");
        Assert.NotNull(onClick);
        var args = onClick!.Method.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray();
        onClick.DynamicInvoke(args);
    }

    private static void SetText(TextBox box, string text)
    {
        var changed = Prop<Action<string>>(box, "TextChanged");
        Assert.NotNull(changed);
        changed!(text);
    }

    private static void SetChecked(CheckBox box, bool value)
    {
        var changed = Prop<Delegate>(box, "IsCheckedChanged");
        Assert.NotNull(changed);
        changed!.DynamicInvoke(new object?[] { value });
    }

    private static ArcButton FindButton(Node root, string label) =>
        Walk(root).OfType<ArcButton>().FirstOrDefault(b => TextOf(b) == label)
        ?? throw new InvalidOperationException($"Button '{label}' not found");

    private static (Div Panel, Div InputRow, Div ActionsRow) LayoutRows(Node root)
    {
        Assert.Contains("flex-shrink:0", StyleOf(root));
        var panel = Assert.Single(Walk(root).OfType<Div>(), d =>
            StyleOf(d).Contains("border:1px solid var(--arc-border)", StringComparison.Ordinal)
            && StyleOf(d).Contains("flex-wrap:wrap", StringComparison.Ordinal));
        Assert.Contains("flex-direction:column", StyleOf(panel));

        var children = panel.Children!.Cast<Node>().ToArray();
        Assert.Equal(2, children.Length);
        var inputRow = Assert.IsType<Div>(children[0]);
        var actionsRow = Assert.IsType<Div>(children[1]);
        return (panel, inputRow, actionsRow);
    }

    [Fact]
    public void SendPage_InputIsOwnFullWidthTopAlignedRow_SeparateFromWrappedButtons()
    {
        var root = Build(new SendPage());
        var (_, inputRow, actionsRow) = LayoutRows(root);

        var input = Assert.Single(Walk(root).OfType<TextBox>());
        Assert.Same(input, Assert.Single(Walk(inputRow).OfType<TextBox>()));
        Assert.Empty(Walk(inputRow).OfType<ArcButton>());
        Assert.Empty(Walk(inputRow).OfType<CheckBox>());

        Assert.Empty(Walk(actionsRow).OfType<TextBox>());
        Assert.Equal(4, Walk(actionsRow).OfType<ArcButton>().Count());
        Assert.Equal(2, Walk(actionsRow).OfType<CheckBox>().Count());

        var inputStyle = StyleOf(input);
        foreach (var token in new[]
                 {
                     "flex:1", "min-width:0", "width:100%", "height:50px",
                     "font-family:monospace", "align-self:stretch",
                 })
            Assert.Contains(token, inputStyle);
        // AwAUI TextBox 无 VerticalContentAlignment 属性：以顶部对齐样式对齐旧 UI VerticalContentAlignment="Top"。
        Assert.True(inputStyle.Contains("padding-top:", StringComparison.Ordinal)
            || inputStyle.Contains("align-items:flex-start", StringComparison.Ordinal), inputStyle);

        // AcceptsReturn 触发 Fluent 主题 data-multiline 的 --aw-textarea-height（80px/紧凑 64px），
        // 必须与外壳 height:50px 一致并保留 overflow:auto，否则内部输入区会溢出/裁切。
        var shellHeight = Regex.Match(inputStyle, @"(?:^|;)\s*height:\s*([^;]+)").Groups[1].Value.Trim();
        var textareaHeight = Regex.Match(inputStyle, @"(?:^|;)\s*--aw-textarea-height:\s*([^;]+)").Groups[1].Value.Trim();
        Assert.Equal("50px", shellHeight);
        Assert.Equal(shellHeight, textareaHeight);
        Assert.Contains("overflow:auto", inputStyle, StringComparison.Ordinal);

        Assert.Contains("width:100%", StyleOf(inputRow));
        Assert.Contains("align-items:stretch", StyleOf(inputRow));
        Assert.Contains("flex-wrap:wrap", StyleOf(actionsRow));
    }

    [Fact]
    public void SendPage_StatusRowWrapsAndNormalizesLongErrorText()
    {
        var page = new SendPage();
        SetField(page, "_result",
            $"{L("ErrorSendFail", "Serial port data send failed! Please check connection!")}\r\n{new string('E', 400)}");

        var root = Build(page);
        var status = Assert.Single(Walk(root).OfType<StackPanel>(),
            d => StyleOf(d).Contains("flex-wrap:wrap", StringComparison.Ordinal));
        var result = Assert.Single(Walk(status).OfType<Span>(),
            s => StyleOf(s).Contains("color:var(--arc-text-secondary)", StringComparison.Ordinal));
        Assert.Contains("word-break:break-word", StyleOf(result));
        var text = TextOf(result);
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        Assert.Contains("\n", text, StringComparison.Ordinal);
        Assert.EndsWith("...", text, StringComparison.Ordinal);
        Assert.True(text.Length <= 305);
        Assert.Contains(Walk(status).OfType<Span>(),
            s => StyleOf(s).Contains("color:var(--arc-text-muted)", StringComparison.Ordinal));
    }

    [Fact]
    public void SendPage_DefaultTextComesFromGlobalDataToSend_AndSaveSubmitChainUnchanged()
    {
        // 旧 UI 默认发送内容 "uart data" 来自 Settings.dataToSend，SendPage 不作硬编码。
        Assert.Equal("uart data", new Settings().dataToSend);
        Global.setting.dataToSend = "uart data";
        Global.setting.hexSend = false;
        Global.setting.extraEnter = false;

        var page = new SendPage();
        Call(page, "OnMount");
        try
        {
            var root = Build(page);
            var input = Assert.Single(Walk(root).OfType<TextBox>());
            Assert.Equal(Global.setting.dataToSend, input.Text);
            Assert.Equal("uart data", input.Text);
            Assert.Equal(L("ArcSendHint", "Enter / Ctrl+Enter to send"), input.Watermark);
            Assert.True(input.AcceptsReturn);
            Assert.NotNull(input.OnSubmit);

            SetText(input, "layout-payload");
            Assert.Equal("layout-payload", Global.setting.dataToSend);
            Assert.Equal("layout-payload", Field<string>(page, "_message"));
        }
        finally
        {
            Call(page, "OnUnmount");
        }
    }

    [Fact]
    public void SendPage_ButtonsAndOptionsKeepOrderAndWorkingCallbacks()
    {
        Global.setting.dataToSend = "uart data";
        Global.setting.hexSend = false;
        Global.setting.extraEnter = false;

        var page = new SendPage();
        Call(page, "OnMount");
        try
        {
            var root = Build(page);
            var (_, _, actionsRow) = LayoutRows(root);

            var buttons = Walk(actionsRow).OfType<ArcButton>().ToArray();
            var toggleLabel = SerialConnectionService.Shared.IsOpen
                ? L("ArcClosePort", "Close serial port")
                : L("ArcOpenPort", "Open serial port");
            Assert.Equal(
                new[] { toggleLabel, L("MoreSettings", "More settings"), L("ClearLog", "Clear log"), L("SendDataButton", "Send") },
                buttons.Select(TextOf).ToArray());
            Assert.All(buttons, b => Assert.NotNull(Prop<Delegate>(b, "OnClick")));

            var boxes = Walk(actionsRow).OfType<CheckBox>().ToArray();
            Assert.Equal(new[] { L("ArcHex", "HEX"), L("ArcShortCrlf", "+CR") }, boxes.Select(TextOf).ToArray());
            Assert.All(boxes, b => Assert.NotNull(Prop<Delegate>(b, "IsCheckedChanged")));

            // 更多设置：触发 ToolNavigationService.OpenSettings 事件。
            var requested = new List<string?>();
            EventHandler<string> navHandler = (_, tool) => requested.Add(tool);
            ToolNavigationService.OpenToolRequested += navHandler;
            try
            {
                Click(FindButton(actionsRow, L("MoreSettings", "More settings")));
            }
            finally
            {
                ToolNavigationService.OpenToolRequested -= navHandler;
            }
            Assert.Contains("Settings", requested);

            // 清日志：只清显示、不动收发计数。
            DeviceState.Shared.Add("send-box-layout-sentinel");
            var sentBefore = Global.setting.SentCount;
            var receivedBefore = Global.setting.ReceivedCount;
            Click(FindButton(actionsRow, L("ClearLog", "Clear log")));
            Assert.DoesNotContain(DeviceState.Shared.Entries, e => e.Contains("send-box-layout-sentinel", StringComparison.Ordinal));
            Assert.Equal(sentBefore, Global.setting.SentCount);
            Assert.Equal(receivedBefore, Global.setting.ReceivedCount);

            // 打开/关闭串口：走 SerialConnectionService.Shared.Toggle()。
            var serialChanged = 0;
            EventHandler serialHandler = (_, _) => serialChanged++;
            SerialConnectionService.Shared.Changed += serialHandler;
            try
            {
                Click(FindButton(actionsRow, toggleLabel));
            }
            finally
            {
                SerialConnectionService.Shared.Changed -= serialHandler;
                if (SerialConnectionService.Shared.IsOpen) SerialConnectionService.Shared.Disconnect();
            }
            Assert.True(serialChanged > 0 || SerialConnectionService.Shared.IsOpen);

            // HEX / +CR：点击回调仍即时持久化设置。
            SetChecked(boxes[0], true);
            SetChecked(boxes[1], true);
            Assert.True(Global.setting.hexSend);
            Assert.True(Global.setting.extraEnter);

            // 发送按钮与 Ctrl+Enter(OnSubmit) 均走同一 Send()，点击后状态被刷新。
            var send = FindButton(actionsRow, L("SendDataButton", "Send"));
            var input = Assert.Single(Walk(root).OfType<TextBox>());
            SetField(page, "_result", "");
            Click(send);
            Assert.False(string.IsNullOrEmpty(Field<string>(page, "_result")));
            SerialConnectionService.Shared.PendingSends.ClearPending();

            SetField(page, "_result", "");
            var onSubmit = Prop<Delegate>(input, "OnSubmit");
            Assert.NotNull(onSubmit);
            var args = onSubmit!.Method.GetParameters()
                .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
                .ToArray();
            onSubmit.DynamicInvoke(args);
            Assert.False(string.IsNullOrEmpty(Field<string>(page, "_result")));
            SerialConnectionService.Shared.PendingSends.ClearPending();
        }
        finally
        {
            Call(page, "OnUnmount");
        }
    }
}
