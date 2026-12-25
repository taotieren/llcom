using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 状态栏两项新增功能的纯逻辑验证：
/// 1) 自定义波特率解析与写入；2) 已发送/已接收计数独立清零。
/// 不触碰 UI 与串口，避免引入硬件依赖。
/// </summary>
public class StatusBarTests
{
    [Fact]
    public void ClearSent_OnlyClearsSentCounter()
    {
        var settings = new Settings { SentCount = 1234, ReceivedCount = 5678 };

        StatusCounterService.ClearSent(settings);

        Assert.Equal(0, settings.SentCount);
        Assert.Equal(5678, settings.ReceivedCount);
    }

    [Fact]
    public void ClearReceived_OnlyClearsReceivedCounter()
    {
        var settings = new Settings { SentCount = 1234, ReceivedCount = 5678 };

        StatusCounterService.ClearReceived(settings);

        Assert.Equal(1234, settings.SentCount);
        Assert.Equal(0, settings.ReceivedCount);
    }

    [Theory]
    [InlineData("115200", 115200)]
    [InlineData(" 921600 ", 921600)]
    [InlineData("1", 1)]
    [InlineData("10000000", 10_000_000)]
    public void TryParseBaudRate_AcceptsValidValues(string text, int expected)
    {
        Assert.True(StatusCounterService.TryParseBaudRate(text, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("10000001")]
    public void TryParseBaudRate_RejectsInvalidValues(string? text)
    {
        Assert.False(StatusCounterService.TryParseBaudRate(text, out var value));
        Assert.Equal(0, value);
    }

    [Fact]
    public void ApplyCustomBaudRate_WritesSettingOnly()
    {
        var settings = new Settings { baudRate = 9600 };

        Assert.True(StatusCounterService.ApplyCustomBaudRate(settings, "234567", out var value));

        Assert.Equal(234567, value);
        Assert.Equal(234567, settings.baudRate);
    }

    [Fact]
    public void ApplyCustomBaudRate_InvalidInputLeavesSettingUntouched()
    {
        var settings = new Settings { baudRate = 9600 };

        Assert.False(StatusCounterService.ApplyCustomBaudRate(settings, "not-a-number", out var value));

        Assert.Equal(0, value);
        Assert.Equal(9600, settings.baudRate);
    }
}
