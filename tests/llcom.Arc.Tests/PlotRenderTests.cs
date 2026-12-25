using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

public class PlotRenderTests
{
    private static LinePlotPoint P(double n, int line) => new() { N = n, Line = line };

    [Fact]
    public void EmptyPoints_ProducesNoSeries()
    {
        var data = PlotRenderService.Build(Array.Empty<LinePlotPoint>());

        Assert.Equal(0, data.PointCount);
        Assert.Empty(data.Series);
        Assert.Empty(data.Labels);
        Assert.Equal(0, data.Minimum);
        Assert.Equal(0, data.Maximum);
    }

    [Fact]
    public void TenLines_AreGroupedByLineNumber()
    {
        var points = Enumerable.Range(0, 10).Select(i => P(i + 1, i)).ToArray();

        var data = PlotRenderService.Build(points);

        Assert.Equal(10, data.Series.Count);
        Assert.Equal(
            Enumerable.Range(0, 10).Select(i => $"Line {i}"),
            data.Series.Select(s => s.Key));
        Assert.All(data.Series, s => Assert.Equal(10, s.Values.Count));
    }

    [Fact]
    public void InvalidLineNumbers_AreIgnored()
    {
        var data = PlotRenderService.Build(new[] { P(1, -1), P(2, 10), P(3, 4) });

        var series = Assert.Single(data.Series);
        Assert.Equal("Line 4", series.Key);
        Assert.Equal(3, data.PointCount);
    }

    [Fact]
    public void MoreThanMaxPoints_KeepsOnlyLastMaxPoints()
    {
        var points = Enumerable.Range(0, PlotRenderService.MaxPoints + 50)
            .Select(i => P(i, i % 10))
            .ToArray();

        var data = PlotRenderService.Build(points);

        Assert.Equal(PlotRenderService.MaxPoints, data.PointCount);
        Assert.All(data.Series, s => Assert.Equal(PlotRenderService.MaxPoints, s.Values.Count));
    }

    [Fact]
    public void MissingSamples_UsePreviousValueOnTheSameLine()
    {
        var data = PlotRenderService.Build(new[] { P(5, 0), P(99, 1), P(8, 0) });

        Assert.Equal(new[] { 5d, 5d, 8d }, data.Series.Single(s => s.Line == 0).Values);
        Assert.Equal(new[] { 0d, 99d, 99d }, data.Series.Single(s => s.Line == 1).Values);
    }

    [Fact]
    public void RangeAndLabels_CoverAllSamples()
    {
        var data = PlotRenderService.Build(new[] { P(-2.5, 0), P(7.25, 1), P(3, 2) });

        Assert.Equal(-2.5, data.Minimum);
        Assert.Equal(7.25, data.Maximum);
        Assert.Equal(new[] { "-2", "-1", "0" }, data.Labels);
    }

    [Fact]
    public void CreateChart_ProducesRealLineChartWithAxesAndDots()
    {
        var data = PlotRenderService.Build(new[] { P(1, 0), P(3, 1), P(2, 0) });

        var chart = PlotPage.CreateChart(data, "Curve", "Lua line plot points");

        Assert.Equal(2, chart.Series.Count);
        Assert.True(chart.ShowDots);
        Assert.True(chart.ShowGrid);
        Assert.True(chart.ShowXAxis);
        Assert.True(chart.ShowYAxis);
        Assert.False(chart.ShowArea);
        Assert.Equal(1d, chart.YMinimum);
        Assert.Equal(3d, chart.YMaximum);
    }
}
