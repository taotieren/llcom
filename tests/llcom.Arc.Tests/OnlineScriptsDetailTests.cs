using System.Collections;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

public class OnlineScriptsDetailTests
{
    private const string SampleBody =
        "- Alice\n" +
        "- Echo Tool\n" +
        "- Echoes incoming bytes\n" +
        "- 7\n" +
        "- Set baud rate to 115200\n" +
        "\n" +
        "```lua\n" +
        "print('echo')\n" +
        "```";

    private static OnlineScript CreateSample(string? name = "Echo Tool") => new(SampleBody)
    {
        Url = "https://github.com/chenxuuu/llcom/discussions/87",
        Name = name ?? "Echo Tool",
    };

    private static string NewTempName() => $"OnlineScriptTest-{Guid.NewGuid():N}";

    private static void DeleteUserScript(string name)
    {
        var path = ScriptFileStore.GetPath(ScriptFileStore.UserScriptRunKind, name);
        if (File.Exists(path)) File.Delete(path);
    }

    [Fact]
    public void OnlineScript_ParsesAllFieldsIncludingNoteAndCopiesIndependently()
    {
        var script = new OnlineScript(SampleBody) { Url = "https://example.invalid/discussion/1" };

        Assert.Equal("Alice", script.Author);
        Assert.Equal("Echo Tool", script.Name);
        Assert.Equal("Echoes incoming bytes", script.Description);
        Assert.Equal(7, script.Version);
        Assert.Equal("Set baud rate to 115200", script.Note);
        Assert.Equal("print('echo')", script.Script);
        Assert.Equal("https://example.invalid/discussion/1", script.Url);

        var copy = script.Copy();
        copy.Name = "Other";
        Assert.Equal("Echo Tool", script.Name);
        Assert.Equal(script.Note, copy.Note);
        Assert.Equal(script.Script, copy.Script);
        Assert.Equal(script.Url, copy.Url);
    }

    [Fact]
    public void OnlineScript_AllowsEmptyNoteAndToleratesVersionPrefix()
    {
        var body = SampleBody
            .Replace("- Set baud rate to 115200\n", "- \n")
            .Replace("- 7\n", "- v7\n");
        var script = new OnlineScript(body);

        Assert.Equal(7, script.Version);
        Assert.Equal("", script.Note);
    }

