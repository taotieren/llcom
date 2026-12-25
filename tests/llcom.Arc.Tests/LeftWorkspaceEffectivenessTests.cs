using System.Collections;
using System.Reflection;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;
using ArcButton = AwA.Arc.Button;
using UiOrientation = AwAUI.Controls.Primitives.Orientation;

namespace Llcom.Arc.Tests;

/// <summary>
/// 左侧发送区 + 底部状态栏 + 主工作区快捷键/布局的真实行为验证。
/// 通过反射驱动真实 Build() 生成的控件回调与事件处理器，不依赖桌面渲染后端或真实串口硬件。
/// </summary>
[CollectionDefinition("LeftWorkspaceUi", DisableParallelization = true)]
public sealed class LeftWorkspaceUiCollection { }

[Collection("LeftWorkspaceUi")]
public sealed class LeftWorkspaceEffectivenessTests : IDisposable
{
    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private readonly string _savedDataToSend = Global.setting.dataToSend;
    private readonly bool _savedHexSend = Global.setting.hexSend;
    private readonly bool _savedExtraEnter = Global.setting.extraEnter;
    private readonly int _savedBaudRate = Global.setting.baudRate;
    private readonly int _savedSentCount = Global.setting.SentCount;
    private readonly int _savedReceivedCount = Global.setting.ReceivedCount;
    private readonly double _savedRightPanelWidth = Global.setting.rightPanelWidth;
    private readonly string _savedCulture = LanguageService.Instance.Culture;
    private readonly string _savedPort = SerialConnectionService.Shared.SelectedPort;

    public LeftWorkspaceEffectivenessTests()
    {
        DeviceState.Shared.Clear();
    }

    public void Dispose()
    {
        Global.setting.dataToSend = _savedDataToSend;
        Global.setting.hexSend = _savedHexSend;
        Global.setting.extraEnter = _savedExtraEnter;
        Global.setting.baudRate = _savedBaudRate;
        Global.setting.SentCount = _savedSentCount;
        Global.setting.ReceivedCount = _savedReceivedCount;
        Global.setting.rightPanelWidth = _savedRightPanelWidth;
        if (!string.Equals(LanguageService.Instance.Culture, _savedCulture, StringComparison.Ordinal))
            LanguageService.Instance.Load(_savedCulture);
        if (!string.IsNullOrWhiteSpace(_savedPort) &&
            !string.Equals(SerialConnectionService.Shared.SelectedPort, _savedPort, StringComparison.Ordinal))
            SerialConnectionService.Shared.SelectPort(_savedPort);
        Global.setting.Save();
        DeviceState.Shared.Clear();
    }

    private static Node Build(Component page) => (Node)BuildMethod.Invoke(page, null)!;

    private static void Call(Component page, string method)
    {
        var m = page.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(m);
        m!.Invoke(page, null);
    }

    private static void Call(object target, string method, params object?[] args)
    {
        var m = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(m);
        m!.Invoke(target, args);
    }

