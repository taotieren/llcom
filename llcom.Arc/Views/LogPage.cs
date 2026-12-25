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
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcClear", "Clear"), () =>
        {
            foreach (var path in LogReader.ListLogFiles(Global.ProfilePath, _kind))
            {
                try
                {
                    Logger.ClearLogFile(path);
                }
                catch { }
            }
            Invalidate();
        }, ButtonVariant.Ghost));

        var filters = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(filters, ViewHelpers.L("ArcLogFile", "Log file"), kind);
        ViewHelpers.AddLabeled(filters, ViewHelpers.L("ArcFilter", "Filter"), search);
        filters.Children!.Add(actions);

        var lines = ViewHelpers.Column(4);
        var paths = LogReader.ListLogFiles(Global.ProfilePath, _kind);
        foreach (var line in LogReader.ReadTail(paths, 30, _query))
            lines.Children!.Add(ViewHelpers.Text(line));

        var stack = ViewHelpers.Column(12);
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcFilters", "Filters"), ViewHelpers.L("ArcFilters", "Choose a log file and filter text"), filters, ArcIcons.Filter));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcOutput", "Output"), ViewHelpers.L("ArcOutput", "Latest matching lines"), lines, ArcIcons.List));
        return ViewHelpers.Section(ViewHelpers.L("ArcLogs", "Logs"), ViewHelpers.L("ArcLogsDesc", "UART and Lua log viewer"), stack, ArcIcons.List);
    }
}
