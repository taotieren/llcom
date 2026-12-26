using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

public sealed class LuaPage : Component
{
    private const string ShareScriptsUrl = "https://github.com/chenxuuu/llcom/blob/master/scripts";

    private string _script = ResolveInitialScript();
    private string _command = "";
    private string _status = "";
    private string _editorText = "";
    private string _savedText = "";
    private DateTime _editorMtime = DateTime.MinValue;
    private bool _editorLoaded;
    // 内置示例从程序资源目录加载，尚未写入用户脚本目录；首次写盘前复查目标文件 mtime。
    private bool _pendingAssetWrite;
    // 读取失败时禁止任何写盘，避免把占位脚本覆写回真实路径。
    private bool _editorReadFailed;
    // 外部脚本 mtime 更新且内存有未保存编辑时记录冲突，保留内存编辑，绝不静默覆盖。
    private DateTime _conflictMtime = DateTime.MinValue;
    private string _newScriptName = "";
    private bool _mounted;
    private bool _refreshingList;

    protected override void OnMount()
    {
        _mounted = true;
        DeviceState.Shared.Changed += OnStateChanged;
        // 对齐旧 UI MainWindow.xaml.cs:1227 LuaRunEnv_LuaRunError：运行出错时恢复 Lua 日志打印。
        LuaRunEnv.LuaRunError += OnLuaRunError;
        // 对齐旧 UI MainWindow.xaml.cs:290-293：在线脚本文本保存/下载或新建脚本后立即刷新列表。
        // 先退订再加订，避免重复 Mount 导致重复订阅。
        Global.RefreshLuaScriptListEvent -= OnRefreshScriptList;
        Global.RefreshLuaScriptListEvent += OnRefreshScriptList;
        EnsureEditorLoaded();
    }

    protected override void OnUnmount()
    {
        _mounted = false;
        Global.RefreshLuaScriptListEvent -= OnRefreshScriptList;
        SaveEditor();
        DeviceState.Shared.Changed -= OnStateChanged;
        LuaRunEnv.LuaRunError -= OnLuaRunError;
    }

