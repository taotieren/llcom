using AwA.Arc;
using AwAUI;
using AwAUI.UI;
using Llcom.Arc.Services;

namespace Llcom.Arc.Views;

/// <summary>
/// 曲线图页面：用 AwAUI 内置的 <see cref="LineChart"/> 绘制真实折线图，
/// 还原旧 UI 的 10 条线、坐标轴、数据点、图例与十字光标语义。
/// 数据源仍是 <see cref="DeviceState.Points"/>（最多 1000 点），此处只负责渲染。
/// </summary>
public sealed class PlotPage : Component
{
    private static readonly Color[] LineColors =
    {
        Color.FromRgb(59, 130, 246),
        Color.FromRgb(239, 68, 68),
        Color.FromRgb(34, 197, 94),
        Color.FromRgb(168, 85, 247),
        Color.FromRgb(245, 158, 11),
        Color.FromRgb(20, 184, 166),
        Color.FromRgb(236, 72, 153),
        Color.FromRgb(132, 204, 22),
        Color.FromRgb(14, 165, 233),
        Color.FromRgb(249, 115, 22),
    };

    // 旧 UI PlotPage.xaml.cs:99-106 通过 Plot.Plot.Style(Styles[StyleNow]) 循环切换绘图主题。
    // AwA.Arc.LineChart 没有 Style/Tone 控件属性，这里以配色表 + 图表节点 CSS 变量覆盖实现真实主题切换。
    private static readonly Color[][] ThemePalettes =
    {
        LineColors,
        new[]
        {
            Color.FromRgb(37, 99, 235), Color.FromRgb(217, 70, 239), Color.FromRgb(13, 148, 136),
            Color.FromRgb(234, 88, 12), Color.FromRgb(124, 58, 237), Color.FromRgb(225, 29, 72),
            Color.FromRgb(21, 128, 61), Color.FromRgb(202, 138, 4), Color.FromRgb(8, 145, 178),
            Color.FromRgb(161, 98, 7),
        },
        new[]
        {
            Color.FromRgb(96, 165, 250), Color.FromRgb(252, 165, 165), Color.FromRgb(110, 231, 183),
            Color.FromRgb(216, 180, 254), Color.FromRgb(253, 224, 71), Color.FromRgb(94, 234, 212),
            Color.FromRgb(249, 168, 212), Color.FromRgb(190, 242, 100), Color.FromRgb(125, 211, 252),
            Color.FromRgb(253, 186, 116),
        },
        new[]
        {
            Color.FromRgb(0, 0, 0), Color.FromRgb(213, 94, 0), Color.FromRgb(0, 114, 178),
            Color.FromRgb(230, 159, 0), Color.FromRgb(86, 180, 233), Color.FromRgb(204, 121, 167),
            Color.FromRgb(102, 102, 102), Color.FromRgb(255, 127, 14), Color.FromRgb(44, 160, 44),
            Color.FromRgb(148, 103, 189),
        },
    };

    // 对齐旧 UI PlotPage.xaml.cs:99-106 的 4 套绘图主题循环：
    // index 0 为空覆盖，完全跟随 Arc 亮/暗令牌；其余 3 套局部覆盖时同步覆盖 --arc-background，
    // 避免图表容器沿用当前主题的 --arc-background 而与覆盖后的前景色在亮/暗切换后错配。
    private static readonly string[] ThemeStyles =
    {
        "",
        "--arc-background:#fffdf7; --arc-surface:#fffdf7; --arc-surface-raised:#fffdf7; --arc-foreground:#1c1917; --arc-border:#d6d3d1; --arc-text-secondary:#57534e; --arc-text-muted:#78716c;",
        "--arc-background:#0f172a; --arc-surface:#0f172a; --arc-surface-raised:#1e293b; --arc-foreground:#e2e8f0; --arc-border:#334155; --arc-text-secondary:#cbd5e1; --arc-text-muted:#94a3b8;",
        "--arc-background:#ffffff; --arc-surface:#ffffff; --arc-surface-raised:#ffffff; --arc-foreground:#000000; --arc-border:#000000; --arc-text-secondary:#222222; --arc-text-muted:#444444;",
    };

