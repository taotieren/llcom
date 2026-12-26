using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

public sealed class LogPage : Component
{
    private string _kind = "uart.log";
    private string _query = "";
    private string _status = "";

    protected override Node Build()
    {
        var kind = new ComboBox
        {
            ItemsSource = new[] { "uart.log", "lua.log" },
            DefaultSelectedIndex = _kind == "lua.log" ? 1 : 0,
        };
        kind.SelectedIndexChanged = index =>
        {
            _kind = index == 1 ? "lua.log" : "uart.log";
            _status = "";
            Invalidate();
        };

        var search = new TextBox { Text = _query, Watermark = ViewHelpers.L("ArcFilter", "Filter text") };
        search.TextChanged = text =>
        {
            _query = text;
            Invalidate();
        };

        var actions = ViewHelpers.Row();
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcRefresh", "Refresh"), Invalidate, ButtonVariant.Secondary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcClear", "Clear"), ClearLogs, ButtonVariant.Ghost));

        var filters = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(filters, ViewHelpers.L("ArcLogFile", "Log file"), kind);
        ViewHelpers.AddLabeled(filters, ViewHelpers.L("ArcFilter", "Filter"), search);
        filters.Children!.Add(actions);
        if (!string.IsNullOrWhiteSpace(_status))
            filters.Children!.Add(new Span(ViewHelpers.StatusText(_status))
            {
                Style = _status.StartsWith("Clear log failed", StringComparison.Ordinal)
                    ? "font-size:12px; color:var(--arc-warning);"
                    : "font-size:12px; color:var(--arc-text-secondary);",
            });

        var lines = ViewHelpers.Column(4);
        var paths = LogReader.ListLogFiles(Global.ProfilePath, _kind);
        foreach (var line in LogReader.ReadTail(paths, 30, _query))
            lines.Children!.Add(ViewHelpers.Text(line));

        var stack = ViewHelpers.Column(12);
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcFilters", "Filters"), ViewHelpers.L("ArcFilters", "Choose a log file and filter text"), filters, ArcIcons.Filter));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcOutput", "Output"), ViewHelpers.L("ArcOutput", "Latest matching lines"), lines, ArcIcons.List));
        return ViewHelpers.Section(ViewHelpers.L("ArcLogs", "Logs"), ViewHelpers.L("ArcLogsDesc", "UART and Lua log viewer"), stack, ArcIcons.List);
    }

    /// <summary>
    /// 截断当前类别下列出的日志文件；与 Logger.Append/ClearLogFile 共用锁，
    /// 但保留失败异常并在页面显示具体错误，避免静默失败。
    /// </summary>
    private void ClearLogs()
    {
        var paths = LogReader.ListLogFiles(Global.ProfilePath, _kind);
        if (paths.Count == 0)
        {
            _status = "No log files to clear";
            Invalidate();
            return;
        }
        var failed = new List<string>();
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            try
            {
                lock (Logger.GetLogSyncRoot(name))
                {
                    // FileShare.ReadWrite 与 Logger.Append/LogReader 的共享模式一致。
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    stream.SetLength(0);
                }
            }
            catch (Exception ex)
            {
                failed.Add($"{name}: {ex.Message}");
            }
        }
        _status = failed.Count == 0
            ? $"Cleared {paths.Count} log file(s)"
            : $"Clear log failed: {string.Join("; ", failed)}";
        Invalidate();
    }
}
