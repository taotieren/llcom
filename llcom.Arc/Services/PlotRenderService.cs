using Llcom.Arc.Models;

namespace Llcom.Arc.Services;

/// <summary>一条已按 X 采样轴对齐、可直接交给折线图控件的线数据。</summary>
public sealed record PlotLineSeries(string Key, int Line, IReadOnlyList<double> Values);

/// <summary>
/// 折线图渲染所需的全部数据。刻意保持为纯 POCO，不依赖任何 UI 类型，
/// 便于在无窗口环境下对分组、点数上限、坐标轴范围做单元测试。
/// </summary>
public sealed record PlotRenderData(
    IReadOnlyList<PlotLineSeries> Series,
    IReadOnlyList<string> Labels,
    double Minimum,
    double Maximum,
    int PointCount);

/// <summary>
/// 把 <see cref="DeviceState.Points"/> 中的打点数据转换成折线图数据。
/// 语义对齐旧 UI 的 PlotPage：最多 10 条线（Line = 0..9），每线最多 1000 个点，
/// 所有线共享同一条 X 采样轴；无数据的采样点沿用该线上一个值（初始为 0），
/// 与旧 UI 中每条信号数组初始化为 0 的行为一致。
/// </summary>
public static class PlotRenderService
{
    public const int MaxLines = 10;
    // 对齐旧 UI PlotPage.xaml.cs:34 MaxPoints = 1000（10 条线各 1000 点），并与 DeviceState.MaxPoints 保持一致。
    public const int MaxPoints = 1000;

    public static PlotRenderData Build(IReadOnlyList<LinePlotPoint> points)
    {
        // 单次遍历提取各线有效点与极值，避免逐线 Select/Where/ToArray 的 10×N 中间数组分配。
        var start = Math.Max(0, points.Count - MaxPoints);
        var n = points.Count - start;
        var raw = new double[MaxLines][];
        var seen = new bool[MaxLines][];
        var hasLine = new bool[MaxLines];
        for (var line = 0; line < MaxLines; line++)
        {
            raw[line] = new double[n];
            seen[line] = new bool[n];
        }

        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        for (var i = 0; i < n; i++)
        {
            var p = points[start + i];
            if (p.Line < 0 || p.Line >= MaxLines) continue;
            raw[p.Line][i] = p.N;
            seen[p.Line][i] = true;
            hasLine[p.Line] = true;
            if (p.N < min) min = p.N;
            if (p.N > max) max = p.N;
        }
        if (min > max)
        {
            min = 0d;
            max = 0d;
        }

        var series = new List<PlotLineSeries>();
        for (var line = 0; line < MaxLines; line++)
        {
            if (!hasLine[line]) continue;
            var values = raw[line];
            var current = 0d;
            for (var i = 0; i < n; i++)
            {
                // 无数据的采样点沿用该线上一个值（初始为 0），对齐旧 UI 数组初始化行为。
                if (seen[line][i]) current = values[i];
                else values[i] = current;
            }
            series.Add(new PlotLineSeries($"Line {line}", line, values));
        }

        var labels = new string[n];
        for (var i = 0; i < n; i++)
            labels[i] = (i - n + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

        return new PlotRenderData(series, labels, min, max, n);
    }
}
