using System.Collections;
using System.Reflection;
using AwA.Arc;
using AwAUI.Controls;
using ArcButton = AwA.Arc.Button;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 快捷发送页列表选择、清空确认、删除末项与接收脚本下拉的行为测试。
/// 通过反射驱动真实 Build() 生成的控件回调，避免依赖桌面渲染后端。
/// </summary>
public sealed class QuickSendListTests : IDisposable
{
    private readonly int _savedSelect = Global.setting.quickSendSelect;
    private readonly string[] _savedNames = Enumerable.Range(0, 10)
        .Select(i => Global.setting.GetQuickListName(i)).ToArray();
    private readonly List<List<ToSendData>> _savedLists = Global.setting.quickSendList
        .Select(l => l.ToList()).ToList();
    private readonly List<string> _tempScripts = new();

    public void Dispose()
    {
        Global.setting.quickSendSelect = _savedSelect;
        for (var i = 0; i < _savedNames.Length; i++)
            Global.setting.SetQuickListName(i, _savedNames[i]);
        Global.setting.EnsureQuickSendLists();
        Global.setting.quickSendList = _savedLists.Select(l => l.ToList()).ToList();
        foreach (var path in _tempScripts)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build",
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static Node Build(QuickSendPage page) => (Node)BuildMethod.Invoke(page, null)!;

    private static T? Prop<T>(object obj, string name) where T : class
        => obj.GetType().GetProperty(name)?.GetValue(obj) as T;

    private static int IntProp(object obj, string name)
        => Convert.ToInt32(obj.GetType().GetProperty(name)?.GetValue(obj));

    private static string? StringProp(object obj, string name)
        => obj.GetType().GetProperty(name)?.GetValue(obj) as string;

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

    private static ComboBox FindListCombo(Node root)
    {
        foreach (var combo in Walk(root).OfType<ComboBox>())
        {
            var items = Prop<IEnumerable>(combo, "ItemsSource")?.Cast<object?>().ToArray();
            if (items?.Length == 10 && items[0] is string)
                return combo;
        }
        throw new InvalidOperationException("Quick send list combo not found");
    }

    private static ComboBox[] FindRecvScriptCombos(Node root)
        => Walk(root).OfType<ComboBox>()
            .Where(c => Prop<IEnumerable>(c, "ItemsSource")?.Cast<object?>()
                .Any(o => Equals(o?.ToString(), "default")) == true)
            .ToArray();

    private static TextBox[] TextBoxes(Node root) => Walk(root).OfType<TextBox>().ToArray();

    private static TextBox FindTextBox(Node root, string watermark)
        => TextBoxes(root)
            .FirstOrDefault(b => StringProp(b, "Watermark") == watermark)
            ?? throw new InvalidOperationException($"TextBox '{watermark}' not found");

    private static ArcButton FindButton(Node root, string label)
        => Walk(root).OfType<ArcButton>()
            .FirstOrDefault(b => Walk(b).OfType<TextNode>()
                .Any(s => StringProp(s, "Text") == label))
            ?? throw new InvalidOperationException($"Button '{label}' not found");

    private static void SelectCombo(ComboBox combo, int index)
    {
        var changed = Prop<Action<int>>(combo, "SelectedIndexChanged");
        Assert.NotNull(changed);
        changed!(index);
    }

    private static void SetText(TextBox box, string text)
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

    private static void SeedList(int index, params string[] commits)
    {
        var setting = Global.setting;
        setting.EnsureQuickSendLists();
        setting.quickSendList[index] = commits.Select((commit, i) => new ToSendData
        {
            id = i + 1,
            commit = commit,
            text = $"payload-{index}-{i}",
            hex = false,
        }).ToList();
    }

    [Fact]
    public void Build_RestoresListIndexAndShowsMatchingList()
    {
        var setting = Global.setting;
        SeedList(0, "ZeroOnly");
        SeedList(3, "ThreeOnly");
        setting.SetQuickListName(3, "Custom Three");
        setting.quickSendSelect = 3;

        var page = new QuickSendPage();
        var root = Build(page);

        Assert.Equal(3, setting.quickSendSelect);
        Assert.Equal(3, IntProp(FindListCombo(root), "DefaultSelectedIndex"));
        var boxes = TextBoxes(root);
        Assert.Equal("Custom Three", StringProp(boxes[0], "Text"));
        Assert.Equal("ThreeOnly", StringProp(boxes[1], "Text"));
    }

    [Fact]
    public void SelectingList_PersistsQuickSendSelectAndSwitchesData()
    {
        var setting = Global.setting;
        SeedList(0, "ZeroOnly");
        SeedList(5, "FiveOnly");
        setting.quickSendSelect = 0;

        var page = new QuickSendPage();
        SelectCombo(FindListCombo(Build(page)), 5);

        Assert.Equal(5, setting.quickSendSelect);
        var rebuilt = Build(page);
        Assert.Equal(5, IntProp(FindListCombo(rebuilt), "DefaultSelectedIndex"));
        var boxes = TextBoxes(rebuilt);
        Assert.Equal(setting.GetQuickListName(5), StringProp(boxes[0], "Text"));
        Assert.Equal("FiveOnly", StringProp(boxes[1], "Text"));
    }

    [Fact]
    public void Clear_RequiresYesConfirmationAndCancelKeepsItems()
    {
        var setting = Global.setting;
        setting.quickSendSelect = 2;
        SeedList(2, "A", "B");
        SeedList(0, "Untouched");

        var page = new QuickSendPage();
        Click(FindButton(Build(page), L("ArcClear", "Clear")));

        Assert.Equal(2, setting.quickSend.Count);
        var confirm = Build(page);
        SetText(FindTextBox(confirm, "YES"), "no");
        Click(FindButton(confirm, L("InputDialogConfirm", "OK")));
        Assert.Equal(2, setting.quickSend.Count);

        var stillPending = Build(page);
        Click(FindButton(stillPending, L("InputDialogCancel", "Cancel")));
        Assert.Equal(2, setting.quickSend.Count);
        Assert.DoesNotContain(Walk(Build(page)).OfType<TextBox>(), t => StringProp(t, "Watermark") == "YES");

        Click(FindButton(Build(page), L("ArcClear", "Clear")));
        var ready = Build(page);
        SetText(FindTextBox(ready, "YES"), "YES");
        Click(FindButton(ready, L("InputDialogConfirm", "OK")));

        Assert.Empty(setting.quickSend);
        Assert.Single(setting.quickSendList[0]);
    }

    [Fact]
    public void RemoveLast_RemovesOnlyLastItemAndIsSafeWhenEmpty()
    {
        var setting = Global.setting;
        setting.quickSendSelect = 0;
        SeedList(0, "A", "B", "C");

        var page = new QuickSendPage();
        Click(FindButton(Build(page), L("QuickSendRemoveLast", "Remove last one")));
        Assert.Equal(new[] { "A", "B" }, Global.setting.quickSend.Select(i => i.commit));

        Click(FindButton(Build(page), L("QuickSendRemoveLast", "Remove last one")));
        Click(FindButton(Build(page), L("QuickSendRemoveLast", "Remove last one")));
        Assert.Empty(Global.setting.quickSend);

        Click(FindButton(Build(page), L("QuickSendRemoveLast", "Remove last one")));
        Assert.Empty(Global.setting.quickSend);
    }

    [Fact]
    public void RecvScript_OffersCatalogAndClearOptionWithoutTouchingParameter()
    {
        var setting = Global.setting;
        setting.quickSendSelect = 0;
        var scriptName = "qs-test-" + Guid.NewGuid().ToString("N");
        var dir = Path.Combine(Global.ProfilePath, "user_script_recv_convert");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, scriptName + ".lua");
        _tempScripts.Add(path);
        File.WriteAllText(path, "return uartData");

        setting.quickSendList[0] = new List<ToSendData>
        {
            new() { id = 1, commit = "A", text = "aa", recvScriptPath = "", recvScriptPara = "KEEP-ME" },
        };

        var page = new QuickSendPage();
        var combos = FindRecvScriptCombos(Build(page));
        Assert.Single(combos);
        var combo = combos[0];
        var candidates = Prop<IEnumerable>(combo, "ItemsSource")!.Cast<object?>().Select(o => o?.ToString() ?? "").ToArray();
        Assert.Equal("", candidates[0]);
        Assert.Contains("default", candidates);
        Assert.Contains(scriptName, candidates);
        var itemText = Prop<Func<object, string>>(combo, "ItemText");
        Assert.NotNull(itemText);
        Assert.Equal(L("ArcClear", "Clear"), itemText!(""));

        SelectCombo(combo, Array.IndexOf(candidates, scriptName));
        Assert.Equal(scriptName, setting.quickSend[0].recvScriptPath);
        Assert.Equal("KEEP-ME", setting.quickSend[0].recvScriptPara);

        var rebuilt = Build(page);
        var rebuiltCombo = Assert.Single(FindRecvScriptCombos(rebuilt));
        Assert.Equal(Array.IndexOf(candidates, scriptName), IntProp(rebuiltCombo, "DefaultSelectedIndex"));
        SelectCombo(rebuiltCombo, 0);
        Assert.Equal("", setting.quickSend[0].recvScriptPath);
        Assert.Equal("KEEP-ME", setting.quickSend[0].recvScriptPara);
    }

