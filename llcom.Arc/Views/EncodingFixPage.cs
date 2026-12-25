using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;

namespace Llcom.Arc.Views;

public sealed class EncodingFixPage : Component
{
    private string _input = "";
    private string _from = "GBK";
    private string _target = "UTF-8";
    // 记录下拉索引，使 Invalidate 重建控件后选中项与 _from/_target 保持一致。
    private int _fromIndex = 1;
    private int _targetIndex = 0;
    private string? _fallbackOutput;
    private string _notice = "";

    protected override Node Build()
    {
        var candidates = EncodingFixService.BuildCandidates(_input);

        var input = new TextBox
        {
            Text = _input,
            Watermark = ViewHelpers.L("ArcInput", "Input"),
            AcceptsReturn = true,
            // 与 SendPage 的多行框一致：同步覆写 Fluent 主题 --aw-textarea-height（默认 80px/紧凑 64px），
            // 否则内部输入区必然顶破 76px 外壳；顶部对齐并允许内部滚动。
            Style = "width:100%; height:76px; --aw-textarea-height:76px; overflow:auto; align-items:flex-start; align-self:stretch; font-family:monospace;",
        };
        input.TextChanged = text =>
        {
            _input = text;
            _fallbackOutput = null;
            _notice = "";
            Invalidate();
        };

        var candidateRows = ViewHelpers.Column(4);
        foreach (var candidate in candidates)
            candidateRows.Children!.Add(BuildCandidateRow(candidate));

        var candidateList = candidates.Count > 0
            ? BuildScroller(candidateRows)
            : (Node)ViewHelpers.Text(string.IsNullOrEmpty(_input)
                ? ViewHelpers.L("ArcEncodingFixHint", "Enter garbled text to try all encoding pairs automatically.")
                : ViewHelpers.L("ArcEncodingFixEmpty", "No non-empty candidate results."));

        var manualOutput = new TextBox
        {
            Text = _fallbackOutput ?? Run(),
            Watermark = ViewHelpers.L("ArcOutput", "Output"),
            AcceptsReturn = true,
            IsReadOnly = true,
            Style = "width:100%; height:76px; --aw-textarea-height:76px; overflow:auto; align-items:flex-start; align-self:stretch; font-family:monospace;",
        };

        var from = new ComboBox
        {
            ItemsSource = EncodingFixService.Encodings,
            DefaultSelectedIndex = Math.Clamp(_fromIndex, 0, EncodingFixService.Encodings.Count - 1),
        };
        from.SelectedIndexChanged = index =>
        {
            if (index >= 0 && index < EncodingFixService.Encodings.Count)
            {
                _fromIndex = index;
                _from = EncodingFixService.Encodings[index];
                // 编码下拉变更后即时重算单次转换输出，无需再点 Convert。
                _fallbackOutput = null;
                _notice = "";
                Invalidate();
            }
        };

        var target = new ComboBox
        {
            ItemsSource = EncodingFixService.Encodings,
            DefaultSelectedIndex = Math.Clamp(_targetIndex, 0, EncodingFixService.Encodings.Count - 1),
        };
        target.SelectedIndexChanged = index =>
        {
            if (index >= 0 && index < EncodingFixService.Encodings.Count)
            {
                _targetIndex = index;
                _target = EncodingFixService.Encodings[index];
                _fallbackOutput = null;
                _notice = "";
                Invalidate();
            }
        };

        var actions = ViewHelpers.Row();
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcConvert", "Convert"), () =>
        {
            _fallbackOutput = null;
            _notice = "";
            Invalidate();
        }, ButtonVariant.Primary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcCopy", "Copy"), () =>
        {
            CopyResult(manualOutput.Text ?? "");
        }, ButtonVariant.Secondary));

        var manual = ViewHelpers.Column(8);
        manual.Children!.Add(ViewHelpers.Text(ViewHelpers.L("ArcEncodingFixManual", "Single conversion")));
        // 标签与下拉垂直成组，再用两个等宽 Column 并排；不能在水平 Row 中直接 AddLabeled，
        // 否则标签和 ComboBox 会作为四个独立 flex 子项错位排列。
        from.Style = "flex:1; min-width:0;";
        target.Style = "flex:1; min-width:0;";
        var fromColumn = ViewHelpers.Column(4);
        fromColumn.Style = "flex:1; min-width:0;";
        ViewHelpers.AddLabeled(fromColumn, ViewHelpers.L("ArcFrom", "From"), from);
        var targetColumn = ViewHelpers.Column(4);
        targetColumn.Style = "flex:1; min-width:0;";
        ViewHelpers.AddLabeled(targetColumn, ViewHelpers.L("ArcTarget", "Target"), target);
        var pairRow = ViewHelpers.Row(8);
        pairRow.Style = "flex-wrap:wrap; align-items:flex-start;";
        pairRow.Children!.Add(fromColumn);
        pairRow.Children!.Add(targetColumn);
        manual.Children!.Add(pairRow);
        ViewHelpers.AddLabeled(manual, ViewHelpers.L("ArcOutput", "Output"), manualOutput);
        manual.Children!.Add(actions);

        var body = ViewHelpers.Column(10);
        ViewHelpers.AddLabeled(body, ViewHelpers.L("ArcInput", "Input"), input);
        body.Children!.Add(ViewHelpers.Text(
            $"{ViewHelpers.L("ArcEncodingFixCandidates", "Candidates")} ({candidates.Count})"));
        body.Children!.Add(candidateList);
        if (!string.IsNullOrEmpty(_notice))
            body.Children!.Add(new Span(_notice)
            {
                Style = "font-size:12px; color:var(--arc-text-secondary);",
            });
        body.Children!.Add(manual);

        return ViewHelpers.Section(
            ViewHelpers.L("ArcEncodingFix", "Garbled text fix"),
            ViewHelpers.L("ArcEncodingFixDesc", "Re-decode text with another encoding"),
            body,
            ArcIcons.Replace);
    }

    /// <summary>
    /// 旧 UI EncodingFixPage.xaml.cs:34-80 的核心行为：枚举 6×6 去对角编码对，逐行展示并一键复制。
    /// </summary>
    private Node BuildCandidateRow(EncodingFixService.EncodingFixCandidate candidate)
    {
        var row = new Div
        {
            Children = new NodeList(),
            Style = "display:flex; align-items:center; gap:8px; width:100%; padding:6px 8px; border:1px solid var(--arc-border); border-radius:6px;",
        };
        row.Children!.Add(new Span(candidate.Pair)
        {
            Style = "font-size:12px; color:var(--arc-text-secondary); white-space:nowrap; min-width:180px;",
        });
        row.Children!.Add(new Span(candidate.Result)
        {
            Style = "font-size:12px; flex:1; word-break:break-word; white-space:pre-wrap;",
        });
        row.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("ArcCopy", "Copy"),
            () => CopyResult(candidate.Result),
            ButtonVariant.Ghost));
        return row;
    }

    private static ScrollViewer BuildScroller(StackPanel rows)
    {
        var scroller = new ScrollViewer
        {
            Children = new NodeList(),
            Style = "flex:1; min-height:0; max-height:360px; overflow:auto;",
        };
        scroller.Children!.Add(rows);
        return scroller;
    }

    private void CopyResult(string value)
    {
        if (string.IsNullOrEmpty(value)) return;

        bool supported;
        try
        {
            supported = Platform.Clipboard.IsSupported;
        }
        catch (Exception)
        {
            supported = false;
        }

        if (!supported)
        {
            ShowClipboardFallback(value);
            return;
        }

        try
        {
            _ = Platform.Clipboard.SetTextAsync(value).ContinueWith(task =>
            {
                if (!task.IsFaulted && task.Result)
                    DeviceState.Shared.Add(ViewHelpers.StatusText("Copied"));
                else
                    ShowClipboardFallback(value);
            }, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            ShowClipboardFallback(value);
            DeviceState.Shared.Add(ViewHelpers.StatusText($"Copy failed: {ex.Message}"));
        }
    }

    /// <summary>
    /// 剪贴板不可用/写入失败时，把结果放到只读 Output 框并明确提示手动选中复制。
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
            return EncodingFixService.Apply(_input, _from, _target);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