    private void OnRefreshScriptList(object? sender, EventArgs e)
    {
        if (_refreshingList) return;
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            // Build() 会重新 ListScripts() 并由 EnsureEditorLoaded() 按 mtime/脏检查决定是否重载当前脚本。
            _refreshingList = true;
            try { Invalidate(); }
            finally { _refreshingList = false; }
        }
        else
        {
            // 非 UI 线程触发（如在线下载完成）时调度回 UI 线程，避免跨线程访问组件树；
            // 卸载后残留的 Post 回调由 _mounted 拦截。
            dispatcher.Post(() =>
            {
                if (_mounted) OnRefreshScriptList(sender, e);
            });
        }
    }

    private void OnLuaRunError(object? sender, EventArgs e)
    {
        // LuaLogPaused 赋值会触发 DeviceState.Shared.Changed → OnStateChanged → Invalidate 刷新页面。
        DeviceState.Shared.LuaLogPaused = false;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Invalidate();
        else dispatcher.Post(Invalidate);
    }

    protected override Node Build()
    {
        var scripts = ListScripts();
        var scriptIndex = Array.FindIndex(scripts, s => s == _script);
        if (scriptIndex < 0)
        {
            // 旧 UI 按 setting.runScript 选中；找不到时回退 example.lua。
            _script = Array.Exists(scripts, s => s == "example.lua") ? "example.lua" : scripts[0];
            scriptIndex = Array.FindIndex(scripts, s => s == _script);
        }
        if (scriptIndex >= 0 && scriptIndex < scripts.Length)
            _script = scripts[scriptIndex];

        EnsureEditorLoaded();

        var scriptCombo = new ComboBox
        {
            ItemsSource = scripts,
            DefaultSelectedIndex = scriptIndex,
            Style = "width:100%;",
        };
        scriptCombo.SelectedIndexChanged = index =>
        {
            if (index >= 0 && index < scripts.Length)
            {
                SaveEditor();
                _script = scripts[index];
                Global.setting.runScript = Path.GetFileNameWithoutExtension(_script);
                Global.setting.Save();
                LoadScript();
                _status = ViewHelpers.StatusText($"Loaded: {_script}");
                Invalidate();
            }
        };

        var editor = new TextBox
        {
            Text = _editorText,
            Watermark = ViewHelpers.L("ArcScript", "Lua script"),
            AcceptsReturn = true,
            Style = "height:280px; --aw-textarea-height:280px; overflow:auto; align-items:flex-start; align-self:stretch; font-family:monospace;",
        };
        // 文本变更即自动保存；失焦 / 切页 / 关闭时内容已落盘。
        editor.TextChanged = text =>
        {
            _editorText = text;
            SaveEditor();
        };

        var newName = new TextBox
        {
            Text = _newScriptName,
            Watermark = ViewHelpers.L("LuaFileName", "File name"),
            Style = "width:140px; flex:0 1 140px; min-width:0;",
        };
        newName.TextChanged = text => _newScriptName = text;

        var actions = ViewHelpers.Row();
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("LuaRunScript", "Run"), () =>
        {
            SaveEditor();
            // 对齐旧 UI MainWindow.xaml.cs:946-957：运行前清空日志并恢复打印。
            DeviceState.Shared.ClearLuaLogs();
            DeviceState.Shared.LuaLogPaused = false;
            try
            {
                if (LuaRunEnv.isRunning)
                    LuaRunEnv.StopLua("");
                LuaRunEnv.New($"user_script_run/{_script}");
                LuaRunEnv.canRun = true;
                _status = ViewHelpers.StatusText($"Started: {_script}");
            }
            catch (Exception ex)
            {
                _status = ViewHelpers.StatusText($"Error: {ex.Message}");
            }
            Invalidate();
        }, ButtonVariant.Primary));
        actions.Children!.Add(ViewHelpers.ActionButton(
            LuaRunEnv.isRunning
                ? ViewHelpers.L("LuaQuit", "Quit")
                : ViewHelpers.L("LuaStop", "Stop"),
            () =>
            {
                LuaRunEnv.StopLua("");
                // 对齐旧 UI StopLuaButton_Click：停止时清空日志缓冲并恢复日志打印。
                DeviceState.Shared.ClearLuaLogs();
                DeviceState.Shared.LuaLogPaused = false;
                _status = ViewHelpers.StatusText("Stopped");
                Invalidate();
            }, ButtonVariant.Danger));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcSave", "Save"), () =>
        {
            // 只有真正写盘成功（或无需写盘）才报告已保存；冲突/读写失败保留 SaveEditor 的具体错误状态。
            if (SaveEditor())
                _status = ViewHelpers.StatusText($"Saved: {_script}");
            Invalidate();
        }, ButtonVariant.Secondary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcSaveAs", "Save as"), SaveAsScript, ButtonVariant.Secondary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("LuaRefreshList", "Refresh"), () =>
        {
            SaveEditor();
            _status = ViewHelpers.StatusText("Refreshed");
            Invalidate();
        }, ButtonVariant.Secondary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("LuaOpenFolder", "Open script folder"), () =>
        {
            var dir = Path.Combine(Global.ProfilePath, "user_script_run");
            try
            {
                Directory.CreateDirectory(dir);
                // RevealFolderAsync 自身会在目录缺失或平台打开失败时写入 DeviceState（本页运行时区可见）。
                _ = PlatformOpenService.RevealFolderAsync(dir);
            }
            catch (Exception ex)
            {
                var message = ViewHelpers.StatusText($"Open script folder failed: {ex.Message}");
                _status = message;
                DeviceState.Shared.Add(message);
                Invalidate();
            }
        }, ButtonVariant.Ghost));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("LuaApiReference", "API reference"), () =>
        {
            OpenUrl(Global.apiDocumentUrl);
        }, ButtonVariant.Ghost));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("LuaGetShare", "Get scripts on community"), () =>
        {
            OpenUrl(ShareScriptsUrl);
        }, ButtonVariant.Ghost));
        actions.Style = "flex-wrap:wrap; align-items:center;";

        var create = ViewHelpers.Row();
        create.Children!.Add(newName);
        create.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("LuaNewScript", "New script"), CreateScript, ButtonVariant.Secondary));
        create.Style = "flex-wrap:wrap; align-items:center;";

        var command = new TextBox
        {
            Text = _command,
            Watermark = ViewHelpers.L("LuaSendScript", "Lua command"),
            Style = "flex:1; min-width:0; width:100%;",
        };
        command.TextChanged = text => _command = text;
        command.OnSubmit = _ => ExecuteCommand();
        var execute = ViewHelpers.ActionButton(ViewHelpers.L("ArcExecute", "Execute"), ExecuteCommand, ButtonVariant.Secondary);
        var commandRow = ViewHelpers.Row();
        commandRow.Children!.Add(command);
        commandRow.Children!.Add(execute);
        commandRow.Style = "flex-wrap:wrap; align-items:center;";

        var luaLogs = DeviceState.Shared.LuaLogs;
        var paused = DeviceState.Shared.LuaLogPaused;
        // 日志条目自身可能含 \r\n/\r（如 DeviceState/LuaRunEnv 写入的文本）；先规范换行再拼接，避免 \r\r\n 撑破日志框。
        var luaLogText = string.Join("\n", luaLogs.Select(log =>
            (log ?? "").Replace("\r\n", "\n").Replace('\r', '\n')));
        var luaLogBox = new TextBox
        {
            Text = luaLogText,
            IsReadOnly = true,
            AcceptsReturn = true,
            Style = "height:200px; --aw-textarea-height:200px; overflow:auto; align-items:flex-start; align-self:stretch; padding-top:6px; width:100%; font-family:monospace;",
        };
        var luaLogActions = ViewHelpers.Row(6);
        luaLogActions.Style = "flex-wrap:wrap; align-items:center;";
        luaLogActions.Children!.Add(ViewHelpers.Text(
            string.Format(ViewHelpers.L("ArcLuaLines", "{0} lines"), luaLogs.Count)
            + (paused ? ViewHelpers.L("ArcLuaPaused", " (paused)") : "")));
        var running = LuaRunEnv.isRunning;
        luaLogActions.Children!.Add(ViewHelpers.ActionButton(
            !running
                ? ViewHelpers.L("LuaOverload", "Reload and run")
                : paused
                    ? ViewHelpers.L("LuaContinue", "Continue print log")
                    : ViewHelpers.L("ArcLuaPause", "Pause log"),
            () =>
            {
                if (!LuaRunEnv.isRunning)
                {
                    // 对齐旧 UI PauseLuaPrintButton_Click：未运行时重载并运行当前脚本。
                    SaveEditor();
                    DeviceState.Shared.LuaLogPaused = false;
                    LuaRunEnv.New($"user_script_run/{_script}");
                    LuaRunEnv.canRun = true;
                    _status = ViewHelpers.StatusText($"Reloaded: {_script}");
                }
                else
                {
                    DeviceState.Shared.LuaLogPaused = !DeviceState.Shared.LuaLogPaused;
                }
                Invalidate();
            },
            !running || paused ? ButtonVariant.Primary : ButtonVariant.Ghost));
        luaLogActions.Children!.Add(ViewHelpers.ActionButton(
            ViewHelpers.L("ClearLog", "Clear log"),
            () =>
            {
                DeviceState.Shared.ClearLuaLogs();
                Invalidate();
            },
            ButtonVariant.Ghost));
        var luaOutput = ViewHelpers.Column(6);
        luaOutput.Children!.Add(luaLogActions);
        luaOutput.Children!.Add(luaLogBox);

        var runtime = ViewHelpers.Column(4);
        runtime.Children!.Add(ViewHelpers.Text(ViewHelpers.StatusText(_status)));
        runtime.Children!.Add(ViewHelpers.Text(string.Format(
            ViewHelpers.L("ArcRuntimeState", "Runtime: {0}"),
            LuaRunEnv.isRunning
                ? ViewHelpers.L("ArcRunning", "running")
                : ViewHelpers.L("ArcStoppedState", "stopped"))));
        foreach (var entry in DeviceState.Shared.Entries)
            runtime.Children!.Add(ViewHelpers.Text(ViewHelpers.StatusText(entry)));

        var script = ViewHelpers.Column(8);
        ViewHelpers.AddLabeled(script, ViewHelpers.L("ArcScript", "Script"), scriptCombo);
        script.Children!.Add(editor);
        script.Children!.Add(actions);
        script.Children!.Add(create);

        var stack = ViewHelpers.Column(12);
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcRuntime", "Runtime"), ViewHelpers.L("ArcRuntime", "State and recent script events"), runtime, ArcIcons.Activity));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcLuaOutput", "Lua output"), ViewHelpers.L("ArcLuaOutputDesc", "Real-time Lua print output with pause and clear"), luaOutput, ArcIcons.Terminal));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcScript", "Script"), ViewHelpers.L("ArcScript", "Edit and run a user script"), script, ArcIcons.Code));
        stack.Children!.Add(ViewHelpers.Section(ViewHelpers.L("ArcCommand", "Command"), ViewHelpers.L("ArcCommand", "Execute one line of Lua"), commandRow, ArcIcons.Terminal));
        return ViewHelpers.Section(ViewHelpers.L("ArcLua", "Lua"), ViewHelpers.L("ArcLuaDesc", "Script runtime and one-line commands"), stack, ArcIcons.Code);
    }

    private void ExecuteCommand()
    {
        if (string.IsNullOrWhiteSpace(_command)) return;
        // LuaRunEnv.RunCommand 在未运行时会直接丢弃命令；不要谎报 "Command sent"。
        var running = LuaRunEnv.isRunning;
        LuaRunEnv.RunCommand(_command);
        _status = ViewHelpers.StatusText(running
            ? "Command sent"
            : "Script is not running; command not executed");
        Invalidate();
    }

    private void LoadScript()
    {
        _editorLoaded = false;
        _editorText = "";
        _savedText = "";
        _editorMtime = DateTime.MinValue;
        _pendingAssetWrite = false;
        _editorReadFailed = false;
        _conflictMtime = DateTime.MinValue;
        EnsureEditorLoaded();
    }

    /// <summary>
    /// 对齐旧 UI MainWindow.xaml.cs:1079-1090：文件 mtime 变新时从磁盘重载；
    /// 仅当当前没有未保存编辑内容才覆盖，避免覆盖用户正在编辑的文本。
    /// 读取失败仅报错，绝不构造可写占位脚本；外部冲突时保留内存编辑。
    /// </summary>
    private void EnsureEditorLoaded()
    {
        if (_editorReadFailed || _conflictMtime != DateTime.MinValue) return;
        var path = Path.Combine(Global.ProfilePath, "user_script_run", _script);
        try
        {
            if (File.Exists(path))
            {
                var mtime = File.GetLastWriteTimeUtc(path);
                var dirty = !string.Equals(_savedText, _editorText, StringComparison.Ordinal);
                if (!_editorLoaded || (mtime > _editorMtime && !dirty))
                {
                    _editorText = File.ReadAllText(path);
                    _savedText = _editorText;
                    _editorMtime = mtime;
                    _editorLoaded = true;
                    _pendingAssetWrite = false;
                }
                return;
            }
            if (!_editorLoaded)
            {
                var asset = Global.GetAssetsFileContent($"user_script_run/{_script}");
                _editorText = asset.Length > 0
                    ? Encoding.UTF8.GetString(asset)
                    : "-- new script\r\n";
                // 内置示例不是用户未保存的编辑：_savedText 与 _editorText 一致，避免脏状态。
                _savedText = _editorText;
                _editorMtime = DateTime.MinValue;
                _editorLoaded = true;
                _pendingAssetWrite = true;
            }
        }
        catch (Exception ex)
        {
            // 读取失败仅报错：不构造 "-- new script" 占位，也不要置 _pendingAssetWrite，
            // 否则后续 SaveEditor 会把占位文本写回真实路径覆盖原脚本。
            _editorLoaded = false;
            _editorText = "";
            _savedText = "";
            _editorMtime = DateTime.MinValue;
            _pendingAssetWrite = false;
            _conflictMtime = DateTime.MinValue;
            var message = $"Read script failed: {ex.Message}";
            _status = ViewHelpers.StatusText(message);
            if (!_editorReadFailed)
                DeviceState.Shared.Add(ViewHelpers.StatusText(message));
            _editorReadFailed = true;
        }
    }

    /// <summary>返回是否成功落盘（或无需写盘）；冲突、读失败与写失败均返回 false 并保留具体错误状态。</summary>
    private bool SaveEditor()
    {
        // 读取失败时禁止写盘，避免覆盖无法读取的原脚本。
        if (_editorReadFailed) return false;
        var dirty = !string.Equals(_savedText, _editorText, StringComparison.Ordinal);
        // 内置示例尚未落盘时也走一次复查，确保首次运行/关闭时用户脚本目录有该文件。
        if (!dirty && !_pendingAssetWrite) return true;
        try
        {
            var dir = Path.Combine(Global.ProfilePath, "user_script_run");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, _script);
            if (File.Exists(path))
            {
                var currentMtime = File.GetLastWriteTimeUtc(path);
                // 写盘前复查目标文件 mtime：外部新建/修改了同名脚本时，绝不用旧示例或旧缓冲覆盖。
                if (currentMtime > _editorMtime)
                {
                    if (!dirty)
                    {
                        // 无未保存编辑：安全跟进磁盘内容，不覆盖任何用户输入。
                        _editorText = File.ReadAllText(path);
                        _savedText = _editorText;
                        _editorMtime = currentMtime;
                        _editorLoaded = true;
                        _pendingAssetWrite = false;
                        Invalidate();
                        return true;
                    }
                    // 存在未保存编辑：保留内存内容并提示冲突，可另存为新脚本，绝不静默覆盖或丢弃。
                    if (_conflictMtime != currentMtime)
                    {
                        _conflictMtime = currentMtime;
                        var message = $"Script changed externally: {_script}; keeping unsaved edits (use Save as)";
                        _status = ViewHelpers.StatusText(message);
                        DeviceState.Shared.Add(ViewHelpers.StatusText(message));
                        Invalidate();
                    }
                    return false;
                }
                if (_conflictMtime != DateTime.MinValue) return false;
                if (!dirty)
                {
                    _pendingAssetWrite = false;
                    return true;
                }
            }
            File.WriteAllText(path, _editorText);
            _savedText = _editorText;
            _editorMtime = File.GetLastWriteTimeUtc(path);
            _pendingAssetWrite = false;
            _conflictMtime = DateTime.MinValue;
            return true;
        }
        catch (Exception ex)
        {
            var message = ViewHelpers.StatusText($"Save script failed: {ex.Message}");
            _status = message;
            DeviceState.Shared.Add(message);
            if (_mounted) Invalidate();
            return false;
        }
    }

    /// <summary>把当前内存中的编辑内容另存为新脚本，用于外部冲突时保留未保存编辑。</summary>
    private void SaveAsScript()
    {
        if (_editorReadFailed)
        {
            _status = ViewHelpers.StatusText("Save script failed: current script could not be read");
            Invalidate();
            return;
        }
        var name = _newScriptName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            _status = ViewHelpers.L("LuaNoName", "Please enter file name!");
            Invalidate();
            return;
        }
        var status = ScriptFileStore.CreateChecked(
            ScriptFileStore.UserScriptRunKind, name, out var created, out var error);
        if (status != ScriptFileStore.CreateStatus.Success)
        {
            _status = status switch
            {
                ScriptFileStore.CreateStatus.EmptyName => ViewHelpers.L("LuaNoName", "Please enter file name!"),
                ScriptFileStore.CreateStatus.Exists => ViewHelpers.L("LuaExist", "File is exist!"),
                _ => $"{ViewHelpers.L("LuaCreateFail", "Create file failed, please check.")} {error}".Trim(),
            };
            Invalidate();
            return;
        }
        var path = Path.Combine(Global.ProfilePath, "user_script_run", created! + ".lua");
        try
        {
            File.WriteAllText(path, _editorText);
            _script = created! + ".lua";
            _newScriptName = "";
            LoadScript();
            Global.setting.runScript = Path.GetFileNameWithoutExtension(_script);
            Global.setting.Save();
            Global.RefreshLuaScriptList();
            _status = ViewHelpers.StatusText($"Saved as: {_script}");
        }
        catch (Exception ex)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            var message = ViewHelpers.StatusText($"Save script failed: {ex.Message}");
            _status = message;
            DeviceState.Shared.Add(message);
        }
        Invalidate();
    }

    private void CreateScript()
    {
        // 对齐旧 UI LuaNoName/LuaExist/LuaCreateFail：空名、重名、非法名均提示，不静默切换或覆盖。
        var name = _newScriptName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            _status = ViewHelpers.L("LuaNoName", "Please enter file name!");
            Invalidate();
            return;
        }
        // 存在未解决的外部冲突且内存有编辑时，把当前编辑内容另存为新脚本，避免切换时丢失。
        if (_conflictMtime != DateTime.MinValue
            && !string.Equals(_savedText, _editorText, StringComparison.Ordinal))
        {
            SaveAsScript();
            return;
        }
        SaveEditor();
        var status = ScriptFileStore.CreateChecked(
            ScriptFileStore.UserScriptRunKind, name, out var created, out var error);
        if (status != ScriptFileStore.CreateStatus.Success)
        {
            _status = status switch
            {
                ScriptFileStore.CreateStatus.EmptyName => ViewHelpers.L("LuaNoName", "Please enter file name!"),
                ScriptFileStore.CreateStatus.Exists => ViewHelpers.L("LuaExist", "File is exist!"),
                _ => $"{ViewHelpers.L("LuaCreateFail", "Create file failed, please check.")} {error}".Trim(),
            };
            Invalidate();
            return;
        }
        _script = created!;
        LoadScript();
        _newScriptName = "";
        Global.setting.runScript = Path.GetFileNameWithoutExtension(_script);
        Global.setting.Save();
        Global.RefreshLuaScriptList();
        _status = ViewHelpers.StatusText($"Created: {_script}");
        Invalidate();
    }

    private static string ResolveInitialScript()
    {
        var configured = Global.setting.runScript;
        if (string.IsNullOrWhiteSpace(configured)) return "example.lua";
        return configured.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)
            ? configured
            : configured + ".lua";
    }

    private void OpenUrl(string? url)
    {
        if (!PlatformOpenService.IsSafeHttpUrl(url, out var safeUrl)) return;
        _ = PlatformOpenService.OpenUrlAsync(safeUrl);
    }

    private static string[] ListScripts()
    {
        var dir = Path.Combine(Global.ProfilePath, "user_script_run");
        if (!Directory.Exists(dir)) return new[] { "example.lua" };

        var scripts = Directory.GetFiles(dir, "*.lua", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => name!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        return scripts.Length == 0 ? new[] { "example.lua" } : scripts;
    }
}
