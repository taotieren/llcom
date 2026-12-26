using System.Collections;
using System.Reflection;
using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// LuaPage / OnlineScriptsPage / LogPage 控件真实行为回归：
/// 命令执行状态、保存失败反馈、在线脚本刷新与页面级 URL 反馈、日志文件过滤与清空失败反馈。
/// 全部通过控件回调驱动真实页面逻辑，不依赖真实串口或外部浏览器。
/// </summary>
[Collection("LuaRunEnv")]
public sealed class LuaOnlineLogEffectivenessTests
{
    private static readonly UTF8Encoding Utf8 = new(false);

    [Fact]
    public void LuaPage_ExecuteCommand_ReportsActualRuntimeState()
    {
        var page = new LuaPage();
        var wasRunning = LuaRunEnv.isRunning;
        var wasCanRun = LuaRunEnv.canRun;
        try
        {
            SetField(page, "_command", "");
            var initialStatus = GetField<string>(page, "_status");
            Click(FindButton(Build(page), L("ArcExecute", "Execute")));
            Assert.Equal(initialStatus, GetField<string>(page, "_status"));

            var command = Assert.Single(TextBoxes(Build(page)),
                b => b.Watermark == L("LuaSendScript", "Lua command"));
            SetText(command, "print('effectiveness-check')");

            LuaRunEnv.isRunning = false;
            Click(FindButton(Build(page), L("ArcExecute", "Execute")));
            var idleStatus = GetField<string>(page, "_status");
            Assert.Contains("command not executed", idleStatus, StringComparison.Ordinal);
            Assert.DoesNotContain("Command sent", idleStatus, StringComparison.Ordinal);

            LuaRunEnv.isRunning = true;
            Click(FindButton(Build(page), L("ArcExecute", "Execute")));
            Assert.Contains("Command sent", GetField<string>(page, "_status"), StringComparison.Ordinal);
        }
        finally
        {
            DrainLuaCommandQueue();
            LuaRunEnv.isRunning = wasRunning;
            LuaRunEnv.canRun = wasCanRun;
        }
    }