    [Fact]
    public void RecvScript_KeepsUnknownCurrentScriptSelectable()
    {
        var setting = Global.setting;
        setting.quickSendSelect = 0;
        setting.quickSendList[0] = new List<ToSendData>
        {
            new() { id = 1, commit = "A", text = "aa", recvScriptPath = "legacy-imported", recvScriptPara = "P" },
        };

        var combo = Assert.Single(FindRecvScriptCombos(Build(new QuickSendPage())));
        var candidates = Prop<IEnumerable>(combo, "ItemsSource")!.Cast<object?>().Select(o => o?.ToString() ?? "").ToArray();
        Assert.Contains("legacy-imported", candidates);
        Assert.Equal(Array.IndexOf(candidates, "legacy-imported"), IntProp(combo, "DefaultSelectedIndex"));
    }

    [Fact]
    public void QuickSendStore_PreservesRecvScriptFields()
    {
        var items = new List<ToSendData>
        {
            new() { id = 1, commit = "A", text = "aa 01", hex = true, recvScriptPath = "default", recvScriptPara = "P1" },
        };

        var loaded = QuickSendStore.ImportJson(QuickSendStore.ExportJson(items));
        Assert.Single(loaded);
        Assert.Equal("default", loaded[0].recvScriptPath);
        Assert.Equal("P1", loaded[0].recvScriptPara);
    }
}
