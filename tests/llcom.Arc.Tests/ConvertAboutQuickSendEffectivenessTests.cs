using System.Collections;
using System.Reflection;
using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;
using ArcButton = AwA.Arc.Button;

namespace Llcom.Arc.Tests;

/// <summary>
/// 编码转换、乱码修复、关于页与快捷发送页逐控件有效性回归。
/// 通过反射驱动真实 Build() 生成的控件回调（语言无关），覆盖已修复的复选框标签点击、
/// 剪贴板取消降级，以及四页核心控件的真实状态/持久化链路；不触发原生文件对话框或真实串口。
/// </summary>
[Collection("GlobalAppPath")]
public sealed class ConvertAboutQuickSendEffectivenessTests : IDisposable
{
    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private readonly bool _savedAutoUpdate = Global.setting.autoUpdate;
    private readonly int _savedSelect = Global.setting.quickSendSelect;
    private readonly int _savedEncoding = Global.setting.encoding;
    private readonly string[] _savedNames = Enumerable.Range(0, 10)
        .Select(i => Global.setting.GetQuickListName(i)).ToArray();
    private readonly List<List<ToSendData>> _savedLists = Global.setting.quickSendList
        .Select(l => l.ToList()).ToList();

    public void Dispose()
    {
        Global.setting.autoUpdate = _savedAutoUpdate;
        Global.setting.encoding = _savedEncoding;
        Global.setting.quickSendSelect = _savedSelect;
        for (var i = 0; i < _savedNames.Length; i++)
            Global.setting.SetQuickListName(i, _savedNames[i]);
        Global.setting.EnsureQuickSendLists();
        Global.setting.quickSendList = _savedLists.Select(l => l.ToList()).ToList();
        Global.setting.Save();
        DeviceState.Shared.Clear();
    }

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static Node Build(Component page) => (Node)BuildMethod.Invoke(page, null)!;

    private static T? Prop<T>(object obj, string name) where T : class
        => obj.GetType().GetProperty(name)?.GetValue(obj) as T;

    private static string? StringProp(object obj, string name)
        => obj.GetType().GetProperty(name)?.GetValue(obj) as string;

    private static int IntProp(object obj, string name)
        => Convert.ToInt32(obj.GetType().GetProperty(name)?.GetValue(obj));