    [Fact]
    public void LuaPage_SaveAndSaveAs_DoNotClaimSuccessWhenEditorReadFailed()
    {
        var page = new LuaPage();
        var name = "no-such-script-" + Guid.NewGuid().ToString("N");
        SetField(page, "_editorReadFailed", true);
        SetField(page, "_status", "Read script failed: locked");
        SetField(page, "_newScriptName", name);

        Click(FindButton(Build(page), L("ArcSave", "Save")));
        var saveStatus = GetField<string>(page, "_status");
        Assert.Contains("Read script failed", saveStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("Saved:", saveStatus, StringComparison.Ordinal);

        Click(FindButton(Build(page), L("ArcSaveAs", "Save as")));
        var saveAsStatus = GetField<string>(page, "_status");
        Assert.Contains("Save script failed", saveAsStatus, StringComparison.Ordinal);
        Assert.False(File.Exists(ScriptFileStore.GetPath(ScriptFileStore.UserScriptRunKind, name)));
    }

    [Fact]
    public void LuaPage_ScriptListAndSave_WriteRealFilesAndSwitchSelection()
    {
        var dir = Path.Combine(Global.ProfilePath, "user_script_run");
        Directory.CreateDirectory(dir);
        var suffix = Guid.NewGuid().ToString("N");
        var names = new[] { $"effect-a-{suffix}", $"effect-b-{suffix}", $"effect-c-{suffix}" };
        var originalSetting = Global.setting.runScript;
        try
        {
            foreach (var name in names)
                Assert.Equal(ScriptFileStore.CreateStatus.Success,
                    ScriptFileStore.CreateChecked(ScriptFileStore.UserScriptRunKind, name, out _, out _));

            Global.setting.runScript = names[0];
            var page = new LuaPage();
            var root = Build(page);
            var combo = Assert.Single(ComboBoxes(root));
            var items = (combo.ItemsSource as IEnumerable)?.Cast<object?>()
                .Select(o => o?.ToString() ?? "").ToArray() ?? Array.Empty<string>();
            Assert.Equal(3, items.Count(n => n.EndsWith(suffix + ".lua", StringComparison.Ordinal)));
            Assert.Contains(names[0] + ".lua", items);

            var targetIndex = Array.IndexOf(items, names[1] + ".lua");
            Assert.True(targetIndex >= 0);
            InvokeCallback(combo, "SelectedIndexChanged", targetIndex);

            Assert.Equal(names[1] + ".lua", GetField<string>(page, "_script"));
            Assert.Equal(names[1], Global.setting.runScript);
            var editor = Assert.Single(TextBoxes(Build(page)),
                b => b.Watermark == L("ArcScript", "Lua script"));
            Assert.Contains("-- " + names[1], editor.Text, StringComparison.Ordinal);

            var edited = $"-- edited {names[1]}\r\nprint('saved')\r\n";
            SetText(editor, edited);
            Click(FindButton(Build(page), L("ArcSave", "Save")));
            Assert.Contains("Saved:", GetField<string>(page, "_status"), StringComparison.Ordinal);
            Assert.Equal(edited, File.ReadAllText(ScriptFileStore.GetPath(ScriptFileStore.UserScriptRunKind, names[1])));
            Assert.Contains("-- " + names[0],
                File.ReadAllText(ScriptFileStore.GetPath(ScriptFileStore.UserScriptRunKind, names[0])), StringComparison.Ordinal);
            Assert.Contains("-- " + names[2],
                File.ReadAllText(ScriptFileStore.GetPath(ScriptFileStore.UserScriptRunKind, names[2])), StringComparison.Ordinal);
        }
        finally
        {
            Global.setting.runScript = originalSetting;
            Global.setting.Save();
            foreach (var name in names)
            {
                var path = ScriptFileStore.GetPath(ScriptFileStore.UserScriptRunKind, name);
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }

    [Fact]
    public void OnlineScriptsPage_StartLoad_ClearsStaleScriptsBeforeFetching()
    {
        var page = new OnlineScriptsPage();
        var stale = Enumerable.Range(0, 3).Select(i => CreateSample($"StaleScript-{i}")).ToList();
        SetField(page, "_scripts", stale);
        SetField(page, "_status", "3 scripts");
        var guard = GetField<PageAsyncLoadGuard>(page, "_loadGuard");
        // 通过真实的 Refresh 按钮触发：_loadGuard.TryStart() + 加载态 _status + 清空旧列表 + StartLoad()。
        var refresh = FindButton(Build(page), L("ArcRefresh", "Refresh"));
        try
        {
            Click(refresh);
            var text = CollectText(Build(page));
            Assert.Empty(GetField<List<OnlineScript>>(page, "_scripts"));
            Assert.DoesNotContain("StaleScript-", text, StringComparison.Ordinal);
            Assert.Contains(L("OnlineScriptLoading", "Loading online scripts..."), text, StringComparison.Ordinal);
        }
        finally
        {
            Call(page, "CancelInFlightLoad");
            guard.CancelPending();
        }
    }

    [Fact]
    public void OnlineScriptsPage_UrlFailureNotice_IsVisibleOnListAndDetail()
    {
        var page = new OnlineScriptsPage();
        var notice = $"Open URL failed: https://example.invalid/{Guid.NewGuid():N} (xdg-utils)";
        SetField(page, "_notice", notice);
        SetField(page, "_status", "3 scripts");

        var list = Build(page);
        Assert.Contains(notice, CollectText(list), StringComparison.Ordinal);
        Assert.Contains("3 scripts", CollectText(list), StringComparison.Ordinal);
        Assert.Contains(Descendants(list).OfType<Span>(),
            s => TextOf(s) == notice
                && StyleOf(s).Contains("var(--arc-warning)", StringComparison.Ordinal));

        var sample = CreateSample("NoticeDetail");
        SetField(page, "_scripts", new List<OnlineScript> { sample });
        SetField(page, "_isInList", false);
        SetField(page, "_scriptNow", sample);
        Assert.Contains(notice, CollectText(Build(page)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void OnlineScriptsPage_Download_WritesSelectedScriptAndRefreshesList(int loadedCount)
    {
        var page = new OnlineScriptsPage();
        var suffix = Guid.NewGuid().ToString("N");
        var targetName = $"OnlineEffect-{loadedCount}-{suffix}";
        var scripts = Enumerable.Range(0, loadedCount)
            .Select(i => CreateSample($"OnlineEffect-{i}-{suffix}"))
            .ToList();
        SetField(page, "_scripts", scripts);
        DeleteUserScript(targetName);
        var refreshed = 0;
        void OnRefresh(object? sender, EventArgs e) => refreshed++;
        Global.RefreshLuaScriptListEvent += OnRefresh;
        try
        {
            var list = Build(page);
            Assert.Equal(loadedCount, FindButtons(list).Count(b => CollectText(b).Contains("OnlineEffect-", StringComparison.Ordinal)));
            if (loadedCount == 0) return;

            // 选择最后一个加载的脚本，确保下载写入的是当前详情脚本而不是列表首项。
            var chosen = scripts[^1];
            var card = FindButtons(list).First(b => CollectText(b).Contains(chosen.Name, StringComparison.Ordinal));
            Click(card);
            Click(FindButton(Build(page), L("OnlineScriptDownload", "Download this script")));
            SetField(page, "_downloadName", targetName);
            Click(FindButton(Build(page), L("InputDialogConfirm", "OK")));

            var path = ScriptFileStore.GetPath(ScriptFileStore.UserScriptRunKind, targetName);
            Assert.True(File.Exists(path));
            Assert.Equal(chosen.Script, File.ReadAllText(path));
            Assert.Equal(1, refreshed);
            Assert.Contains(L("SaveSucceed", "File saved!"), CollectText(Build(page)));
        }
        finally
        {
            Global.RefreshLuaScriptListEvent -= OnRefresh;
            DeleteUserScript(targetName);
        }
    }

    [Fact]
    public void LogPage_FilterAndKind_ReadRealFilesAndApplyQuery()
    {
        var uartMarker = "EFFECT-UART-" + Guid.NewGuid().ToString("N");
        var luaMarker = "EFFECT-LUA-" + Guid.NewGuid().ToString("N");
        Logger.AddUartLogInfo(uartMarker);
        Logger.AddLuaLog(luaMarker);

        var page = new LogPage();
        var root = Build(page);
        Assert.Contains(uartMarker, CollectText(root), StringComparison.Ordinal);
        Assert.DoesNotContain(luaMarker, CollectText(root), StringComparison.Ordinal);

        var combo = Assert.Single(ComboBoxes(root));
        InvokeCallback(combo, "SelectedIndexChanged", 1);
        var luaRoot = Build(page);
        Assert.Contains(luaMarker, CollectText(luaRoot), StringComparison.Ordinal);
        Assert.DoesNotContain(uartMarker, CollectText(luaRoot), StringComparison.Ordinal);

        // 多场景交叉验证：命中查询、空查询、零命中查询均真实过滤磁盘日志。
        var search = Assert.Single(TextBoxes(luaRoot));
        SetText(search, luaMarker);
        Assert.Contains(luaMarker, CollectText(Build(page)), StringComparison.Ordinal);
        SetText(search, "");
        Assert.Contains(luaMarker, CollectText(Build(page)), StringComparison.Ordinal);
        SetText(search, "NO-MATCH-" + Guid.NewGuid().ToString("N"));
        Assert.Contains("(no matches)", CollectText(Build(page)), StringComparison.Ordinal);
    }

    [Fact]
    public void LogPage_Clear_TruncatesSelectedKindOnlyAndReportsStatus()
    {
        var page = new LogPage();
        var luaMarker = "EFFECT-CLEAR-LUA-" + Guid.NewGuid().ToString("N");
        var uartMarker = "EFFECT-CLEAR-UART-" + Guid.NewGuid().ToString("N");
        Logger.AddLuaLog(luaMarker);
        Logger.AddUartLogInfo(uartMarker);
        SetField(page, "_kind", "lua.log");

        Click(FindButton(Build(page), L("ArcClear", "Clear")));
        Assert.Contains("Cleared ", GetField<string>(page, "_status"), StringComparison.Ordinal);
        Assert.DoesNotContain(luaMarker,
            File.ReadAllText(Path.Combine(Global.ProfilePath, Logger.LogDirectoryName, "lua.log"), Encoding.UTF8),
            StringComparison.Ordinal);
        Assert.DoesNotContain(luaMarker, CollectText(Build(page)), StringComparison.Ordinal);
        Assert.Contains(uartMarker,
            File.ReadAllText(Path.Combine(Global.ProfilePath, Logger.LogDirectoryName, "uart.log"), Encoding.UTF8),
            StringComparison.Ordinal);
    }

    [Fact]
    public void LogPage_Clear_WhenLogFileNotWritable_ShowsVisibleFailure()
    {
        if (!OperatingSystem.IsLinux() || Environment.UserName == "root") return;
        var dir = Path.Combine(Global.ProfilePath, Logger.LuaLogDirectoryName);
        Directory.CreateDirectory(dir);
        var name = "log" + DateTime.Now.ToString("yyyyMMdd") + "-ro-" + Guid.NewGuid().ToString("N") + ".txt";
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, "readonly-log-line", Utf8);
        var originalMode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        try
        {
            var page = new LogPage();
            SetField(page, "_kind", "lua.log");
            Click(FindButton(Build(page), L("ArcClear", "Clear")));
            var status = GetField<string>(page, "_status");
            Assert.Contains("Clear log failed", status, StringComparison.Ordinal);
            Assert.Contains(name, status, StringComparison.Ordinal);
            Assert.Contains("Clear log failed", CollectText(Build(page)), StringComparison.Ordinal);
            Assert.Equal("readonly-log-line", File.ReadAllText(path, Utf8));
        }
        finally
        {
            File.SetUnixFileMode(path, originalMode | UnixFileMode.UserWrite);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static OnlineScript CreateSample(string name) => new(
        $"- Alice\n- {name}\n- Description of {name}\n- 7\n- Note\n\n```lua\nprint('{name}')\n```")
    {
        Url = "https://github.com/chenxuuu/llcom/discussions/87",
        Name = name,
    };

    private static void DeleteUserScript(string name)
    {
        var path = ScriptFileStore.GetPath(ScriptFileStore.UserScriptRunKind, name);
        if (File.Exists(path)) File.Delete(path);
    }

    private static void DrainLuaCommandQueue()
    {
        var bag = typeof(LuaRunEnv).GetField("ToRun", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        var tryTake = bag?.GetType().GetMethod("TryTake");
        if (tryTake is null) return;
        while (true)
        {
            var args = new object?[] { null };
            if (!(bool)tryTake.Invoke(bag, args)!) break;
        }
    }

    private static Node Build(Component page)
    {
        var method = typeof(Component).GetMethod(
            "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(method);
        return (Node)method!.Invoke(page, null)!;
    }

    private static void Call(object target, string methodName, params object?[] args)
    {
        var method = target.GetType().GetMethod(
            methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(method);
        method!.Invoke(target, args);
    }

    private static void Click(AwA.Arc.Button button)
    {
        var onClick = button.GetType().GetProperty("OnClick")?.GetValue(button) as Delegate;
        Assert.NotNull(onClick);
        onClick!.DynamicInvoke(onClick.Method.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray());
    }

    private static void SetText(TextBox box, string text)
    {
        var changed = box.GetType().GetProperty("TextChanged")?.GetValue(box) as Delegate;
        Assert.NotNull(changed);
        changed!.DynamicInvoke(text);
    }

    private static void InvokeCallback(Node node, string propertyName, params object?[] args)
    {
        var callback = node.GetType().GetProperty(propertyName)?.GetValue(node) as Delegate;
        Assert.NotNull(callback);
        callback!.DynamicInvoke(args);
    }

    private static IEnumerable<AwA.Arc.Button> FindButtons(Node root) =>
        Descendants(root).OfType<AwA.Arc.Button>();

    private static AwA.Arc.Button FindButton(Node root, string label) =>
        FindButtons(root).First(b => CollectText(b).Contains(label, StringComparison.Ordinal));

    private static IEnumerable<TextBox> TextBoxes(Node root) => Descendants(root).OfType<TextBox>();

    private static IEnumerable<ComboBox> ComboBoxes(Node root) => Descendants(root).OfType<ComboBox>();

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

    /// <summary>AwAUI 的 Style 是 StyleValue 结构体（非可空引用），ToString() 返回 CSS 文本。</summary>
    private static string StyleOf(object obj) =>
        obj.GetType().GetProperty("Style", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj)?.ToString() ?? "";

    private static string TextOf(Node node) =>
        string.Concat(Descendants(node).OfType<TextNode>()
            .Select(n => n.GetType().GetProperty(
                "Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(n) as string ?? ""));

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);
}
