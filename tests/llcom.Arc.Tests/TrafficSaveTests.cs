using System.Reflection;
using System.Text;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 数据区保存与格式化对齐旧 UI：NUL 过滤、符号转义仅 UTF8、实时全量流量保存（锁定只停自动滚动）。
/// </summary>
public class TrafficSaveTests
{
    static TrafficSaveTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static readonly MethodInfo SaveTrafficAsyncMethod = typeof(DataPage).GetMethod(
        "SaveTrafficAsync", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static readonly MethodInfo BuildSaveTextMethod = typeof(DataPage).GetMethod(
        "BuildSaveText", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;

    [Theory]
    [InlineData(true, "A␀B␀C")]
    [InlineData(false, "ABC")]
    public void TrafficFormatter_FiltersNulBytes(bool enableSymbol, string expected)
    {
        var data = new byte[] { (byte)'A', 0x00, (byte)'B', 0x00, (byte)'C' };
        // 旧 UI Byte2Readable：UTF8+EnableSymbol 下 NUL 显示为 ␀；关闭符号时按 Byte2String 过滤 NUL。
        Assert.Equal(expected, TrafficFormatter.Format(data, enableSymbol, Encoding.UTF8));
    }

    [Fact]
    public void TrafficFormatter_SymbolEscapeOnlyForUtf8()
    {
        var data = new byte[] { (byte)'A', 0x0D, 0x0A, 0x09, 0x00 };
        // 旧 UI Byte2Readable：UTF8+EnableSymbol 下 0x00-0x1F→␀-␟，CRLF 成对输出 ␍␊ 再保留原始 CRLF。
        Assert.Equal("A␍␊\r\n␉\t␀", TrafficFormatter.Format(data, true, Encoding.UTF8));
        Assert.Equal("A\r\n\t", TrafficFormatter.Format(data, false, Encoding.UTF8));

        var gbk = Encoding.GetEncoding(936);
        Assert.Equal("A\r\n\t", TrafficFormatter.Format(data, true, gbk));
        Assert.Equal("A\r\n\t", TrafficFormatter.Format(data, false, gbk));
    }

    [Fact]
    public void TrafficFormatter_KeepsNonUtf8ReadableContent()
    {
        var gbk = Encoding.GetEncoding(936);
        var data = gbk.GetBytes("中文").Concat(new byte[] { 0x00, 0x0D }).ToArray();
        Assert.Equal("中文\r", TrafficFormatter.Format(data, true, gbk));
    }

    [Fact]
    public void BuildSaveText_UsesChronologicalPacketLinesAndLockedSymbols()
    {
        var timeout = Global.setting.timeout;
        Global.setting.timeout = 50;
        try
        {
            var time = new DateTime(2026, 1, 2, 3, 4, 5, 678);
            // DeviceState.Shared.Traffic 是新到旧顺序，旧 UI MainList 是旧到新顺序，
            // 保存时按时间顺序（旧到新）输出。
            var entries = new[]
            {
                new TrafficEntry(time, true, "TX", "", "42", new byte[] { 0x42 }),
                new TrafficEntry(time, false, "RX", "", "41 0D", new byte[] { 0x41, 0x0D, 0x00 }),
            };
            var text = (string)BuildSaveTextMethod.Invoke(null, new object[] { entries, 0, true })!;
            Assert.Equal(
                "[2026/01/02 03:04:05.678] [recv] A␍\r␀\n[2026/01/02 03:04:05.678] [send] B",
                text);
        }
        finally
        {
            Global.setting.timeout = timeout;
        }
    }

    [Fact]
    public void BuildSaveText_ContinuousModeMatchesDisplayText()
    {
        var timeout = Global.setting.timeout;
        Global.setting.timeout = -1;
        try
        {
            var entries = new[]
            {
                new TrafficEntry(DateTime.Now, false, "RX", "", "41 0D", new byte[] { 0x41, 0x0D }),
                new TrafficEntry(DateTime.Now, true, "TX", "", "42", new byte[] { 0x42 }),
            };
            var text = (string)BuildSaveTextMethod.Invoke(null, new object[] { entries, 0, true })!;
            Assert.Equal(TrafficTextBuilder.Build(entries, 0, true, true, ""), text);
            Assert.Equal("BA␍\r", text);
        }
        finally
        {
            Global.setting.timeout = timeout;
        }
    }

    [Fact]
    public async Task SaveTrafficAsync_WhileLocked_SavesFullLiveTrafficIncludingDataAfterLock()
    {
        var timeout = Global.setting.timeout;
        Global.setting.timeout = 50;
        var logDir = Path.Combine(Global.ProfilePath, "log");
        var before = Directory.Exists(logDir)
            ? Directory.GetFiles(logDir, "traffic-*.log").ToHashSet()
            : new HashSet<string>();
        try
        {
            DeviceState.Shared.Clear();
            DeviceState.Shared.ClearPoints();
            Logger.ShowRawData("RAW", Encoding.UTF8.GetBytes("BEFORE-LOCK-MARKER"), false);

            var page = new DataPage();
            SetField(page, "_locked", true);

            // 旧 UI DataShowPage.xaml.cs:40,109-110,259-289：
            // 锁定只停自动滚动，不冻结快照；锁定期间新增流量仍应出现在保存内容中。
            Logger.ShowRawData("RAW", Encoding.UTF8.GetBytes("AFTER-LOCK-MARKER"), false);

            var task = (Task)SaveTrafficAsyncMethod.Invoke(page, null)!;
            await task;

            var created = Directory.GetFiles(logDir, "traffic-*.log")
                .Except(before)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            Assert.NotNull(created);
            var content = File.ReadAllText(created!, Encoding.UTF8);
            Assert.Contains("BEFORE-LOCK-MARKER", content);
            Assert.Contains("AFTER-LOCK-MARKER", content);
            var expected = BuildSaveTextMethod.Invoke(null, new object[]
            {
                DeviceState.Shared.Traffic.ToArray(),
                Math.Clamp(Global.setting.showHexFormat, 0, 2),
                Global.setting.EnableSymbol,
            });
            Assert.Equal(expected, content);
        }
        finally
        {
            Global.setting.timeout = timeout;
            DeviceState.Shared.Clear();
            DeviceState.Shared.ClearPoints();
        }
    }

    private static void SetField(object target, string name, object? value)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field!.SetValue(target, value);
    }
}
