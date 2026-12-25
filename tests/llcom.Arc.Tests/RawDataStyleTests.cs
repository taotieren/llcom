using System.Collections;
using System.Reflection;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 纯内存验证 Raw 条目的 IsRaw 标记与 DataPage 的 RawTitle/RawText 视觉语义。
/// 语义对齐旧 UI DataShowPage.xaml：RawTitle 加粗前景色（--arc-foreground）、
/// RawText 15px 方向色（发送 --arc-danger / 接收 --arc-success）、无箭头；均随亮/暗主题切换。
/// </summary>
public class RawDataStyleTests
{
    private const string RawTitle = "原始数据";

    private static readonly MethodInfo BuildDisplayMethod = typeof(DataPage).GetMethod(
        "BuildDisplay",
        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static TrafficEntry EmitAndCapture(byte[] raw, Action emit)
    {
        var state = DeviceState.Shared;
        var disableLog = Global.setting.DisableLog;
        var savedRecvScript = Global.setting.recvScript;
        Global.setting.DisableLog = false;
        // 固定接收脚本为 default，避免被其它测试残留的 recvScript 改写接收方向数据
        QuickSendReceiveScriptService.Restore();
        QuickSendReceiveScriptService.UpdateBackup("default");
        Global.setting.recvScript = "default";
        TrafficEntry? captured = null;
        EventHandler handler = (_, _) =>
        {
            var match = state.Traffic.FirstOrDefault(e =>
                e.Data.Length == raw.Length && e.Data.SequenceEqual(raw));
            if (match is not null) captured = match;
        };
        state.Changed += handler;
        try
        {
            emit();
        }
        finally
        {
            state.Changed -= handler;
            Global.setting.DisableLog = disableLog;
            Global.setting.recvScript = savedRecvScript;
        }
        return captured ?? throw new InvalidOperationException("未捕获到 TrafficEntry");
    }

    [Fact]
    public void ShowRawData_SetsIsRaw_WhileNormalDataDoesNot()
    {
        var rawBytes = new byte[] { 0xA1, 0xB2, 0xC3, 0xD4 };
        var raw = EmitAndCapture(rawBytes, () => Logger.ShowRawData(RawTitle, rawBytes, true));

        Assert.True(raw.IsRaw);
        Assert.True(raw.Send);
        Assert.Equal(RawTitle, raw.Title);
        Assert.Equal(rawBytes, raw.Data);

        var txBytes = new byte[] { 0x51, 0x52, 0x53 };
        var tx = EmitAndCapture(txBytes, () => Logger.ShowData(txBytes, true));
        Assert.False(tx.IsRaw);
        Assert.True(tx.Send);
        Assert.Equal("TX", tx.Title);

        var rxBytes = new byte[] { 0x61, 0x62, 0x63 };
        var rx = EmitAndCapture(rxBytes, () => Logger.ShowData(rxBytes, false));
        Assert.False(rx.IsRaw);
        Assert.False(rx.Send);
        Assert.Equal("RX", rx.Title);
    }

    [Fact]
    public void RawDirection_SetsIsRawForSendAndReceive()
    {
        var sendBytes = new byte[] { 0xE1, 0xE2 };
        var send = EmitAndCapture(sendBytes, () => Logger.ShowDataRaw(new DataShowRaw
        {
            title = "monitor COM1 send",
            data = sendBytes,
            color = "red",
        }));
        Assert.True(send.IsRaw);
        Assert.True(send.Send);

        var recvBytes = new byte[] { 0xF1, 0xF2 };
        var recv = EmitAndCapture(recvBytes, () => Logger.ShowDataRaw(new DataShowRaw
        {
            title = "monitor COM1 recv",
            data = recvBytes,
            color = "green",
        }));
        Assert.True(recv.IsRaw);
        Assert.False(recv.Send);
    }

    [Fact]
    public void UartRawSentEvent_SetsIsRawWithoutHardware()
    {
        var raw = new byte[] { 0x31, 0x32, 0x33, 0x34, 0x35 };
        var entry = EmitAndCapture(raw, () =>
        {
            var field = typeof(Uart).GetField("UartDataRawSent", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            var subscribers = field!.GetValue(Global.uart) as Delegate;
            Assert.NotNull(subscribers);
            subscribers!.DynamicInvoke(raw, EventArgs.Empty);
        });

        Assert.True(entry.IsRaw);
        Assert.True(entry.Send);
        Assert.Equal(raw, entry.Data);
    }

    [Theory]
    [InlineData(true, "var(--arc-danger)")]
    [InlineData(false, "var(--arc-success)")]
    public void BuildDisplay_RawRow_MatchesBoldTitleAndEnlargedDirectionColor(bool send, string expectedColor)
    {
        var entry = new TrafficEntry(
            DateTime.Now, send, RawTitle, "AB", "41 42", new byte[] { 0x41, 0x42 }, true);
        var display = InvokeBuildDisplay(new[] { entry }, mode: 0, symbols: true);
        var rows = ChildrenOf(display);

        Assert.Single(rows);
        var row = rows[0];
        Assert.Contains("flex-direction:column", StyleOf(row));
        Assert.Contains($"border-left:2px solid {expectedColor}", StyleOf(row));

        var head = ChildrenOf(row).First();
        Assert.Contains(RawTitle, string.Concat(Spans(head).Select(SpanText)));

        var spans = Spans(row).Select(s => (Text: SpanText(s), Style: StyleOf(s))).ToArray();
        var titleSpan = spans.Single(s => s.Text == RawTitle);
        Assert.Contains("font-weight:700", titleSpan.Style);
        Assert.Contains("color:var(--arc-foreground)", titleSpan.Style);

        Assert.DoesNotContain(spans, s => s.Text.Contains("<-") || s.Text.Contains("->"));

        var dataSpan = spans.Single(s => s.Text == "AB");
        Assert.Contains("font-size:15px", dataSpan.Style);
        Assert.Contains($"color:{expectedColor}", dataSpan.Style);

        var hexSpan = spans.Single(s => s.Text.StartsWith("HEX: "));
        Assert.Contains($"color:{expectedColor}", hexSpan.Style);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void BuildDisplay_TriStateModesAndNormalRows_NoRegression(int mode)
    {
        var raw = new TrafficEntry(
            DateTime.Now, true, RawTitle, "A", "41", new byte[] { 0x41 }, true);
        var tx = new TrafficEntry(
            DateTime.Now, true, "TX", "B", "42", new byte[] { 0x42 });
        var rx = new TrafficEntry(
            DateTime.Now, false, "RX", "C", "43", new byte[] { 0x43 });

        var display = InvokeBuildDisplay(new[] { raw, tx, rx }, mode: mode, symbols: true);
        var rows = ChildrenOf(display);
        Assert.Equal(3, rows.Count);

        var rawSpans = Spans(rows[0]).Select(s => (Text: SpanText(s), Style: StyleOf(s))).ToArray();
        Assert.Contains(rawSpans, s =>
            s.Text == RawTitle && s.Style.Contains("font-weight:700")
                && s.Style.Contains("color:var(--arc-foreground)"));
        Assert.Equal(mode != 2, rawSpans.Any(s => s.Text == "A"));
        Assert.Equal(mode != 1, rawSpans.Any(s => s.Text.StartsWith("HEX: ")));

        foreach (var row in rows.Skip(1))
        {
            Assert.Equal("display:flex; flex-wrap:wrap; gap:8px; padding:2px 0;", StyleOf(row));
            var spans = Spans(row).Select(s => (Text: SpanText(s), Style: StyleOf(s))).ToArray();
            Assert.Equal(mode != 2, spans.Any(s => s.Text.Contains("<-") || s.Text.Contains("->")));
            Assert.Equal(mode != 1, spans.Any(s => s.Text.StartsWith("HEX: ")));
            Assert.DoesNotContain(spans, s =>
                s.Style.Contains("font-weight:700") || s.Style.Contains("font-size:15px"));
        }
    }

    [Fact]
    public void BuildDisplay_ContinuousMode_UnchangedByIsRaw()
    {
        var timeout = Global.setting.timeout;
        Global.setting.timeout = -1;
        try
        {
            var raw = new TrafficEntry(
                DateTime.Now, true, RawTitle, "AA", "AA", new byte[] { 0xAA }, true);
            var display = InvokeBuildDisplay(new[] { raw }, mode: 0, symbols: true);
            Assert.Equal("TextBox", display.GetType().Name);
            Assert.Equal(
                TrafficTextBuilder.Build(new[] { raw }, 0, true, true, "Ready"),
                TextOf(display));
            // Fluent 主题 --aw-textarea-height 默认 80px/紧凑 64px，连续显示框必须覆写并顶部对齐，
            // 否则内容高于外壳时上半部分会进入不可滚动负偏移区。
            var style = StyleOf(display);
            Assert.Contains("--aw-textarea-height", style);
            Assert.Contains("align-items:flex-start", style);
            Assert.Contains("overflow:auto", style);
        }
        finally
        {
            Global.setting.timeout = timeout;
        }
    }

    [Fact]
    public void TrafficEntry_IsRawDefaultsFalseAndSurvivesWithClone()
    {
        var normal = new TrafficEntry(DateTime.Now, true, "TX", "A", "41", new byte[] { 0x41 });
        Assert.False(normal.IsRaw);

        var raw = normal with { IsRaw = true };
        Assert.True(raw.IsRaw);
        Assert.Equal(normal.Data, raw.Data);
        Assert.Equal(normal.Title, raw.Title);
    }

    private static object InvokeBuildDisplay(TrafficEntry[] entries, int mode, bool symbols) =>
        BuildDisplayMethod.Invoke(null, new object[] { entries, mode, symbols })
        ?? throw new InvalidOperationException("BuildDisplay 返回 null");

    private static string StyleOf(object node) =>
        node.GetType().GetProperty("Style")?.GetValue(node)?.ToString() ?? "";

    private static string TextOf(object node) =>
        node.GetType().GetProperty("Text")?.GetValue(node)?.ToString() ?? "";

    private static string SpanText(object span) =>
        string.Concat(ChildrenOf(span).Select(TextOf));

    private static IReadOnlyList<object> ChildrenOf(object node)
    {
        if (node.GetType().GetProperty("Children")?.GetValue(node) is IEnumerable list)
            return list.Cast<object>().ToArray();
        return Array.Empty<object>();
    }

    private static IEnumerable<object> AllNodes(object node)
    {
        yield return node;
        foreach (var child in ChildrenOf(node))
            foreach (var item in AllNodes(child))
                yield return item;
    }

    private static object[] Spans(object root) =>
        AllNodes(root).Where(n => n.GetType().Name == "Span").ToArray();
}