    private int _themeIndex;

    protected override void OnMount()
    {
        // 只订阅曲线点专用事件：DeviceState 已将高频 apiAddPoint 合并为约 20 FPS 的广播，
        // 避免通用 Changed 的数据/状态更新连带重建整张折线图（以及反向的重复重建）。
        DeviceState.Shared.PointsChanged += OnStateChanged;
    }

    protected override void OnUnmount()
    {
        DeviceState.Shared.PointsChanged -= OnStateChanged;
    }

    protected override Node Build()
    {
        var data = PlotRenderService.Build(DeviceState.Shared.Points);
        var title = ViewHelpers.L("ArcPlot", "Curve");
        var description = ViewHelpers.L("ArcPlotDesc", "Lua line plot points");
        var content = ViewHelpers.Column(10);

        // 对齐旧 UI 顶部的 Clear / Theme 操作（PlotPage.xaml.cs:91-106）。
        // 旧 UI Fit(RefreshButton_Click) 与十字光标依赖 SetAxisLimitsX/SetAxisLimitsY/AddCrosshair，
        // 而 AwA.Arc.LineChart 无轴缩放/十字光标控制 API；Build 每次都按数据重算 YMinimum/YMaximum，
        // 因此移除只 Invalidate、不产生业务效果的假 Fit 按钮，也不新增假十字光标按钮。
        var actions = ViewHelpers.Row(8);
        actions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("ArcClear", "Clear"),
            ClearPlot,
            ButtonVariant.Ghost));
        actions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("PlotTheme", "Theme"),
            () =>
            {
                _themeIndex = (_themeIndex + 1) % ThemePalettes.Length;
                Invalidate();
            },
            ButtonVariant.Ghost));
        content.Children!.Add(actions);

        if (data.PointCount == 0)
        {
            content.Children!.Add(ViewHelpers.Text(
                ViewHelpers.L("ArcNoPlotPoints", "No plot points yet. Use apiAddPoint(value, line) in a Lua script.")));
        }
        else
        {
            content.Children!.Add(CreateChart(data, title, description, _themeIndex));
        }

        return ViewHelpers.Section(title, description, content, ArcIcons.ChartLine);
    }

    /// <summary>
    /// 由渲染数据构造真正的折线图控件。公开为静态方法，便于脱离窗口与全局状态做单元测试。
    /// </summary>
    public static LineChart CreateChart(PlotRenderData data, string title, string description, int themeIndex = 0)
    {
        var theme = ((themeIndex % ThemePalettes.Length) + ThemePalettes.Length) % ThemePalettes.Length;
        var palette = ThemePalettes[theme];
        var series = data.Series
            .Select(s => new LineSeries(s.Key, s.Values, palette[s.Line % palette.Length]))
            .ToArray();

        var chart = new LineChart
        {
            Series = series,
            Class = $"plot-theme-{theme}",
            Labels = data.Labels,
            Title = title,
            Description = description,
            CategoryLabel = ViewHelpers.L("ArcPlotSample", "Sample"),
            Curve = ChartCurve.Linear,
            ShowDots = true,
            ShowLegend = true,
            ShowGrid = true,
            ShowXAxis = true,
            ShowYAxis = true,
            ShowArea = false,
            Height = 360,
            AnimateReveal = false,
        };

        if (Math.Abs(data.Maximum - data.Minimum) < 1e-9)
        {
            chart.YMinimum = data.Minimum - 1;
            chart.YMaximum = data.Maximum + 1;
        }
        else
        {
            chart.YMinimum = data.Minimum;
            chart.YMaximum = data.Maximum;
        }

        if (!string.IsNullOrEmpty(ThemeStyles[theme]))
            chart.Rest = new AwAUI.UI.AttributeDictionary { ["style"] = ThemeStyles[theme] };

        return chart;
    }

    private void ClearPlot()
    {
        // 对齐旧 UI PlotPage.ClearButton_Click：只清零曲线自身数据，
        // 不连带清空主收发日志与流量条目。
        DeviceState.Shared.ClearPoints();
        Invalidate();
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            Invalidate();
        else
            dispatcher.Post(Invalidate);
    }
}