    private static T? Prop<T>(object obj, string name) where T : class
        => obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj) as T;

    private static string? StringProp(object obj, string name)
        => obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj) as string;

    /// <summary>AwAUI 的 Style 属性是 StyleValue 结构体（ToString() 返回 CSS 文本），不是 string。</summary>
    private static string StyleOf(object obj)
        => obj.GetType().GetProperty("Style", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj)?.ToString() ?? "";

    private static int IntProp(object obj, string name)
        => Convert.ToInt32(obj.GetType()
            .GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj));

    private static bool? BoolProp(object obj, string name)
    {
        var value = obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj);
        return value is bool b ? b : null;
    }

    private static void SetHidden(object instance, string propertyName, object? value)
    {
        var prop = instance.GetType().GetProperty(
            propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(prop);
        var setter = prop!.GetSetMethod(nonPublic: true);
        Assert.NotNull(setter);
        setter!.Invoke(instance, new[] { value });
    }

    private static void SetField(object instance, string fieldName, object? value)
    {
        var field = instance.GetType().GetField(
            fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field!.SetValue(instance, value);
    }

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

    private static string TextOf(Node node) =>
        string.Concat(Walk(node).OfType<TextNode>().Select(n => StringProp(n, "Text") ?? ""));

    private static string ButtonText(ArcButton button) => TextOf(button);

    private static ArcButton FindButton(Node root, string label)
        => Walk(root).OfType<ArcButton>()
            .FirstOrDefault(b => ButtonText(b) == label)
            ?? throw new InvalidOperationException($"Button '{label}' not found");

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

    private static void SelectCombo(ComboBox combo, int index)
    {
        var changed = Prop<Action<int>>(combo, "SelectedIndexChanged");
        Assert.NotNull(changed);
        changed!(index);
    }

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    /// <summary>
    /// 端口下拉与波特率下拉同属 ComboBox；无串口时 ItemsSource 为空，
    /// 因此按 StatusBar 的样式标识（min-width:160px）和 ItemText 回调识别端口下拉。
    /// </summary>
    private static ComboBox FindPortCombo(Node root) => Walk(root).OfType<ComboBox>()
        .First(c => StyleOf(c).Contains("min-width:160px", StringComparison.Ordinal)
            || Prop<Delegate>(c, "ItemText") is not null);

    #region SendPage

    [Fact]
    public void SendPage_ControlsPersistToSettingsAndClearLogKeepsCounters()
    {
        Global.setting.dataToSend = "hello";
        Global.setting.hexSend = false;
        Global.setting.extraEnter = false;
        Global.setting.SentCount = 42;
        Global.setting.ReceivedCount = 99;

        var page = new SendPage();
        Call(page, "OnMount");
        try
        {
            var root = Build(page);
            var input = Assert.Single(Walk(root).OfType<TextBox>());
            Assert.True(input.AcceptsReturn);
            Assert.NotNull(input.OnSubmit);
            Assert.Equal("hello", input.Text);

            var boxes = Walk(root).OfType<CheckBox>().ToArray();
            Assert.Equal(2, boxes.Length);
            Assert.Equal((bool?)false, boxes[0].DefaultIsChecked);
            Assert.Equal((bool?)false, boxes[1].DefaultIsChecked);

            var settingsChanged = 0;
            EventHandler handler = (_, _) => settingsChanged++;
            Settings.Changed += handler;
            try
            {
                SetText(input, "uart payload");
                SetChecked(boxes[0], true);
                SetChecked(boxes[1], true);
            }
            finally
            {
                Settings.Changed -= handler;
            }

            Assert.Equal("uart payload", Global.setting.dataToSend);
            Assert.True(Global.setting.hexSend);
            Assert.True(Global.setting.extraEnter);
            Assert.True(settingsChanged >= 3);

            DeviceState.Shared.Add("log-to-clear");
            var sentBeforeClear = Global.setting.SentCount;
            var receivedBeforeClear = Global.setting.ReceivedCount;
            Click(FindButton(root, L("ClearLog", "Clear log")));
            // 只断言本用例写入的日志条目被清掉，避免并行测试同时追加日志造成误判。
            Assert.DoesNotContain(DeviceState.Shared.Entries, e => e.Contains("log-to-clear"));
            Assert.Equal(sentBeforeClear, Global.setting.SentCount);
            Assert.Equal(receivedBeforeClear, Global.setting.ReceivedCount);
        }
        finally
        {
            Call(page, "OnUnmount");
        }
    }

    [Fact]
    public void SendPage_SettingsChangedFromOtherPagesRebuildsCheckboxesAndInput()
    {
        Global.setting.dataToSend = "initial";
        Global.setting.hexSend = false;
        Global.setting.extraEnter = false;

        var page = new SendPage();
        Call(page, "OnMount");
        try
        {
            Build(page);

            Global.setting.dataToSend = "from-other-page";
            Global.setting.hexSend = true;
            Global.setting.extraEnter = true;
            Global.setting.Save();

            var root = Build(page);
            var input = Assert.Single(Walk(root).OfType<TextBox>());
            Assert.Equal("from-other-page", input.Text);
            var boxes = Walk(root).OfType<CheckBox>().ToArray();
            Assert.Equal((bool?)true, boxes[0].DefaultIsChecked);
            Assert.Equal((bool?)true, boxes[1].DefaultIsChecked);
        }
        finally
        {
            Call(page, "OnUnmount");
        }
    }

    [Fact]
    public void SendPage_StatusLineClearsStaleOpenFailureWhenPortStateIsNoLongerFailed()
    {
        var page = new SendPage();
        Call(page, "OnMount");
        try
        {
            var coordinator = SerialConnectionService.Shared.PendingSends;
            SetField(coordinator, "_state", PendingSendState.Idle);
            SetField(page, "_result", L("ErrorOpenPort", "Serial port open failed!"));
            Call(page, "OnSerialChanged", null, EventArgs.Empty);

            var root = Build(page);
            var status = Assert.Single(Walk(root).OfType<Span>(),
                s => StyleOf(s).Contains("color:var(--arc-text-secondary)", StringComparison.Ordinal));
            Assert.Equal(L("ArcReady", "Ready"), TextOf(status));
        }
        finally
        {
            Call(page, "OnUnmount");
        }
    }

    #endregion

    #region StatusBar

    [Fact]
    public void StatusBar_ClearSentAndClearReceivedBroadcastAndSaveIndependently()
    {
        Global.setting.SentCount = 123;
        Global.setting.ReceivedCount = 456;
        var bar = new StatusBar();
        Call(bar, "OnMount");
        try
        {
            var root = Build(bar);
            var settingsChanged = 0;
            EventHandler handler = (_, _) => settingsChanged++;
            Settings.Changed += handler;
            try
            {
                // 每次点击前重置哨兵值，缩短与断言之间的窗口，降低并行测试改写全局计数的影响。
                Global.setting.SentCount = 123;
                Global.setting.ReceivedCount = 456;
                Click(FindButton(root, L("ArcClearSent", "Clear TX")));
                Assert.Equal(0, Global.setting.SentCount);
                Assert.Equal(456, Global.setting.ReceivedCount);

                Global.setting.SentCount = 123;
                Global.setting.ReceivedCount = 456;
                Click(FindButton(root, L("ArcClearReceived", "Clear RX")));
                Assert.Equal(123, Global.setting.SentCount);
                Assert.Equal(0, Global.setting.ReceivedCount);
            }
            finally
            {
                Settings.Changed -= handler;
            }
            Assert.True(settingsChanged >= 2);
        }
        finally
        {
            Call(bar, "OnUnmount");
        }
    }

    [Fact]
    public void StatusBar_LanguageSwitchRefreshesLabelsImmediatelyWithoutMainPage()
    {
        var targetCulture = LanguageService.Instance.Culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? "en-US"
            : "zh-CN";
        var bar = new StatusBar();
        Call(bar, "OnMount");
        try
        {
            var before = Build(bar);
            var oldPortsLabel = L("ShowPorts", "Serial ports:");
            Assert.Contains(Walk(before).OfType<Span>(), s => TextOf(s) == oldPortsLabel);

            var cultureChanged = 0;
            EventHandler handler = (_, _) => cultureChanged++;
            LanguageService.Instance.Changed += handler;
            try
            {
                Click(FindButton(before,
                    LanguageService.Instance.Culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "中文" : "EN"));
            }
            finally
            {
                LanguageService.Instance.Changed -= handler;
            }

            Assert.Equal(targetCulture, LanguageService.Instance.Culture);
            Assert.True(cultureChanged >= 1);
            var after = Build(bar);
            var newPortsLabel = L("ShowPorts", "Serial ports:");
            Assert.NotEqual(oldPortsLabel, newPortsLabel);
            Assert.Contains(Walk(after).OfType<Span>(), s => TextOf(s) == newPortsLabel);
        }
        finally
        {
            Call(bar, "OnUnmount");
        }
    }

    [Fact]
    public void StatusBar_CustomBaudInvalidInputGivesFeedbackAndValidInputApplies()
    {
        Global.setting.baudRate = 9600;
        var bar = new StatusBar();
        Call(bar, "OnMount");
        try
        {
            var root = Build(bar);
            var baud = Walk(root).OfType<ComboBox>()
                .First(c => Prop<IEnumerable>(c, "ItemsSource")?.Cast<object?>().FirstOrDefault() is string);
            var items = Prop<IEnumerable>(baud, "ItemsSource")!.Cast<object?>().ToArray();
            SelectCombo(baud, items.Length - 1);

            var custom = Build(bar);
            var input = Assert.Single(Walk(custom).OfType<TextBox>());
            SetText(input, "not-a-baud");
            Click(FindButton(custom, L("InputDialogConfirm", "OK")));
            Assert.Equal(9600, Global.setting.baudRate);
            Assert.Contains(DeviceState.Shared.Entries,
                e => e.Contains(L("OtherRateFail", "Invalid baud rate")));

            var stillCustom = Build(bar);
            var retryInput = Assert.Single(Walk(stillCustom).OfType<TextBox>());
            SetText(retryInput, "234567");
            Click(FindButton(stillCustom, L("InputDialogConfirm", "OK")));
            Assert.Equal(234567, Global.setting.baudRate);
            Assert.Empty(Walk(Build(bar)).OfType<TextBox>());
        }
        finally
        {
            Call(bar, "OnUnmount");
        }
    }

    [Fact]
    public void StatusBar_PortSelectionUpdatesConnectionService()
    {
        var bar = new StatusBar();
        Call(bar, "OnMount");
        try
        {
            var root = Build(bar);
            var port = FindPortCombo(root);
            var items = Prop<IEnumerable>(port, "ItemsSource")!.Cast<object?>().ToArray();
            if (items.Length == 0)
            {
                // 无硬件的无头环境：注入一个端口名，保证下拉选择链路可被验证。
                SerialConnectionService.Shared.SelectPort("COM99");
                root = Build(bar);
                port = FindPortCombo(root);
                items = Prop<IEnumerable>(port, "ItemsSource")!.Cast<object?>().ToArray();
            }
            Assert.True(items.Length > 0);

            var target = items[^1]!;
            var name = (string)target.GetType().GetProperty("Name")!.GetValue(target)!;
            Assert.False(SerialConnectionService.Shared.IsOpen);
            SelectCombo(port, items.Length - 1);
            Assert.Equal(name, SerialConnectionService.Shared.SelectedPort);
            Assert.Equal(name, Global.setting.uartPort);

            Assert.NotNull(FindButton(Build(bar), L("RefreshPortButton", "Refresh ports")));
        }
        finally
        {
            Call(bar, "OnUnmount");
        }
    }

    #endregion

    #region MainPage

    [Fact]
    public void MainPage_CtrlEnterRequestsSendOnceAndPreventsDefaultInputSubmit()
    {
        var page = new MainPage();
        var root = (Div)Build(page);
        var capture = Prop<Action<KeyEvent>>(root, "OnKeyDownCapture");
        Assert.NotNull(capture);

        var requests = 0;
        Action handler = () => requests++;
        SendActionService.SendRequested += handler;
        try
        {
            var e = new KeyEvent("keydown");
            SetHidden(e, "PhysicalKey", PhysicalKey.Enter);
            SetHidden(e, "Modifiers", KeyModifiers.Control);
            capture!(e);

            Assert.Equal(1, requests);
            Assert.True(e.DefaultPrevented);
        }
        finally
        {
            SendActionService.SendRequested -= handler;
        }
    }

    [Fact]
    public void MainPage_CtrlBrackets_NoLongerAdjustToolWidth()
    {
        // 用户要求工具区不做可拖动分隔框：Ctrl+[/] 调宽已移除，快捷键不应再改动宽度。
        Global.setting.rightPanelWidth = 420;
        var page = new MainPage();
        var root = (Div)Build(page);
        var capture = Prop<Action<KeyEvent>>(root, "OnKeyDownCapture");
        Assert.NotNull(capture);

        var shrink = new KeyEvent("keydown");
        SetHidden(shrink, "PhysicalKey", PhysicalKey.BracketLeft);
        SetHidden(shrink, "Modifiers", KeyModifiers.Control);
        capture!(shrink);
        Assert.Equal(420, Global.setting.rightPanelWidth);
    }

    [Fact]
    public void MainPage_HideShowToolsTogglesPanel()
    {
        var page = new MainPage();
        var root = Build(page);
        Assert.Contains(Walk(Build(page)).OfType<Div>(),
            d => StyleOf(d).Contains("border-left:1px solid var(--arc-border)", StringComparison.Ordinal));

        Click(FindButton(Build(page), L("ArcHideTools", "Hide tools")));
        Assert.DoesNotContain(Walk(Build(page)).OfType<Div>(),
            d => StyleOf(d).Contains("border-left:1px solid var(--arc-border)", StringComparison.Ordinal));

        Click(FindButton(Build(page), L("ArcShowTools", "Show tools")));
        Assert.Contains(Walk(Build(page)).OfType<Div>(),
            d => StyleOf(d).Contains("border-left:1px solid var(--arc-border)", StringComparison.Ordinal));
    }

    [Fact]
    public void MainPage_TerminalKeysOnlyApplyToFocusedTerminalDisplayAndTextUsesKey()
    {
        Assert.Equal("A", MainPage.ResolveTerminalText(NewKey(PhysicalKey.KeyA, KeyModifiers.Shift, "A")));
        Assert.Equal("a", MainPage.ResolveTerminalText(NewKey(PhysicalKey.KeyA, KeyModifiers.None, "a")));
        Assert.Equal("!", MainPage.ResolveTerminalText(NewKey(PhysicalKey.Digit1, KeyModifiers.Shift, "!")));
        Assert.Null(MainPage.ResolveTerminalText(NewKey(PhysicalKey.KeyA, KeyModifiers.Control, "a")));
        Assert.Null(MainPage.ResolveTerminalText(NewKey(PhysicalKey.Enter, KeyModifiers.None, "Enter")));
        Assert.Null(MainPage.ResolveTerminalText(NewKey(PhysicalKey.KeyA, KeyModifiers.Alt, "a")));
        Assert.Equal("中", MainPage.ResolveTerminalText(NewKey(PhysicalKey.Unknown, KeyModifiers.None, "中")));

        var originalTerminal = Global.setting.terminal;
        try
        {
            Global.setting.terminal = true;
            var page = new MainPage();
            var capture = Prop<Action<KeyEvent>>(((Div)Build(page)), "OnKeyDownCapture");
            Assert.NotNull(capture);

            var otherTarget = new Element("div");
            var eWithoutTerminalFocus = NewKey(PhysicalKey.Space, KeyModifiers.None, " ");
            SetHidden(eWithoutTerminalFocus, "Target", otherTarget);
            capture!(eWithoutTerminalFocus);
            Assert.False(eWithoutTerminalFocus.DefaultPrevented);

            var terminalTarget = new Element("div");
            Call(terminalTarget, "SetId", DataPage.TerminalDisplayId);
            var isTerminalDisplay = typeof(MainPage).GetMethod(
                "IsTerminalDisplay", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(isTerminalDisplay);
            Assert.True((bool)isTerminalDisplay!.Invoke(null, new object?[] { terminalTarget })!);
            var eOnTerminal = NewKey(PhysicalKey.Space, KeyModifiers.None, " ");
            SetHidden(eOnTerminal, "Target", terminalTarget);
            capture!(eOnTerminal);
            // 串口未打开时不发送终端按键、也不吞掉默认行为
            Assert.False(Global.uart.IsOpen());
            Assert.False(eOnTerminal.DefaultPrevented);

            Global.setting.terminal = false;
            var eTerminalModeOff = NewKey(PhysicalKey.KeyA, KeyModifiers.None, "a");
            SetHidden(eTerminalModeOff, "Target", terminalTarget);
            capture!(eTerminalModeOff);
            Assert.False(eTerminalModeOff.DefaultPrevented);
        }
        finally
        {
            Global.setting.terminal = originalTerminal;
        }
    }

    private static KeyEvent NewKey(PhysicalKey key, KeyModifiers modifiers, string logicalKey)
    {
        var e = new KeyEvent("keydown");
        SetHidden(e, "PhysicalKey", key);
        SetHidden(e, "Modifiers", modifiers);
        SetHidden(e, "Key", logicalKey);
        return e;
    }

    [Fact]
    public void MainPage_WorkspaceKeepsDataAreaAndSendAreaInFlexColumn()
    {
        var page = new MainPage();
        Build(page);
        var workspace = Call<StackPanel>(page, "BuildWorkspace");
        Assert.NotNull(workspace);
        Assert.Equal(UiOrientation.Vertical, workspace.Orientation);
        Assert.Contains("flex:1", StyleOf(workspace));

        var children = workspace.Children!.Cast<Node>().ToArray();
        Assert.Equal(2, children.Length);
        var terminal = Assert.IsType<Div>(children[0]);
        Assert.Contains("overflow:auto", StyleOf(terminal));
        Assert.Contains("flex:1", StyleOf(terminal));
        Assert.IsType<SendPage>(children[1]);

        var sendRoot = Build(new SendPage());
        Assert.Contains("flex-shrink:0", StyleOf(sendRoot));
    }

    private static T? Call<T>(object target, string method) where T : class
    {
        var m = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(m);
        return m!.Invoke(target, null) as T;
    }

    #endregion
}