    [Theory]
    [InlineData("my-script", "my-script")]
    [InlineData("my-script.lua", "my-script")]
    [InlineData("  my-script.LUA  ", "my-script")]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("../escape", null)]
    [InlineData("a/b", null)]
    [InlineData("a\\b", null)]
    [InlineData("C:evil", null)]
    [InlineData("..", null)]
    [InlineData("bad\0name", null)]
    public void SanitizeScriptName_FiltersUnsafeNames(string? input, string? expected)
    {
        Assert.Equal(expected, ScriptFileStore.SanitizeScriptName(input));
    }

    [Fact]
    public void SaveUserScript_WritesToUserScriptRunAndRefusesToOverwrite()
    {
        var name = NewTempName();
        var renamed = name + "-v2";
        DeleteUserScript(name);
        DeleteUserScript(renamed);
        var refreshed = 0;
        void OnRefresh(object? sender, EventArgs e) => refreshed++;
        Global.RefreshLuaScriptListEvent += OnRefresh;

        try
        {
            var first = ScriptFileStore.SaveUserScript(name + ".lua", "-- original", out var firstPath, out _);
            Assert.Equal(ScriptFileStore.SaveStatus.Success, first);
            Assert.Equal(ScriptFileStore.GetPath(ScriptFileStore.UserScriptRunKind, name), firstPath);
            Assert.Equal("-- original", File.ReadAllText(firstPath!));
            Assert.Equal(1, refreshed);

            var duplicate = ScriptFileStore.SaveUserScript(name, "-- overwrite", out _, out _);
            Assert.Equal(ScriptFileStore.SaveStatus.Exists, duplicate);
            Assert.Equal("-- original", File.ReadAllText(firstPath!));
            Assert.Equal(1, refreshed);

            var second = ScriptFileStore.SaveUserScript(renamed, "-- renamed", out var secondPath, out _);
            Assert.Equal(ScriptFileStore.SaveStatus.Success, second);
            Assert.Equal("-- renamed", File.ReadAllText(secondPath!));

            var invalid = ScriptFileStore.SaveUserScript("../outside", "-- evil", out _, out _);
            Assert.Equal(ScriptFileStore.SaveStatus.InvalidName, invalid);
        }
        finally
        {
            Global.RefreshLuaScriptListEvent -= OnRefresh;
            DeleteUserScript(name);
            DeleteUserScript(renamed);
        }
    }

    [Fact]
    public void OnlineScriptsPage_CardClickOpensDetailWithAllFieldsAndBackReturnsToList()
    {
        var page = new OnlineScriptsPage();
        var script = CreateSample();
        SetField(page, "_scripts", new List<OnlineScript> { script });

        var listNode = Build(page);
        var card = FindButtons(listNode).FirstOrDefault(b => ContainsText(b, script.Name));
        Assert.NotNull(card);
        Assert.True(ContainsText(listNode, script.Author));
        Assert.True(ContainsText(listNode, script.Description));

        InvokeClick(card!);
        Assert.False(GetField<bool>(page, "_isInList"));
        var now = GetField<OnlineScript>(page, "_scriptNow");
        Assert.NotNull(now);
        Assert.Equal(script.Name, now!.Name);
        Assert.Equal(script.Note, now.Note);
        Assert.Equal(script.Script, now.Script);
        Assert.Equal(script.Url, now.Url);

        var detailNode = Build(page);
        var detailText = CollectText(detailNode);
        Assert.Contains(script.Name, detailText);
        Assert.Contains(script.Author, detailText);
        Assert.Contains("7", detailText);
        Assert.Contains(script.Description, detailText);
        Assert.Contains(script.Note, detailText);
        Assert.Contains(script.Script, detailText);
        Assert.Contains(script.Url!, detailText);
        var backLabel = L("ArcBack", "Back");
        Assert.Contains(backLabel, detailText);

        var back = FindButtons(detailNode).First(b => ContainsText(b, backLabel));
        InvokeClick(back);
        Assert.True(GetField<bool>(page, "_isInList"));
    }

    [Fact]
    public void OnlineScriptsPage_DownloadPromptsForNameRequiresRenameAndSavesToUserScriptRun()
    {
        var page = new OnlineScriptsPage();
        var name = NewTempName();
        var renamed = name + "-copy";
        DeleteUserScript(name);
        DeleteUserScript(renamed);
        var script = CreateSample(name);
        SetField(page, "_scripts", new List<OnlineScript> { script });

        try
        {
            var listNode = Build(page);
            var card = FindButtons(listNode).First(b => ContainsText(b, name));
            InvokeClick(card);

            var downloadLabel = L("OnlineScriptDownload", "Download this script");
            var okLabel = L("InputDialogConfirm", "OK");
            var detail = Build(page);
            var download = FindButtons(detail).First(b => ContainsText(b, downloadLabel));
            InvokeClick(download);
            Assert.True(GetField<bool>(page, "_downloadVisible"));
            Assert.Equal(name, GetField<string>(page, "_downloadName"));

            var prompt = Build(page);
            Assert.Contains(L("OnlineScriptDownloadSaveNotice", "Please input a file name:"), CollectText(prompt));
            var ok = FindButtons(prompt).First(b => ContainsText(b, okLabel));
            InvokeClick(ok);

            var expectedPath = ScriptFileStore.GetPath(ScriptFileStore.UserScriptRunKind, name);
            Assert.True(File.Exists(expectedPath));
            Assert.Equal(script.Script, File.ReadAllText(expectedPath));
            Assert.False(GetField<bool>(page, "_downloadVisible"));

            // 再次下载使用同名：必须提示并要求换名，不能覆盖。
            InvokeClick(FindButtons(Build(page)).First(b => ContainsText(b, downloadLabel)));
            InvokeClick(FindButtons(Build(page)).First(b => ContainsText(b, okLabel)));
            var conflictText = CollectText(Build(page));
            Assert.Contains(L("LuaExist", "File is exist!"), conflictText);
            Assert.Contains(L("OnlineScriptDownloadRename", "Please choose another file name."), conflictText);
            Assert.True(GetField<bool>(page, "_downloadVisible"));
            Assert.Equal(script.Script, File.ReadAllText(expectedPath));

            // 换名后保存成功。
            SetField(page, "_downloadName", renamed + ".lua");
            InvokeClick(FindButtons(Build(page)).First(b => ContainsText(b, okLabel)));
            var renamedPath = ScriptFileStore.GetPath(ScriptFileStore.UserScriptRunKind, renamed);
            Assert.True(File.Exists(renamedPath));
            Assert.Equal(script.Script, File.ReadAllText(renamedPath));
            Assert.Contains(L("SaveSucceed", "File saved!"), CollectText(Build(page)));
        }
        finally
        {
            DeleteUserScript(name);
            DeleteUserScript(renamed);
        }
    }

    private static Node Build(OnlineScriptsPage page)
    {
        var method = typeof(Component).GetMethod("Build",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(method);
        return (Node)method!.Invoke(page, null)!;
    }

    private static void InvokeClick(AwA.Arc.Button button)
    {
        var onClick = button.GetType().GetProperty("OnClick")?.GetValue(button);
        Assert.NotNull(onClick);
        var invoke = onClick!.GetType().GetMethod("Invoke");
        Assert.NotNull(invoke);
        var parameters = invoke!.GetParameters();
        var args = parameters.Select(p => p.ParameterType.IsValueType
            ? Activator.CreateInstance(p.ParameterType)
            : null).ToArray();
        invoke.Invoke(onClick, args);
    }

    private static IEnumerable<AwA.Arc.Button> FindButtons(Node root) =>
        Descendants(root).OfType<AwA.Arc.Button>();

    private static IEnumerable<Node> Descendants(Node node)
    {
        yield return node;
        var children = node.GetType().GetProperty("Children")?.GetValue(node) as IEnumerable;
        if (children is null) yield break;
        foreach (var child in children)
            if (child is Node childNode)
                foreach (var descendant in Descendants(childNode))
                    yield return descendant;
    }

    private static string CollectText(Node root)
    {
        var sb = new StringBuilder();
        foreach (var node in Descendants(root))
        {
            var type = node.GetType();
            var text = type.GetProperty("Text")?.GetValue(node) as string
                       ?? type.GetProperty("Content")?.GetValue(node) as string;
            if (!string.IsNullOrEmpty(text)) sb.AppendLine(text);
        }
        return sb.ToString();
    }

    private static bool ContainsText(Node root, string text) => CollectText(root).Contains(text, StringComparison.Ordinal);

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static string PageJson(IEnumerable<string> bodies, string? endCursor, bool hasNextPage)
    {
        var nodes = string.Join(",", bodies.Select((b, i) =>
            "{\"body\":" + JsonConvert.SerializeObject(b)
            + ",\"url\":\"https://example.invalid/discussion/" + i + "\"}"));
        return "{\"data\":{\"repository\":{\"discussions\":{"
            + "\"pageInfo\":{\"endCursor\":" + JsonConvert.SerializeObject(endCursor)
            + ",\"hasNextPage\":" + (hasNextPage ? "true" : "false") + "},"
            + "\"nodes\":[" + nodes + "]}}}}";
    }

    [Fact]
    public void OnlineScriptPaging_ParsePage_ReadsNodesCursorAndHasNextPage()
    {
        var page = OnlineScriptPaging.ParsePage(PageJson(new[] { SampleBody }, "cursor-1", true));

        var script = Assert.Single(page.Scripts);
        Assert.Equal("Echo Tool", script.Name);
        Assert.Equal("https://example.invalid/discussion/0", script.Url);
        Assert.Equal("cursor-1", page.EndCursor);
        Assert.True(page.HasNextPage);
    }

    [Fact]
    public async Task OnlineScriptPaging_LoadAllAsync_FollowsCursorUntilLastPage()
    {
        var pages = new Queue<string>(new[]
        {
            PageJson(new[] { SampleBody }, "cursor-1", true),
            PageJson(new[] { SampleBody.Replace("Echo Tool", "Second") }, "cursor-2", true),
            PageJson(new[] { SampleBody.Replace("Echo Tool", "Third") }, "cursor-3", false),
        });
        var afterArgs = new List<string?>();

        var scripts = await OnlineScriptPaging.LoadAllAsync(after =>
        {
            afterArgs.Add(after);
            return Task.FromResult(pages.Dequeue());
        });

        Assert.Equal(3, scripts.Count);
        Assert.Equal(new string?[] { null, "cursor-1", "cursor-2" }, afterArgs);
        Assert.Equal("Second", scripts[1].Name);
        Assert.Equal("Third", scripts[2].Name);
    }

    [Fact]
    public async Task OnlineScriptPaging_LoadAllAsync_StopsOnRepeatedCursor()
    {
        var page = PageJson(new[] { SampleBody }, "same-cursor", true);
        var calls = 0;

        var scripts = await OnlineScriptPaging.LoadAllAsync(_ =>
        {
            calls++;
            return Task.FromResult(page);
        });

        Assert.Equal(2, calls);
        Assert.Equal(2, scripts.Count);
    }

    [Fact]
    public async Task OnlineScriptPaging_LoadAllAsync_RespectsMaxPagesAndMaxScripts()
    {
        var calls = 0;
        var scripts = await OnlineScriptPaging.LoadAllAsync(_ =>
        {
            calls++;
            return Task.FromResult(PageJson(new[] { SampleBody }, "cursor-" + calls, true));
        }, maxPages: 3);
        Assert.Equal(3, calls);
        Assert.Equal(3, scripts.Count);

        var many = Enumerable.Range(0, 10)
            .Select(i => SampleBody.Replace("Echo Tool", "S" + i))
            .ToArray();
        var truncated = await OnlineScriptPaging.LoadAllAsync(
            _ => Task.FromResult(PageJson(many, "cursor", false)),
            maxScripts: 4);
        Assert.Equal(4, truncated.Count);
    }

    [Fact]
    public void OnlineScriptsPage_RendersEveryLoadedScriptWithoutTruncation()
    {
        var page = new OnlineScriptsPage();
        var scripts = Enumerable.Range(0, 60)
            .Select(i => CreateSample($"Script-{i}"))
            .ToList();
        SetField(page, "_scripts", scripts);

        var node = Build(page);
        var text = CollectText(node);
        foreach (var script in scripts)
            Assert.Contains(script.Name, text);
        Assert.DoesNotContain("... 10 more", text);
        Assert.Equal(60, FindButtons(node)
            .Count(b => CollectText(b).Contains("Script-", StringComparison.Ordinal)));
    }
}
