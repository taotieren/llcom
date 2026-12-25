using System.Collections;
using System.Reflection;
using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Views;
using Xunit;
using ArcButton = AwA.Arc.Button;

namespace Llcom.Arc.Tests;

/// <summary>
/// 编码转换工具的多步任务流水线测试：服务层文本/字节链式执行，以及
/// ConvertPage 的添加任务/删除任务/任务列表交互（通过反射驱动真实控件回调，语言无关）。
/// </summary>
public sealed class ConvertPipelineTests
{
    private static readonly Encoding Utf8 = Encoding.UTF8;
    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build",
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static int NameIndex(string name) => Array.IndexOf(ConversionService.Names.ToArray(), name);

    private static Node Build(ConvertPage page) => (Node)BuildMethod.Invoke(page, null)!;

    private static T? Prop<T>(object obj, string name) where T : class
        => obj.GetType().GetProperty(name)?.GetValue(obj) as T;

    private static string? StringProp(object obj, string name)
        => obj.GetType().GetProperty(name)?.GetValue(obj) as string;

    private static string StyleOf(object obj)
        => obj.GetType().GetProperty("Style")?.GetValue(obj)?.ToString() ?? "";

    private static IEnumerable<Node> Walk(Node node)
    {
        yield return node;
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable children)
            yield break;
        foreach (var child in children)
        {
            if (child is Node childNode)
            {
                foreach (var descendant in Walk(childNode))
                    yield return descendant;
            }
            else if (child is IEnumerable nested && child is not string)
            {
                foreach (var item in nested)
                {
                    if (item is Node nestedNode)
                    {
                        foreach (var descendant in Walk(nestedNode))
                            yield return descendant;
                    }
                }
            }
        }
    }

    private static ComboBox FindConverter(Node root)
        => Walk(root).OfType<ComboBox>()
            .First(c => Prop<IEnumerable>(c, "ItemsSource")?.Cast<object?>().SequenceEqual(ConversionService.Names) == true);

    private static ListBox FindJobs(Node root)
        => Walk(root).OfType<ListBox>().First();

    private static TextBox FindTextBox(Node root, string watermark)
        => Walk(root).OfType<TextBox>()
            .FirstOrDefault(b => StringProp(b, "Watermark") == watermark)
            ?? throw new InvalidOperationException($"TextBox '{watermark}' not found");

    private static ArcButton FindButton(Node root, string label)
        => Walk(root).OfType<ArcButton>()
            .FirstOrDefault(b => Walk(b).OfType<TextNode>()
                .Any(s => StringProp(s, "Text") == label))
            ?? throw new InvalidOperationException($"Button '{label}' not found");

    private static void SelectConverter(ComboBox combo, int index)
    {
        var changed = Prop<Action<int>>(combo, "SelectedIndexChanged");
        Assert.NotNull(changed);
        changed!(index);
    }

    private static void SetInput(TextBox box, string text)
    {
        var changed = Prop<Action<string>>(box, "TextChanged");
        Assert.NotNull(changed);
        changed!(text);
    }

    private static void Click(ArcButton button)
    {
        var onClick = Prop<Delegate>(button, "OnClick");
        Assert.NotNull(onClick);
        var args = onClick!.Method.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray();
        onClick.DynamicInvoke(args);
    }

    private static string[] JobNames(ListBox list)
        => Prop<IEnumerable>(list, "ItemsSource")?.Cast<object?>().Select(o => o?.ToString() ?? "").ToArray()
            ?? Array.Empty<string>();

    [Fact]
    public void ApplyPipeline_EmptyJobsReturnsInput()
    {
        Assert.Equal("AB", ConversionService.ApplyPipeline(Array.Empty<string>(), "AB", Utf8));
        Assert.Equal(new byte[] { 0x41, 0x42 },
            ConversionService.ApplyPipeline(Array.Empty<string>(), new byte[] { 0x41, 0x42 }, Utf8));
    }

    public static IEnumerable<object[]> SingleConverterNames =>
        ConversionService.Names.Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(SingleConverterNames))]
    public void ApplyPipeline_SingleJobMatchesApply(string name)
    {
        Assert.Equal(
            ConversionService.Apply(name, "AB 12", Utf8),
            ConversionService.ApplyPipeline(new[] { name }, "AB 12", Utf8));
    }

    [Fact]
    public void ApplyPipeline_ChainsHexThenBase64InOrder()
    {
        var jobs = new[] { "String to Hex(with space)", "String to Base64" };
        Assert.Equal("NDEgNDI=", ConversionService.ApplyPipeline(jobs, "AB", Utf8));
        Assert.Equal("NDE0Mg==",
            ConversionService.ApplyPipeline(new[] { "String to Hex(without space)", "String to Base64" }, "AB", Utf8));
    }

    [Fact]
    public void ApplyPipeline_OrderIsSignificant()
    {
        var hexThenBase64 = new[] { "String to Hex(without space)", "String to Base64" };
        var base64ThenHex = new[] { "String to Base64", "String to Hex(without space)" };
        Assert.Equal("NDE0Mg==", ConversionService.ApplyPipeline(hexThenBase64, "AB", Utf8));
        Assert.Equal("5155493D", ConversionService.ApplyPipeline(base64ThenHex, "AB", Utf8));
    }

    [Fact]
    public void ApplyPipeline_PreservesNonUtf8BytesBetweenSteps()
    {
        var jobs = new[] { "Hex to String", "String to Base64" };
        Assert.Equal("/wA=", ConversionService.ApplyPipeline(jobs, "FF 00", Utf8));
        var bytes = ConversionService.ApplyPipeline(jobs, Encoding.UTF8.GetBytes("FF 00"), Utf8);
        Assert.Equal("/wA=", Utf8.GetString(bytes));
    }

    [Fact]
    public void ApplyPipeline_UnknownJobPassesThrough()
    {
        Assert.Equal("AB", ConversionService.ApplyPipeline(new[] { "Unknown converter" }, "AB", Utf8));
    }

    [Fact]
    public void ApplyPipeline_InvalidBase64Throws()
    {
        Assert.Throws<FormatException>(() =>
            ConversionService.ApplyPipeline(new[] { "Base64 to String" }, "not-base64!", Utf8));
    }

    [Fact]
    public void ConvertPage_AddJobBuildsChainAndDeleteJobRemovesLast()
    {
        var page = new ConvertPage();
        var input = FindTextBox(Build(page), L("ArcInput", "Input"));
        SetInput(input, "AB");

        var root = Build(page);
        SelectConverter(FindConverter(root), NameIndex("String to Hex(with space)"));
        Click(FindButton(Build(page), L("EncodingToolsAddJob", "Add a job")));

        root = Build(page);
        Assert.Equal(new[] { "String to Hex(with space)" }, JobNames(FindJobs(root)));
        Assert.Equal("41 42", StringProp(FindTextBox(root, L("ArcOutput", "Output")), "Text"));

        SelectConverter(FindConverter(root), NameIndex("String to Base64"));
        Click(FindButton(Build(page), L("EncodingToolsAddJob", "Add a job")));

        root = Build(page);
        Assert.Equal(new[] { "String to Hex(with space)", "String to Base64" }, JobNames(FindJobs(root)));
        Assert.Equal("NDEgNDI=", StringProp(FindTextBox(root, L("ArcOutput", "Output")), "Text"));

        Click(FindButton(root, L("EncodingToolsDeleteJob", "Remove Last one")));
        root = Build(page);
        Assert.Equal(new[] { "String to Hex(with space)" }, JobNames(FindJobs(root)));
        Assert.Equal("41 42", StringProp(FindTextBox(root, L("ArcOutput", "Output")), "Text"));

        Click(FindButton(root, L("EncodingToolsDeleteJob", "Remove Last one")));
        root = Build(page);
        Assert.Empty(JobNames(FindJobs(root)));
        // No jobs: single conversion of the selected converter ("String to Base64") stays active.
        Assert.Equal("QUI=", StringProp(FindTextBox(root, L("ArcOutput", "Output")), "Text"));
        Assert.NotNull(FindButton(root, L("ArcConvert", "Convert")));
    }

    [Fact]
    public void ConvertPage_MultiLineTextBoxesHaveBoundedHeightAndScroll()
    {
        var root = Build(new ConvertPage());
        var boxes = new[] { FindTextBox(root, L("ArcInput", "Input")), FindTextBox(root, L("ArcOutput", "Output")) };
        foreach (var box in boxes)
        {
            Assert.True(box.AcceptsReturn);
            var style = StyleOf(box);
            Assert.Contains("height:76px", style);
            Assert.Contains("--aw-textarea-height:76px", style);
            Assert.Contains("overflow:auto", style);
            Assert.Contains("align-items:flex-start", style);
            Assert.Contains("align-self:stretch", style);
        }
    }

    [Fact]
    public void ConvertPage_DeleteJobWhenEmptyIsNoOp()
    {
        var page = new ConvertPage();
        var root = Build(page);
        Click(FindButton(root, L("EncodingToolsDeleteJob", "Remove Last one")));
        Assert.Empty(JobNames(FindJobs(Build(page))));
    }

    [Fact]
    public void ConvertPage_InputChangeRecomputesPipeline()
    {
        var page = new ConvertPage();
        var root = Build(page);
        SelectConverter(FindConverter(root), NameIndex("String to Hex(with space)"));
        Click(FindButton(Build(page), L("EncodingToolsAddJob", "Add a job")));
        root = Build(page);
        SelectConverter(FindConverter(root), NameIndex("String to Base64"));
        Click(FindButton(Build(page), L("EncodingToolsAddJob", "Add a job")));

        SetInput(FindTextBox(Build(page), L("ArcInput", "Input")), "HI");
        Assert.Equal("NDggNDk=", StringProp(FindTextBox(Build(page), L("ArcOutput", "Output")), "Text"));
    }

    [Fact]
    public void ConvertPage_Copy_UnsupportedClipboard_ShowsFallbackNoticeWithoutCopiedStatus()
    {
        var clipboard = new FakeClipboard { Supported = false };
        using var _ = UseClipboard(clipboard);
        var page = new ConvertPage();
        var root = Build(page);
        SelectConverter(FindConverter(root), NameIndex("String to Hex(with space)"));
        SetInput(FindTextBox(Build(page), L("ArcInput", "Input")), "AB");
        root = Build(page);
        Assert.Equal("41 42", StringProp(FindTextBox(root, L("ArcOutput", "Output")), "Text"));

        DeviceState.Shared.Clear();
        Click(FindButton(root, L("ArcCopy", "Copy")));

        Assert.Empty(clipboard.SetTextCalls);
        Assert.Contains(L("ArcClipboardUnavailable", "Clipboard unavailable"), CollectText(Build(page)));
        Assert.Equal("41 42", StringProp(FindTextBox(Build(page), L("ArcOutput", "Output")), "Text"));
        Assert.DoesNotContain(DeviceState.Shared.Entries, e => e.Contains("Copied", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void ConvertPage_Copy_ChecksAsyncResultBeforeShowingCopied(bool asyncResult, bool expectCopied)
    {
        var clipboard = new FakeClipboard
        {
            Supported = true,
            SetText = _ => Task.FromResult(asyncResult),
        };
        using var _ = UseClipboard(clipboard);
        var page = new ConvertPage();
        var root = Build(page);
        SelectConverter(FindConverter(root), NameIndex("String to Hex(with space)"));
        SetInput(FindTextBox(Build(page), L("ArcInput", "Input")), "AB");
        root = Build(page);

        DeviceState.Shared.Clear();
        Click(FindButton(root, L("ArcCopy", "Copy")));
        WaitForClipboardCallback(page);

        Assert.Equal(new[] { "41 42" }, clipboard.SetTextCalls);
        Assert.Equal(expectCopied,
            DeviceState.Shared.Entries.Any(e => e.Contains("Copied", StringComparison.Ordinal)));
        Assert.Equal(expectCopied,
            !CollectText(Build(page)).Contains(L("ArcClipboardUnavailable", "Clipboard unavailable"), StringComparison.Ordinal));
    }

    [Fact]
    public void ConvertPage_Copy_AsyncFault_ShowsFallbackWithoutCopiedStatus()
    {
        var clipboard = new FakeClipboard
        {
            Supported = true,
            SetText = _ => Task.FromException<bool>(new InvalidOperationException("clipboard broken")),
        };
        using var _ = UseClipboard(clipboard);
        var page = new ConvertPage();
        var root = Build(page);
        SelectConverter(FindConverter(root), NameIndex("String to Hex(with space)"));
        SetInput(FindTextBox(Build(page), L("ArcInput", "Input")), "AB");
        root = Build(page);

        DeviceState.Shared.Clear();
        Click(FindButton(root, L("ArcCopy", "Copy")));
        WaitForClipboardCallback(page);

        Assert.Equal(new[] { "41 42" }, clipboard.SetTextCalls);
        Assert.DoesNotContain(DeviceState.Shared.Entries, e => e.Contains("Copied", StringComparison.Ordinal));
        Assert.Contains(L("ArcClipboardUnavailable", "Clipboard unavailable"), CollectText(Build(page)));
    }

    private static void WaitForClipboardCallback(ConvertPage page)
    {
        // ContinueWith 在 TaskScheduler.Default 上执行，等待其落地（Copied 状态或降级提示）再断言。
        var noticeField = typeof(ConvertPage).GetField("_notice", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (DeviceState.Shared.Entries.Count > 0
                || !string.IsNullOrEmpty(noticeField.GetValue(page) as string)) return;
            Thread.Sleep(10);
        }
    }

    private static string CollectText(Node root)
    {
        var sb = new StringBuilder();
        foreach (var node in Walk(root))
        {
            var text = node.GetType().GetProperty("Text")?.GetValue(node) as string;
            if (!string.IsNullOrEmpty(text)) sb.AppendLine(text);
        }
        return sb.ToString();
    }

    /// <summary>替换 PlatformServices.Detached 的后端工厂，使复制行为可在无头测试中确定性验证。</summary>
    private static IDisposable UseClipboard(Clipboard clipboard)
    {
        var services = PlatformServices.Detached;
        var field = typeof(PlatformServices).GetField("_platform",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var original = field.GetValue(services);
        field.SetValue(services, (Func<PlatformBackend>)(() => new FakeBackend(clipboard)));
        return new RestorePlatformBackend(field, services, original);
    }

    private sealed class RestorePlatformBackend(FieldInfo field, object services, object? original) : IDisposable
    {
        public void Dispose() => field.SetValue(services, original);
    }

    private sealed class FakeBackend(Clipboard clipboard) : PlatformBackend
    {
        public override string Name => "test";
        public override AwAUI.Threading.IDispatcher Dispatcher => null!;
        public override WindowImpl CreateWindow(WindowOptions options) => null!;
        public override void Run() { }
        public override void Exit() { }
        public override Clipboard Clipboard { get; } = clipboard;
    }

    private sealed class FakeClipboard : Clipboard
    {
        public bool Supported { get; set; } = true;
        public Func<string, Task<bool>>? SetText { get; set; }
        public List<string> SetTextCalls { get; } = new();
        public override bool IsSupported => Supported;
        public override Task<string?> GetTextAsync() => Task.FromResult<string?>(null);
        public override Task<bool> SetTextAsync(string text)
        {
            SetTextCalls.Add(text);
            return SetText?.Invoke(text) ?? Task.FromResult(true);
        }
    }
}
