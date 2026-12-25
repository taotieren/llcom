using System.Reflection;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Tools;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 终端文本与状态栏计数 parity 回归：
/// 1) 对齐旧 UI uartDataFlowDocument_PreviewTextInput 用设置编码发送整串文本（IME 上屏多字符/中文）；
/// 2) 对齐旧 UI SentCount/ReceivedCount 属性变更通知直驱状态栏，showSend=false 时计数仍更新。
/// 纯逻辑/事件断言，不依赖真实串口硬件与桌面渲染后端。
/// </summary>
public sealed class TerminalStatusBarParityTests
{
    private static void SetProp(object instance, string propertyName, object? value)
    {
        var prop = instance.GetType().GetProperty(
            propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(prop);
        var setter = prop!.GetSetMethod(nonPublic: true);
        Assert.NotNull(setter);
        setter!.Invoke(instance, new[] { value });
    }

    private static KeyEvent NewKey(
        KeyModifiers modifiers = KeyModifiers.None, string? key = null, string? text = null)
    {
        var e = new KeyEvent("keydown");
        SetProp(e, "PhysicalKey", PhysicalKey.Unknown);
        SetProp(e, "Modifiers", modifiers);
        SetProp(e, "Key", key);
        SetProp(e, "Text", text);
        return e;
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("中文输入")]
    [InlineData("abc中文123")]
    public void ResolveTerminalText_TextAcceptsArbitraryLengthAndChinese(string text)
    {
        Assert.Equal(text, MainPage.ResolveTerminalText(NewKey(text: text)));
    }

    [Theory]
    [InlineData("a\nb\tc", "abc")]
    [InlineData("中\r\n文", "中文")]
    [InlineData("ok\u0007", "ok")]
    public void ResolveTerminalText_TextFiltersControlChars(string text, string expected)
    {
        Assert.Equal(expected, MainPage.ResolveTerminalText(NewKey(text: text)));
    }

    [Fact]
    public void ResolveTerminalText_AllControlTextReturnsNull()
    {
        Assert.Null(MainPage.ResolveTerminalText(NewKey(text: "\r\n\t")));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("中")]
    [InlineData("!")]
    public void ResolveTerminalText_KeyFallbackAcceptsSinglePrintableChar(string key)
    {
        Assert.Equal(key, MainPage.ResolveTerminalText(NewKey(key: key)));
        Assert.Equal(key, MainPage.ResolveTerminalText(NewKey(key: key, text: "")));
    }

    [Theory]
    [InlineData("Enter")]
    [InlineData("ab")]
    [InlineData("\u0001")]
    [InlineData("")]
    [InlineData(null)]
    public void ResolveTerminalText_KeyFallbackRejectsNonSinglePrintable(string? key)
    {
        Assert.Null(MainPage.ResolveTerminalText(NewKey(key: key)));
    }

    [Theory]
    [InlineData(KeyModifiers.Control)]
    [InlineData(KeyModifiers.Alt)]
    [InlineData(KeyModifiers.Meta)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Shift)]
    public void ResolveTerminalText_RejectsModifierCombinations(KeyModifiers modifiers)
    {
        Assert.Null(MainPage.ResolveTerminalText(NewKey(modifiers, key: "a")));
        Assert.Null(MainPage.ResolveTerminalText(NewKey(modifiers, text: "中文abc")));
    }

    [Fact]
    public void NotifyCountersChanged_RaisesOnlyCountersChangedWithoutSaving()
    {
        var settings = new Settings { SentCount = 11, ReceivedCount = 22 };
        var counterCalls = 0;
        var changedCalls = 0;
        EventHandler counterHandler = (_, _) => counterCalls++;
        EventHandler changedHandler = (_, _) => changedCalls++;
        try
        {
            Settings.CountersChanged += counterHandler;
            Settings.Changed += changedHandler;
            settings.NotifyCountersChanged();
            Assert.Equal(1, counterCalls);
            Assert.Equal(0, changedCalls);
            Assert.Equal(11, settings.SentCount);
            Assert.Equal(22, settings.ReceivedCount);
        }
        finally
        {
            Settings.CountersChanged -= counterHandler;
            Settings.Changed -= changedHandler;
        }
    }

    [Fact]
    public void ShowSendFalse_CounterNotificationIsIndependentOfDisplaySwitch()
    {
        // showSend=false 时 EmitSentData 不触发 UartDataSent（展示语义不变）；
        // 计数通知由 SendData/ReadData 在累加后直接调用 NotifyCountersChanged，不经过 showSend。
        var setting = Global.setting;
        var originalShowSend = setting.showSend;
        var originalShowSendRaw = setting.showSendRaw;
        var originalSentCount = setting.SentCount;
        var uart = Global.uart;
        var sentEvents = 0;
        var counterEvents = 0;
        var changedEvents = 0;
        EventHandler sentHandler = (_, _) => sentEvents++;
        EventHandler counterHandler = (_, _) => counterEvents++;
        EventHandler changedHandler = (_, _) => changedEvents++;
        try
        {
            setting.showSend = false;
            setting.showSendRaw = false;
            uart.UartDataSent += sentHandler;
            Settings.CountersChanged += counterHandler;
            Settings.Changed += changedHandler;

            uart.EmitSentData(new byte[] { 0x41 }, null);
            Assert.Equal(0, sentEvents);

            setting.SentCount += 1;
            setting.NotifyCountersChanged();
            Assert.Equal(1, counterEvents);
            Assert.Equal(0, changedEvents);

            Assert.Contains(
                ResolveCalls(typeof(Uart).GetMethod(nameof(Uart.SendData))!),
                m => m.DeclaringType == typeof(Settings) && m.Name == nameof(Settings.NotifyCountersChanged));
            Assert.Contains(
                ResolveCalls(typeof(Uart).GetMethod("ReadData", BindingFlags.Instance | BindingFlags.NonPublic)!),
                m => m.DeclaringType == typeof(Settings) && m.Name == nameof(Settings.NotifyCountersChanged));
        }
        finally
        {
            uart.UartDataSent -= sentHandler;
            Settings.CountersChanged -= counterHandler;
            Settings.Changed -= changedHandler;
            setting.showSend = originalShowSend;
            setting.showSendRaw = originalShowSendRaw;
            setting.SentCount = originalSentCount;
        }
    }

    private static IEnumerable<MethodBase> ResolveCalls(MethodInfo method)
    {
        var body = method.GetMethodBody();
        Assert.NotNull(body);
        var il = body!.GetILAsByteArray() ?? Array.Empty<byte>();
        for (var i = 0; i < il.Length; i++)
        {
            // call(0x28) / callvirt(0x6F) 后跟 4 字节元数据 token。
            if (il[i] != 0x28 && il[i] != 0x6F) continue;
            if (i + 5 > il.Length) break;

            var token = BitConverter.ToInt32(il, i + 1);
            MethodBase? callee;
            try { callee = method.Module.ResolveMethod(token); }
            catch (ArgumentException) { callee = null; }
            if (callee != null) yield return callee;
            i += 4;
        }
    }
}
