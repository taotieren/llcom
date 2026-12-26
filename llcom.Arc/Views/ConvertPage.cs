using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

/// <summary>
/// 旧 UI“编码转换工具”的多步任务流水线视图。
/// 对齐 ConvertPage.xaml/.xaml.cs:26-73：选择转换器 -> 添加任务 -> 任务列表顺序执行，
/// 删除末项移除最后一个任务；空任务列表时保留原有单次转换行为。
/// </summary>
public sealed class ConvertPage : Component
{
    private string _input = "";
    private string _output = "";
    private string? _fallbackOutput;
    private string _notice = "";
    private int _selectedIndex = 0;
    private readonly List<string> _jobs = new();

    protected override Node Build()
    {
        var converter = new ComboBox
        {
            ItemsSource = ConversionService.Names,
            DefaultSelectedIndex = Math.Clamp(_selectedIndex, 0, ConversionService.Names.Count - 1),
            Style = "width:100%;",
        };
        converter.SelectedIndexChanged = index =>
        {
            _selectedIndex = index;
            _fallbackOutput = null;
            _notice = "";
            Apply();
        };

        var actions = ViewHelpers.Row();
        actions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("EncodingToolsAddJob", "Add a job"),
            () =>
            {
                if (_selectedIndex < 0 || _selectedIndex >= ConversionService.Names.Count) return;
                _jobs.Add(ConversionService.Names[_selectedIndex]);
                Apply();
            },
            ButtonVariant.Primary));
        actions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("EncodingToolsDeleteJob", "Remove Last one"),
            () =>
            {
                if (_jobs.Count == 0) return;
                _jobs.RemoveAt(_jobs.Count - 1);
                Apply();
            },
            ButtonVariant.Ghost));
        actions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("ArcConvert", "Convert"),
            Apply,
            ButtonVariant.Secondary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcCopy", "Copy"), () =>
            ClipboardCopyHelper.CopyResult(Platform, _output, ShowClipboardFallback), ButtonVariant.Secondary));
        actions.Style = "flex-wrap:wrap;";

        var jobsBox = new ListBox
        {
            ItemsSource = _jobs.ToArray(),
            Style = "min-height:72px; max-height:160px; overflow:auto;",
        };

        // AcceptsReturn 多行框需固定高度并同步覆写 Fluent 主题 --aw-textarea-height（默认 80px/紧凑 64px），
        // 否则内容增长会顶破外壳并顶偏下方控件。
        const string multiLineStyle = "min-width:0; width:100%; height:76px; --aw-textarea-height:76px; overflow:auto; align-items:flex-start; align-self:stretch; font-family:monospace;";
        var input = new TextBox { Text = _input, Watermark = ViewHelpers.L("ArcInput", "Input"), AcceptsReturn = true, Style = multiLineStyle };
        input.TextChanged = text =>
        {
            _input = text;
            _fallbackOutput = null;
            _notice = "";
            Apply();
        };

        var output = new TextBox { Text = _fallbackOutput ?? _output, Watermark = ViewHelpers.L("ArcOutput", "Output"), AcceptsReturn = true, IsReadOnly = true, Style = multiLineStyle };

        var body = ViewHelpers.Column(10);
        ViewHelpers.AddLabeled(body, ViewHelpers.L("ArcConverter", "Converter"), converter);
        body.Children!.Add(actions);
        ViewHelpers.AddLabeled(body, ViewHelpers.L("EncodingToolsJobs", "Jobs"), jobsBox);
        if (_jobs.Count == 0)
            body.Children!.Add(ViewHelpers.Text(ViewHelpers.L("ArcConvertNoJobs", "No jobs yet. Add a converter to build a chain.")));
        ViewHelpers.AddLabeled(body, ViewHelpers.L("ArcInput", "Input"), input);
        ViewHelpers.AddLabeled(body, ViewHelpers.L("ArcOutput", "Output"), output);
        if (!string.IsNullOrEmpty(_notice))
            body.Children!.Add(new Span(_notice)
            {
                Style = "font-size:12px; color:var(--arc-text-secondary);",
            });

        return ViewHelpers.Section(ViewHelpers.L("ArcConvert", "Encoding tools"), ViewHelpers.L("ArcConvertDesc", "Text, Hex, Base64, URL, HTML and hash converters"), body, ArcIcons.Replace);
    }

    private void Apply()
    {
        _fallbackOutput = null;
        _notice = "";
        _output = Run();
        Invalidate();
    }

    /// <summary>
    /// 剪贴板写入失败时，把结果放到只读 Output 框并明确提示手动选中复制。
    /// </summary>
    private void ShowClipboardFallback(string value)
    {
        _fallbackOutput = value;
        _notice = ViewHelpers.L(
            "ArcClipboardUnavailable",
            "Clipboard unavailable. Result placed in Output below; select and copy it manually.");
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    private string Run()
    {
        try
        {
            var encoding = Global.GetEncoding();
            if (_jobs.Count > 0)
                return ConversionService.ApplyPipeline(_jobs, _input, encoding);
            if (_selectedIndex >= 0 && _selectedIndex < ConversionService.Names.Count)
                return ConversionService.Apply(ConversionService.Names[_selectedIndex], _input, encoding);
            return _input;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}

/// <summary>
/// ConvertPage 与 EncodingFixPage 共用的剪贴板降级模式：先检查 IsSupported，再检查异步
/// SetTextAsync 的返回值；失败（包括取消/故障）时把结果交给调用方放入只读 Output 并提示手动复制，避免恒显 "Copied"。
/// </summary>
internal static class ClipboardCopyHelper
{
    public static void CopyResult(
        PlatformServices platform,
        string value,
        Action<string> showClipboardFallback)
    {
        if (string.IsNullOrEmpty(value)) return;

        bool supported;
        try
        {
            supported = platform.Clipboard.IsSupported;
        }
        catch (Exception)
        {
            supported = false;
        }

        if (!supported)
        {
            showClipboardFallback(value);
            return;
        }

        try
        {
            _ = platform.Clipboard.SetTextAsync(value).ContinueWith(task =>
            {
                if (task.Status == TaskStatus.RanToCompletion && task.Result)
                    DeviceState.Shared.Add(ViewHelpers.StatusText("Copied"));
                else
                    showClipboardFallback(value);
            }, TaskScheduler.Default);
        }
        catch (Exception)
        {
            showClipboardFallback(value);
        }
    }
}
