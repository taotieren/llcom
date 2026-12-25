using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using AwA.Arc;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 左侧数据区逐控件有效性回归：覆盖 Lock/Unlock/Save/Clear、8 个 quick 开关、
/// View 下拉、连续/分包显示、终端焦点边框与 Points 徽章的真实行为链路。
/// 与 SettingsBackupTests 共用 GlobalAppPath 集合，避免全局配置/接收脚本状态交叉污染。
/// </summary>
[Collection("GlobalAppPath")]
public sealed class DataPageControlEffectivenessTests
{
    private static readonly MethodInfo BuildMethod =
        typeof(Component).GetMethod("Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static readonly MethodInfo EvaluateHandshakeMethod =
        typeof(DataPage).GetMethod("EvaluateHandshakeChange", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo ShouldAutoScrollMethod =
        typeof(DataPage).GetMethod("ShouldAutoScroll", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo ApplyTerminalFocusMethod =
        typeof(DataPage).GetMethod("ApplyTerminalFocus", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo OnDeviceStateChangedMethod =
        typeof(DataPage).GetMethod("OnDeviceStateChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static readonly MethodInfo OnSettingsChangedMethod =
        typeof(DataPage).GetMethod("OnSettingsChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static object BuildPage(DataPage page) => BuildMethod.Invoke(page, null)!;

    [Theory]
    [InlineData("ArcContinuous", "Continuous")]
    [InlineData("ArcHexSend", "Hex send")]
    [InlineData("ArcExtraEnter", "+CRLF")]
    [InlineData("ArcEnableSymbol", "Show symbols")]
    [InlineData("ArcDisableLog", "Disable log")]
    [InlineData("ArcTerminal", "Terminal")]
    public void QuickSettingToggles_DefaultIsCheckedAndIsCheckedChanged_UpdateRealSettings(string labelKey, string labelFallback)
    {
        var label = L(labelKey, labelFallback);
        var setting = Global.setting;
        var timeout = setting.timeout;
        var hexSend = setting.hexSend;
        var extraEnter = setting.extraEnter;
        var symbols = setting.EnableSymbol;
        var disableLog = setting.DisableLog;
        var terminal = setting.terminal;

        bool Read() => labelKey switch
        {
            "ArcContinuous" => setting.timeout < 0,
            "ArcHexSend" => setting.hexSend,
            "ArcExtraEnter" => setting.extraEnter,
            "ArcEnableSymbol" => setting.EnableSymbol,
            "ArcDisableLog" => setting.DisableLog,
            "ArcTerminal" => setting.terminal,
            _ => throw new ArgumentOutOfRangeException(nameof(labelKey)),
        };

        try
        {
            var original = Read();
            var page = new DataPage();
            var root = BuildPage(page);
            var check = FindToggle(root, label);
            Assert.NotNull(check);
            Assert.Equal(original, GetDefaultIsChecked(check!));

            InvokeCallback(check!, "IsCheckedChanged", !original);

            Assert.Equal(!original, Read());
            Assert.Equal(!original, GetDefaultIsChecked(FindToggle(BuildPage(page), label)!));
        }
        finally
        {
            setting.timeout = timeout;
            setting.hexSend = hexSend;
            setting.extraEnter = extraEnter;
            setting.EnableSymbol = symbols;
            setting.DisableLog = disableLog;
            setting.terminal = terminal;
        }
    }

    [Fact]
    public void RtsDtrToggles_DefaultIsCheckedAndIsCheckedChanged_UpdateUartLines()
    {
        var rts = Global.uart.Rts;
        var dtr = Global.uart.Dtr;
        try
        {
            var page = new DataPage();
            var root = BuildPage(page);
            var rtsCheck = FindToggle(root, "RTS")!;
            var dtrCheck = FindToggle(root, "DTR")!;
            Assert.Equal(rts, GetDefaultIsChecked(rtsCheck));
            Assert.Equal(dtr, GetDefaultIsChecked(dtrCheck));

            InvokeCallback(rtsCheck, "IsCheckedChanged", !rts);
            InvokeCallback(dtrCheck, "IsCheckedChanged", !dtr);

            Assert.Equal(!rts, Global.uart.Rts);
            Assert.Equal(!dtr, Global.uart.Dtr);
            Assert.Equal(!rts, GetDefaultIsChecked(FindToggle(BuildPage(page), "RTS")!));
            Assert.Equal(!dtr, GetDefaultIsChecked(FindToggle(BuildPage(page), "DTR")!));
        }
        finally
        {
            Global.uart.Rts = rts;
            Global.uart.Dtr = dtr;
        }
    }

    [Theory]
    [InlineData(true, false, null, true)]
    [InlineData(false, false, null, true)]
    [InlineData(true, true, "access denied", false)]
    [InlineData(false, true, "device rejected", false)]
    [InlineData(true, true, null, true)]
    public void EvaluateHandshakeChange_GivesExplicitFeedbackForClosedPortAndDriverRejection(
        bool rts, bool portOpen, string? errorMessage, bool expectedOk)
    {
        var result = Assert.IsAssignableFrom<ITuple>(EvaluateHandshakeMethod.Invoke(null, new object?[] { rts, portOpen, errorMessage }));
        Assert.Equal(expectedOk, result[0]);
        var feedback = result[1] as string;
        var label = rts ? "RTS" : "DTR";
        if (errorMessage is not null)
        {
            Assert.False(expectedOk);
            Assert.NotNull(feedback);
            Assert.Contains(label, feedback!);
            Assert.Contains(errorMessage, feedback!);
        }
        else if (!portOpen)
        {
            Assert.NotNull(feedback);
            Assert.Contains(label, feedback!);
            Assert.Contains("closed", feedback!);
        }
        else
        {
            Assert.Null(feedback);
        }
    }

    [Fact]
    public void RtsDtrToggles_WhenPortClosed_ReportStagedStateToStatusEntries()
    {
        Assert.False(Global.uart.IsOpen());
        var rts = Global.uart.Rts;
        var dtr = Global.uart.Dtr;
        DeviceState.Shared.Clear();
        try
        {
            var page = new DataPage();
            InvokeCallback(FindToggle(BuildPage(page), "RTS")!, "IsCheckedChanged", !rts);
            InvokeCallback(FindToggle(BuildPage(page), "DTR")!, "IsCheckedChanged", !dtr);

            Assert.Equal(!rts, Global.uart.Rts);
            Assert.Equal(!dtr, Global.uart.Dtr);
            var entries = DeviceState.Shared.Entries;
            Assert.Contains(entries, e => e.Contains("RTS") && e.Contains("closed"));
            Assert.Contains(entries, e => e.Contains("DTR") && e.Contains("closed"));
        }
        finally
        {
            Global.uart.Rts = rts;
            Global.uart.Dtr = dtr;
            DeviceState.Shared.Clear();
        }
    }

    [Fact]
    public void SettingsChangedFromOtherPage_RebuildsQuickTogglesAndDisplay()
    {
        var setting = Global.setting;
        var hexSend = setting.hexSend;
        var showHexFormat = setting.showHexFormat;
        var timeout = setting.timeout;
        var symbols = setting.EnableSymbol;
        try
        {
            setting.timeout = 50;
            setting.hexSend = false;
            setting.showHexFormat = 0;
            setting.EnableSymbol = true;
            var page = new DataPage();
            BuildPage(page);

            // 模拟另一页直接改配置后广播 Settings.Changed（Edit 抑制不参与本路径）。
            setting.hexSend = true;
            setting.showHexFormat = 2;
            setting.EnableSymbol = false;
            OnSettingsChangedMethod.Invoke(page, new object?[] { null, EventArgs.Empty });

            var root = BuildPage(page);
            Assert.True(GetDefaultIsChecked(FindToggle(root, L("ArcHexSend", "Hex send"))!));
            Assert.False(GetDefaultIsChecked(FindToggle(root, L("ArcEnableSymbol", "Show symbols"))!));
            var combo = AllNodes(root).Single(n => n.GetType().Name == "ComboBox");
            Assert.Equal(2, combo.GetType().GetProperty("DefaultSelectedIndex")?.GetValue(combo));
        }
        finally
        {
            setting.hexSend = hexSend;
            setting.showHexFormat = showHexFormat;
            setting.timeout = timeout;
            setting.EnableSymbol = symbols;
        }
    }

    [Fact]
    public void LockAndUnlockButton_AppendsDataWhileLockedAndRestoresAutoScrollOnUnlock()
    {
        using var _ = IsolateGlobalState();
        Global.setting.timeout = 50;
        // Raw 条目绕开接收转换 Lua 脚本，避免其它测试残留的 recvScript 改写/清空接收数据。
        EmitRaw("BEFORE-LOCK");

        var page = new DataPage();
        InvokeClick(FindButton(BuildPage(page), L("ArcLock", "Lock"))!);
        Assert.True((bool)GetField(page, "_locked")!);
        Assert.Contains("BEFORE-LOCK", DisplayText(BuildPage(page)));

        // 旧 UI DataShowPage.xaml.cs:40,109-110,123-124,139-142：
        // 锁定只停自动滚动，新数据仍追加到显示，Points 徽章也实时更新。
        EmitRaw("AFTER-LOCK");
        OnDeviceStateChangedMethod.Invoke(page, new object?[] { null, EventArgs.Empty });
        var lockedText = DisplayText(BuildPage(page));
        Assert.Contains("BEFORE-LOCK", lockedText);
        Assert.Contains("AFTER-LOCK", lockedText);

        // UI 滚动由 AfterLayoutScrollToEnd 在 Root.RequestAfterLayout 后执行，
        // 以 ShouldAutoScroll(_locked) 门控；此处验证解锁按钮恢复自动滚动开关。
        InvokeClick(FindButton(BuildPage(page), L("ArcUnlock", "Unlock"))!);
        Assert.False((bool)GetField(page, "_locked")!);
        var unlockedText = DisplayText(BuildPage(page));
        Assert.Contains("BEFORE-LOCK", unlockedText);
        Assert.Contains("AFTER-LOCK", unlockedText);
    }

    [Fact]
    public void ClearButton_ClearsTrafficAndEntriesButKeepsPlotPoints()
    {
        using var _ = IsolateGlobalState();
        EmitRaw("CLEAR-ME");
        DeviceState.Shared.Add("status-entry");
        LuaApis.AddPoint(1, 1);
        var page = new DataPage();

        InvokeClick(FindButton(BuildPage(page), L("ArcClear", "Clear"))!);

        Assert.Empty(DeviceState.Shared.Traffic);
        Assert.Empty(DeviceState.Shared.Entries);
        // 旧 UI MainWindow.xaml.cs:730-733 清日志不清曲线点。
        Assert.Single(DeviceState.Shared.Points);
        Assert.EndsWith(": 1", BadgeText(BuildPage(page)));
        Assert.Contains(L("ArcReady", "Ready"), DisplayText(BuildPage(page)));
    }

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(1, true, false)]
    [InlineData(2, false, true)]
    public void ViewComboBox_SelectedIndexChanged_UpdatesFormatAndDisplay(int mode, bool showText, bool showHex)
    {
        using var _ = IsolateGlobalState();
        Global.setting.timeout = 50;
        EmitRaw("AB");
        var page = new DataPage();
        var root = BuildPage(page);
        var combo = AllNodes(root).Single(n => n.GetType().Name == "ComboBox");
        InvokeCallback(combo, "SelectedIndexChanged", mode);

        Assert.Equal(mode, Global.setting.showHexFormat);
        var display = FindDisplay(BuildPage(page));
        var spans = AllNodes(display).Where(n => n.GetType().Name == "Span").Select(SpanText).ToArray();
        Assert.Equal(showText, spans.Any(s => s.Contains("AB")));
        Assert.Equal(showHex, spans.Any(s => s.Contains("HEX: 41 42")));
    }

    [Fact]
    public void BuildDisplay_ContinuousModeIsReadOnlyTextBox_PacketModeIsScrollableDiv()
    {
        using var _ = IsolateGlobalState();
        EmitRaw("HI");
        Global.setting.timeout = -1;
        var continuous = FindDisplay(BuildPage(new DataPage()));
        Assert.Equal("TextBox", continuous.GetType().Name);
        Assert.Equal(true, continuous.GetType().GetProperty("IsReadOnly")?.GetValue(continuous));
        Assert.Contains("HI", continuous.GetType().GetProperty("Text")?.GetValue(continuous) as string ?? "");

        Global.setting.timeout = 50;
        var packet = FindDisplay(BuildPage(new DataPage()));
        Assert.Equal("Div", packet.GetType().Name);
        Assert.Contains("overflow:auto", packet.GetType().GetProperty("Style")?.GetValue(packet)?.ToString() ?? "");
    }

    [Fact]
    // 对齐旧 UI 终端获焦绿框语义，改用 Arc 的 --arc-success 令牌，亮/暗主题下均清晰可见。
    public void ApplyTerminalFocus_SetsArcSuccessBorderOnlyWhenTerminalEnabled()
    {
        var terminal = Global.setting.terminal;
        try
        {
            var host = new Div();
            var element = (Element)typeof(Div)
                .GetMethod("CreateElement", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(host, null)!;
            var focus = new FocusEvent("focus", false);
            typeof(Event).GetProperty("CurrentTarget", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                .SetValue(focus, element);

            Global.setting.terminal = true;
            ApplyTerminalFocusMethod.Invoke(null, new object[] { focus, true });
            Assert.Equal("var(--arc-success)", element.GetStyleOverride("border-color"));

            ApplyTerminalFocusMethod.Invoke(null, new object[] { focus, false });
            Assert.Equal("var(--arc-border)", element.GetStyleOverride("border-color"));

            Global.setting.terminal = false;
            ApplyTerminalFocusMethod.Invoke(null, new object[] { focus, true });
            Assert.Equal("var(--arc-border)", element.GetStyleOverride("border-color"));
        }
        finally
        {
            Global.setting.terminal = terminal;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ShouldAutoScroll_OnlyWhenUnlocked(bool locked, bool expected)
    {
        Assert.Equal(expected, ShouldAutoScrollMethod.Invoke(null, new object[] { locked }));
    }

    [Fact]
    public void PointsBadge_WhileLocked_TracksLivePointsAndTraffic()
    {
        DeviceState.Shared.Clear();
        DeviceState.Shared.ClearPoints();
        var timeout = Global.setting.timeout;
        Global.setting.timeout = 50;
        try
        {
            var page = new DataPage();
            SetField(page, "_locked", true);
            EmitRaw("LIVE-WHILE-LOCKED");

            var before = BuildPage(page);
            var badgeBefore = BadgeText(before);
            LuaApis.AddPoint(42, 1);

            OnDeviceStateChangedMethod.Invoke(page, new object?[] { null, EventArgs.Empty });

            var after = BuildPage(page);
            Assert.NotEqual(badgeBefore, BadgeText(after));
            Assert.EndsWith($": {DeviceState.Shared.Points.Count}", BadgeText(after));
            Assert.Contains("LIVE-WHILE-LOCKED", DisplayText(after));
        }
        finally
        {
            Global.setting.timeout = timeout;
            DeviceState.Shared.Clear();
            DeviceState.Shared.ClearPoints();
        }
    }

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    /// <summary>
    /// 隔离全局配置与流量状态：避免其它测试残留的 DisableLog/encoding/timeout 影响本类断言。
    /// </summary>
    private static IDisposable IsolateGlobalState()
    {
        var s = Global.setting;
        var saved = (s.timeout, s.showHexFormat, s.hexSend, s.extraEnter, s.EnableSymbol,
            s.DisableLog, s.terminal, s.encoding);
        s.DisableLog = false;
        s.encoding = 65001;
        DeviceState.Shared.Clear();
        DeviceState.Shared.ClearPoints();
        return new RestoreScope(() =>
        {
            s.timeout = saved.timeout;
            s.showHexFormat = saved.showHexFormat;
            s.hexSend = saved.hexSend;
            s.extraEnter = saved.extraEnter;
            s.EnableSymbol = saved.EnableSymbol;
            s.DisableLog = saved.DisableLog;
            s.terminal = saved.terminal;
            s.encoding = saved.encoding;
            DeviceState.Shared.Clear();
            DeviceState.Shared.ClearPoints();
        });
    }

    /// <summary>使用 Raw 条目发射数据，绕开接收转换 Lua 脚本残留状态。</summary>
    private static void EmitRaw(string marker) =>
        Logger.ShowRawData("RAW", Encoding.UTF8.GetBytes(marker), false);

    private sealed class RestoreScope(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private static object? GetField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target);

    private static void SetField(object target, string name, object? value)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field!.SetValue(target, value);
    }

    private static void InvokeCallback(object control, string propertyName, object? value)
    {
        var callback = control.GetType().GetProperty(propertyName)?.GetValue(control) as Delegate;
        Assert.NotNull(callback);
        callback!.DynamicInvoke(new[] { value });
    }

    private static void InvokeClick(object button)
    {
        var callback = button.GetType().GetProperty("OnClick")?.GetValue(button) as Delegate;
        Assert.NotNull(callback);
        callback!.DynamicInvoke(new object?[] { null });
    }

    private static bool GetDefaultIsChecked(object checkBox) =>
        (bool)(checkBox.GetType().GetProperty("DefaultIsChecked")?.GetValue(checkBox) ?? false);

    private static object? FindButton(object root, string label) =>
        AllNodes(root).FirstOrDefault(n =>
            n.GetType().Name == "Button" &&
            n.GetType().GetProperty("OnClick") is not null &&
            string.Equals(SpanText(n), label, StringComparison.Ordinal));

    private static object? FindToggle(object root, string label)
    {
        // 标签已移入 CheckBox.Children（AwAUI 渲染为 label part，按钮点击区域包含文字），
        // 因此按 CheckBox 内的标签文本定位开关，而不是旧结构里的"复选框 + 外置文字"。
        foreach (var box in AllNodes(root).Where(n => n.GetType().Name == "CheckBox"))
        {
            var children = Children(box);
            if (children.Count > 0 && string.Equals(SpanText(children[0]), label, StringComparison.Ordinal))
                return box;
        }
        return null;
    }

    private static object FindDisplay(object root)
    {
        var host = AllNodes(root).First(n => n.GetType().Name == "Div" &&
            (n.GetType().GetProperty("Id")?.GetValue(n) as string) == DataPage.TerminalDisplayId);
        var children = Children(host);
        Assert.Single(children);
        return children[0];
    }

    private static string DisplayText(object root)
    {
        var display = FindDisplay(root);
        return display.GetType().Name == "TextBox"
            ? display.GetType().GetProperty("Text")?.GetValue(display)?.ToString() ?? ""
            : string.Concat(AllNodes(display).Where(n => n.GetType().Name == "Span").Select(SpanText));
    }

    private static string BadgeText(object root)
    {
        var badge = AllNodes(root).First(n => n.GetType().Name == "Badge");
        return SpanText(badge);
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
}