    private static bool? BoolProp(object obj, string name)
    {
        var value = obj.GetType().GetProperty(name)?.GetValue(obj);
        return value is bool b ? b : null;
    }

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
                        foreach (var descendant in Walk(nestedNode))
                            yield return descendant;
                }
            }
        }
    }

    private static string CollectText(Node root) => string.Concat(
        Walk(root).OfType<TextNode>().Select(n => StringProp(n, "Text") ?? ""));

    private static ArcButton FindButton(Node root, string label)
        => Walk(root).OfType<ArcButton>()
            .FirstOrDefault(b => Walk(b).OfType<TextNode>()
                .Any(s => StringProp(s, "Text") == label))
            ?? throw new InvalidOperationException($"Button '{label}' not found");

    private static ArcButton FindIconOnlyButton(Node root, string label)
        => Walk(root).OfType<ArcButton>()
            .FirstOrDefault(b => Walk(b).OfType<AwAUI.UI.Icon>()
                .Any(icon => StringProp(icon, "Label") == label))
            ?? throw new InvalidOperationException($"Icon-only button '{label}' not found");

    private static TextBox FindTextBox(Node root, string watermark)
        => Walk(root).OfType<TextBox>()
            .FirstOrDefault(b => StringProp(b, "Watermark") == watermark)
            ?? throw new InvalidOperationException($"TextBox '{watermark}' not found");

    private static TextBox[] FindTextBoxes(Node root, string watermark)
        => Walk(root).OfType<TextBox>()
            .Where(b => StringProp(b, "Watermark") == watermark).ToArray();

    private static void Click(ArcButton button)
    {
        var onClick = Prop<Delegate>(button, "OnClick");
        Assert.NotNull(onClick);
        var args = onClick!.Method.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray();
        onClick.DynamicInvoke(args);
    }

    private static void SetText(TextBox box, string text)
    {
        var changed = Prop<Action<string>>(box, "TextChanged");
        Assert.NotNull(changed);
        changed!(text);
    }

    private static void SetChecked(CheckBox box, bool value)
    {
        var changed = Prop<Delegate>(box, "IsCheckedChanged");
        Assert.NotNull(changed);
        changed!.DynamicInvoke(new object?[] { value });
    }

    private static void SelectCombo(ComboBox combo, int index)
    {
        var changed = Prop<Action<int>>(combo, "SelectedIndexChanged");
        Assert.NotNull(changed);
        changed!(index);
    }

    private static string[] ComboItems(ComboBox combo)
        => Prop<IEnumerable>(combo, "ItemsSource")?.Cast<object?>()
            .Select(o => o?.ToString() ?? "").ToArray() ?? Array.Empty<string>();

    private static string? GetField(object target, string name)
        => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target) as string;

    private static void WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            Thread.Sleep(10);
        }
    }

    private static int CountTextOutsideCheckBoxes(Node root, string label)
    {
        var count = 0;
        void Count(Node node, bool insideCheckBox)
        {
            var inside = insideCheckBox || node is CheckBox;
            if (!inside && node is TextNode text && text.Text == label) count++;
            if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable children) return;
            foreach (var child in children)
                if (child is Node childNode) Count(childNode, inside);
        }
        Count(root, false);
        return count;
    }

    private static string LabelText(CheckBox box) => string.Concat(
        Walk(box).OfType<TextNode>().Select(n => StringProp(n, "Text") ?? ""));

    [Fact]
    public void ConvertPage_ConverterJobsBidirectionalHexCopyAndClearAreEffective()
    {
        var clipboard = new FakeClipboard();
        using var _ = UseClipboard(clipboard);
        Global.setting.encoding = 65001;
        var page = new ConvertPage();

        SetText(FindTextBox(Build(page), L("ArcInput", "Input")), "AB");
        var converters = Walk(Build(page)).OfType<ComboBox>()
            .First(c => ComboItems(c).SequenceEqual(ConversionService.Names));
        SelectCombo(converters, Array.IndexOf(ConversionService.Names.ToArray(), "String to Hex(with space)"));
        Click(FindButton(Build(page), L("EncodingToolsAddJob", "Add a job")));

        var root = Build(page);
        Assert.Equal("41 42", StringProp(FindTextBox(root, L("ArcOutput", "Output")), "Text"));
        SelectCombo(Walk(root).OfType<ComboBox>()
            .First(c => ComboItems(c).SequenceEqual(ConversionService.Names)),
            Array.IndexOf(ConversionService.Names.ToArray(), "Hex to String"));
        Click(FindButton(Build(page), L("EncodingToolsAddJob", "Add a job")));

        root = Build(page);
        Assert.Equal("AB", StringProp(FindTextBox(root, L("ArcOutput", "Output")), "Text"));
        Click(FindButton(root, L("ArcConvert", "Convert")));
        Assert.Equal("AB", StringProp(FindTextBox(Build(page), L("ArcOutput", "Output")), "Text"));

        DeviceState.Shared.Clear();
        Click(FindButton(root, L("ArcCopy", "Copy")));
        Assert.Equal(new[] { "AB" }, clipboard.SetTextCalls);
        WaitFor(() => DeviceState.Shared.Entries.Any(
            e => e.Contains(L("ArcStatusCopied", "Copied"), StringComparison.Ordinal)));
        Assert.Contains(DeviceState.Shared.Entries,
            e => e.Contains(L("ArcStatusCopied", "Copied"), StringComparison.Ordinal));

        Click(FindButton(Build(page), L("EncodingToolsDeleteJob", "Remove Last one")));
        root = Build(page);
        Assert.Equal("41 42", StringProp(FindTextBox(root, L("ArcOutput", "Output")), "Text"));

        // 清空输入：输出随之清空，Copy 空结果不写剪贴板。
        SetText(FindTextBox(root, L("ArcInput", "Input")), "");
        root = Build(page);
        Assert.Equal("", StringProp(FindTextBox(root, L("ArcOutput", "Output")), "Text"));
        Click(FindButton(root, L("ArcCopy", "Copy")));
        Assert.Single(clipboard.SetTextCalls);
    }

    [Fact]
    public void EncodingFixPage_SourceTargetConvertAndCopyAreEffective()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var clipboard = new FakeClipboard();
        using var _ = UseClipboard(clipboard);
        var original = "中文测试";
        var garbled = Encoding.GetEncoding("iso-8859-1")
            .GetString(Encoding.GetEncoding("GBK").GetBytes(original));
        var page = new EncodingFixPage();

        SetText(Walk(Build(page)).OfType<TextBox>().First(b => b.AcceptsReturn && !b.IsReadOnly), garbled);
        var root = Build(page);
        var candidates = EncodingFixService.BuildCandidates(garbled);
        Assert.NotEmpty(candidates);
        Assert.Contains(candidates.Single(c => c.From == "iso-8859-1" && c.Target == "GBK").Pair,
            CollectText(root), StringComparison.Ordinal);

        var combos = Walk(root).OfType<ComboBox>().ToArray();
        Assert.Equal(2, combos.Length);
        SelectCombo(combos[0], Array.IndexOf(EncodingFixService.Encodings.ToArray(), "iso-8859-1"));
        SelectCombo(combos[1], Array.IndexOf(EncodingFixService.Encodings.ToArray(), "GBK"));

        root = Build(page);
        var output = Walk(root).OfType<TextBox>().Single(b => b.IsReadOnly);
        Assert.Equal(original, output.Text);
        Click(FindButton(root, L("ArcConvert", "Convert")));
        Assert.Equal(original, Walk(Build(page)).OfType<TextBox>().Single(b => b.IsReadOnly).Text);

        var copyLabel = L("ArcCopy", "Copy");
        var copyButtons = Walk(root).OfType<ArcButton>()
            .Where(b => Walk(b).OfType<TextNode>().Any(s => StringProp(s, "Text") == copyLabel)).ToArray();
        Assert.Equal(candidates.Count + 1, copyButtons.Length);
        Click(copyButtons[^1]); // 单次转换区复制
        Assert.Equal(original, clipboard.SetTextCalls[^1]);
        Click(copyButtons[0]); // 首个候选行复制
        Assert.Equal(candidates[0].Result, clipboard.SetTextCalls[^1]);

        SetText(Walk(Build(page)).OfType<TextBox>().First(b => b.AcceptsReturn && !b.IsReadOnly), "");
        root = Build(page);
        Assert.Equal("", Walk(root).OfType<TextBox>().Single(b => b.IsReadOnly).Text);
        Assert.Single(Walk(root).OfType<ArcButton>(),
            b => Walk(b).OfType<TextNode>().Any(s => StringProp(s, "Text") == copyLabel));
    }

    [Fact]
    public void EncodingFixPage_CopyCanceledTask_FallsBackWithoutCopiedStatus()
    {
        var clipboard = new FakeClipboard
        {
            SetText = _ => Task.FromCanceled<bool>(new CancellationToken(true)),
        };
        using var _ = UseClipboard(clipboard);
        var page = new EncodingFixPage();
        SetText(Walk(Build(page)).OfType<TextBox>().First(b => b.AcceptsReturn && !b.IsReadOnly), "AB");
        var root = Build(page);
        var expected = Walk(root).OfType<TextBox>().Single(b => b.IsReadOnly).Text;
        Assert.False(string.IsNullOrEmpty(expected));

        DeviceState.Shared.Clear();
        var copyButtons = Walk(root).OfType<ArcButton>()
            .Where(b => Walk(b).OfType<TextNode>()
                .Any(s => StringProp(s, "Text") == L("ArcCopy", "Copy"))).ToArray();
        Click(copyButtons[^1]);
        WaitFor(() => !string.IsNullOrEmpty(GetField(page, "_notice")));

        Assert.Contains(L("ArcClipboardUnavailable", "Clipboard unavailable"), GetField(page, "_notice")!);
        Assert.Equal(expected, GetField(page, "_fallbackOutput"));
        Assert.DoesNotContain(DeviceState.Shared.Entries,
            e => e.Contains(L("ArcStatusCopied", "Copied"), StringComparison.Ordinal));
    }

    [Fact]
    public void AboutPage_AutoUpdateLabelIsInsideCheckBoxAndTogglePersists()
    {
        var original = Global.setting.autoUpdate;
        var page = new AboutPage();
        var root = Build(page);
        var label = L("AboutAutoUpdate", "Auto update");

        var check = Assert.Single(Walk(root).OfType<CheckBox>());
        Assert.Equal(label, LabelText(check));
        Assert.Equal(0, CountTextOutsideCheckBoxes(root, label));
        Assert.Equal(original, BoolProp(check, "DefaultIsChecked"));

        SetChecked(check, !original);
        Assert.Equal(!original, Global.setting.autoUpdate);
        Assert.Contains($"\"autoUpdate\": {(!original).ToString().ToLowerInvariant()}",
            File.ReadAllText(Path.Combine(Global.ProfilePath, "settings.json")), StringComparison.Ordinal);
        Assert.Equal(!original, BoolProp(Assert.Single(Walk(Build(page)).OfType<CheckBox>()), "DefaultIsChecked"));

        // 版本号取真实程序集版本；链接与更新检查按钮均有真实回调，不做无行为的占位按钮。
        var text = CollectText(Build(page));
        Assert.Contains($"{L("AboutVersion", "Version")}: {typeof(AboutPage).Assembly.GetName().Version}",
            text, StringComparison.Ordinal);
        Assert.Contains("https://llcom.papapoi.com/", text, StringComparison.Ordinal);
        foreach (var buttonLabel in new[]
                 {
                     L("AboutCheckUpdate", "Check for updates"),
                     L("AboutOfficialSite", "Official website"),
                     L("AboutGitHubButton", "Open GitHub"),
                     L("AboutFeedBackButton", "Feedback"),
                     L("LuaApiReference", "Lua API"),
                 })
            Assert.NotNull(Prop<Delegate>(FindButton(Build(page), buttonLabel), "OnClick"));
    }

    [Fact]
    public void QuickSendPage_HexLabelIsInsideCheckBoxAndTogglePersists()
    {
        var setting = Global.setting;
        setting.quickSendSelect = 0;
        setting.quickSendList[0] = new List<ToSendData>
        {
            new() { id = 1, commit = "A", text = "AA", hex = false },
        };
        var page = new QuickSendPage();
        var root = Build(page);
        var label = L("ArcHexSend", "Hex");

        var check = Assert.Single(Walk(root).OfType<CheckBox>());
        Assert.Equal(label, LabelText(check));
        Assert.Equal(0, CountTextOutsideCheckBoxes(root, label));
        Assert.False(BoolProp(check, "DefaultIsChecked"));

        SetChecked(check, true);
        Assert.True(setting.quickSend[0].hex);
        Assert.Contains("\"hex\": true",
            File.ReadAllText(Path.Combine(Global.ProfilePath, "settings.json")), StringComparison.Ordinal);
        Assert.True(BoolProp(Assert.Single(Walk(Build(page)).OfType<CheckBox>()), "DefaultIsChecked"));

        // 逐项发送、排序、文件导入导出/SSCOM 导入与接收脚本下拉均绑定真实回调。
        root = Build(page);
        foreach (var action in new[]
                 {
                     L("ArcSendAction", "Send"),
                     L("ArcMoveUp", "Move up"),
                     L("ArcMoveDown", "Move down"),
                     L("ArcDelete", "Delete"),
                 })
            Assert.NotNull(Prop<Delegate>(FindButton(root, action), "OnClick"));
        foreach (var action in new[]
                 {
                     L("QuickSendImport", "Import"),
                     L("QuickSendExport", "Export"),
                     L("QuickSendImportSSCOM", "Import SSCOM"),
                 })
            Assert.NotNull(Prop<Delegate>(FindIconOnlyButton(root, action), "OnClick"));
    }

    [Fact]
    public void QuickSendPage_AddRenamePayloadReorderDeleteRemoveLastClearAndListNameAreEffective()
    {
        var setting = Global.setting;
        setting.quickSendSelect = 0;
        setting.quickSendList[0] = new List<ToSendData>
        {
            new() { id = 1, commit = "A", text = "1" },
            new() { id = 2, commit = "B", text = "2" },
            new() { id = 3, commit = "C", text = "3" },
        };
        var page = new QuickSendPage();

        Click(FindButton(Build(page), L("ArcAdd", "Add")));
        Assert.Equal(new[] { "A", "B", "C", "Item 4" }, setting.quickSend.Select(i => i.commit));

        var root = Build(page);
        SetText(FindTextBoxes(root, L("ArcName", "Button name"))[^1], "Renamed");
        SetText(FindTextBoxes(root, L("ArcPayload", "Payload"))[^1], "DE AD");
        Assert.Equal("Renamed", setting.quickSend[3].commit);
        Assert.Equal("DE AD", setting.quickSend[3].text);

        // 用最后一个 Move up 按钮上移 Renamed。
        var upButtons = FindButtons(Build(page), L("ArcMoveUp", "Move up"));
        Click(upButtons[^1]);
        Assert.Equal(new[] { "A", "B", "Renamed", "C" }, setting.quickSend.Select(i => i.commit));

        var downButtons = FindButtons(Build(page), L("ArcMoveDown", "Move down"));
        Click(downButtons[0]);
        Assert.Equal(new[] { "B", "A", "Renamed", "C" }, setting.quickSend.Select(i => i.commit));

        Click(FindButtons(Build(page), L("ArcDelete", "Delete"))[0]);
        Assert.Equal(new[] { "A", "Renamed", "C" }, setting.quickSend.Select(i => i.commit));
        Assert.Equal(new[] { 1, 2, 3 }, setting.quickSend.Select(i => i.id));

        Click(FindButton(Build(page), L("QuickSendRemoveLast", "Remove last one")));
        Assert.Equal(new[] { "A", "Renamed" }, setting.quickSend.Select(i => i.commit));

        Click(FindButton(Build(page), L("ArcClear", "Clear")));
        SetText(FindTextBox(Build(page), "YES"), "no");
        Click(FindButton(Build(page), L("InputDialogConfirm", "OK")));
        Assert.Equal(2, setting.quickSend.Count);

        Click(FindButton(Build(page), L("ArcClear", "Clear")));
        SetText(FindTextBox(Build(page), "YES"), "YES");
        Click(FindButton(Build(page), L("InputDialogConfirm", "OK")));
        Assert.Empty(setting.quickSend);

        SetText(FindTextBox(Build(page), L("ArcListName", "List name")), "MyQuickList");
        Assert.Equal("MyQuickList", setting.GetQuickListName(0));
        var listCombo = Walk(Build(page)).OfType<ComboBox>()
            .First(c => ComboItems(c).Length == 10);
        Assert.Contains("MyQuickList", ComboItems(listCombo));
        SelectCombo(listCombo, 2);
        Assert.Equal(2, setting.quickSendSelect);
    }

    [Fact]
    public void QuickSendPage_RecvScriptBindingAndFirstRunExamplesAreVisible()
    {
        var setting = Global.setting;
        setting.quickSendSelect = 0;
        var scriptName = "qs-effective-" + Guid.NewGuid().ToString("N");
        var scriptDir = Path.Combine(Global.ProfilePath, QuickSendReceiveScriptService.ScriptPath);
        Directory.CreateDirectory(scriptDir);
        var scriptPath = Path.Combine(scriptDir, scriptName + ".lua");
        File.WriteAllText(scriptPath, "return uartData");
        try
        {
            setting.quickSendList[0] = new List<ToSendData>
            {
                new() { id = 1, commit = "A", text = "AA", recvScriptPath = "" },
            };
            var page = new QuickSendPage();
            var combo = Walk(Build(page)).OfType<ComboBox>()
                .First(c => ComboItems(c).Contains("default", StringComparer.Ordinal));
            var candidates = ComboItems(combo);
            SelectCombo(combo, Array.IndexOf(candidates, scriptName));
            Assert.Equal(scriptName, setting.quickSend[0].recvScriptPath);
            Assert.Equal(Array.IndexOf(candidates, scriptName),
                IntProp(Walk(Build(page)).OfType<ComboBox>()
                    .First(c => ComboItems(c).Contains("default", StringComparer.Ordinal)),
                    "DefaultSelectedIndex"));

            var freshPath = Path.Combine(Path.GetTempPath(), $"llcom-first-run-{Guid.NewGuid():N}.json");
            try
            {
                var fresh = Settings.LoadFrom(freshPath);
                Assert.Equal(6, fresh.quickSendList[0].Count);
                setting.quickSendList[0] = fresh.quickSendList[0].ToList();
                var root = Build(new QuickSendPage());
                Assert.Equal(6, FindTextBoxes(root, L("ArcName", "Button name")).Length);
                var payloads = FindTextBoxes(root, L("ArcPayload", "Payload"))
                    .Select(t => t.Text ?? "").ToArray();
                Assert.Contains("example string", payloads);
                Assert.Contains("aa 01 02 0d 0a", payloads);
            }
            finally
            {
                foreach (var path in new[] { freshPath, Settings.GetBackupPath(freshPath) })
                    try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }
        finally
        {
            try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
        }
    }

    [Fact]
    public void QuickSendStore_JsonRoundTripAndSscomImportAreReal()
    {
        var items = new List<ToSendData>
        {
            new() { id = 1, commit = "Hex", text = "AA 01", hex = true,
                recvScriptPath = "default", recvScriptPara = "P1" },
        };
        var reloaded = QuickSendStore.ImportJson(QuickSendStore.ExportJson(items));
        Assert.Single(reloaded);
        Assert.Equal("Hex", reloaded[0].commit);
        Assert.Equal("AA 01", reloaded[0].text);
        Assert.True(reloaded[0].hex);
        Assert.Equal("default", reloaded[0].recvScriptPath);
        Assert.Equal("P1", reloaded[0].recvScriptPara);

        var iniPath = Path.Combine(Path.GetTempPath(), $"llcom-sscom-{Guid.NewGuid():N}.ini");
        try
        {
            File.WriteAllLines(iniPath, new[]
            {
                "N100=1,SendHex",
                "H,AA 01",
                "N101=1,SendText",
                "T,hello",
            }, Encoding.GetEncoding("GB2312"));
            var imported = QuickSendStore.ImportSscom(iniPath);
            Assert.Equal(2, imported.Count);
            Assert.Equal(new[] { "SendHex", "SendText" }, imported.Select(i => i.commit));
            Assert.Equal(new[] { true, false }, imported.Select(i => i.hex));
            Assert.Equal(new[] { "AA 01", "hello" }, imported.Select(i => i.text));
        }
        finally
        {
            try { if (File.Exists(iniPath)) File.Delete(iniPath); } catch { }
        }
    }

    private static ArcButton[] FindButtons(Node root, string label)
        => Walk(root).OfType<ArcButton>()
            .Where(b => Walk(b).OfType<TextNode>().Any(s => StringProp(s, "Text") == label))
            .ToArray();

    /// <summary>替换 PlatformServices.Detached 的后端工厂，使复制行为可在无头测试中验证。</summary>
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
