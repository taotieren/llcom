using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

/// <summary>
/// 旧 UI 设置窗口中的脚本编辑区：选择、编辑、保存、新建、打开目录、API。
/// </summary>
public sealed class ScriptEditorPanel : Component
{
    private readonly string _kind;
    private readonly bool _isSend;
    private string _script;
    private string _text;
    private string _savedText;
    private DateTime _editorMtime;
    private string _newName = "";
    private string _testInput = "uart data";
    private bool _testHex;
    private string _testResult = "";

    public ScriptEditorPanel(string kind, string script)
    {
        _kind = kind;
        _isSend = kind == "user_script_send_convert";
        _script = string.IsNullOrWhiteSpace(script) ? "default" : script;
        _text = ScriptFileStore.Read(kind, _script);
        _savedText = _text;
        _editorMtime = GetFileMtime();
        _testHex = _isSend ? Global.setting.luaTestHex : Global.setting.luaTestHexRev;
    }

    protected override void OnUnmount()
    {
        // 切换到其他工具页签或关闭程序时，保存当前脚本尚未落盘的编辑内容。
        SaveIfChanged();
    }

    protected override Node Build()
    {
        var scripts = ScriptCatalog.List(_kind);
        var scriptIndex = Array.FindIndex(scripts, s => s == _script);
        if (scriptIndex < 0)
        {
            // 当前脚本已被外部删除：先保存未落盘的编辑，绝不直接覆写 _text 丢内容。
            if (SaveIfChanged())
            {
                scriptIndex = 0;
                _script = scripts[0];
                _text = ScriptFileStore.Read(_kind, _script);
                _savedText = _text;
                _editorMtime = GetFileMtime();
                ApplySelection();
            }
            else
            {
                // 保存失败时保留内存编辑与原脚本选择，待用户处理。
                scriptIndex = 0;
            }
        }
        else if (!string.Equals(scripts[scriptIndex], _script, StringComparison.Ordinal))
        {
            _script = scripts[scriptIndex];
            _text = ScriptFileStore.Read(_kind, _script);
            _savedText = _text;
            _editorMtime = GetFileMtime();
        }
        // 每次重建（切页/切回设置页）时检测外部修改并重载，但绝不覆盖未保存的编辑内容。
        ReloadIfExternallyModified();

        var scriptCombo = new ComboBox
        {
            ItemsSource = scripts,
            DefaultSelectedIndex = scriptIndex,
            Style = "width:100%;",
        };
        scriptCombo.SelectedIndexChanged = index =>
        {
            if (index < 0 || index >= scripts.Length) return;
            // 对齐旧 UI：切换脚本前先保存上一个脚本的编辑内容。
            SaveIfChanged();
            if (scripts[index] == _script) return;
            _script = scripts[index];
            _text = ScriptFileStore.Read(_kind, _script);
            _savedText = _text;
            _editorMtime = GetFileMtime();
            ApplySelection();
            Invalidate();
        };

        var editor = new TextBox
        {
            Text = _text,
            Watermark = "-- Lua script",
            AcceptsReturn = true,
            Style = "height:180px; --aw-textarea-height:180px; overflow:auto; align-items:flex-start; align-self:stretch; font-family:monospace; font-size:12px;",
        };
        // 文本变更即自动保存；失焦时内容已落盘，无需额外焦点事件。
        editor.TextChanged = text =>
        {
            _text = text;
            SaveIfChanged();
        };

        var newName = new TextBox
        {
            Text = _newName,
            Watermark = ViewHelpers.L("LuaFileName", "File name"),
            Style = "width:140px;",
        };
        newName.TextChanged = text => _newName = text;

        var testInput = new TextBox
        {
            Text = _testInput,
            Watermark = ViewHelpers.L("ArcPayload", "Test input"),
            Style = "width:180px;",
        };
        testInput.TextChanged = text => _testInput = text;

        var testHex = new CheckBox { DefaultIsChecked = _testHex };
        testHex.IsCheckedChanged = value =>
        {
            _testHex = value ?? false;
            if (_isSend) Global.setting.luaTestHex = _testHex;
            else Global.setting.luaTestHexRev = _testHex;
            Global.setting.Save();
        };
        // 标签放进 CheckBox.Children（label part），点文字与点小方块等价。
        testHex.Children = new NodeList { new Span(ViewHelpers.L("ArcHex", "HEX")) };

        var actions = ViewHelpers.Row(6);
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcSave", "Save"), () =>
        {
            if (!Save()) Invalidate();
        }, ButtonVariant.Primary));
        actions.Children!.Add(testInput);
        actions.Children!.Add(testHex);
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("SettingLuaTestScript", "Test script"), Test, ButtonVariant.Secondary));
        actions.Children!.Add(newName);
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("LuaNewScript", "New script"), Create, ButtonVariant.Secondary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("LuaOpenFolder", "Open script folder"), OpenFolder, ButtonVariant.Ghost));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("LuaApiReference", "API reference"), () =>
        {
            _ = PlatformOpenService.OpenUrlAsync(Global.apiDocumentUrl);
        }, ButtonVariant.Ghost));
        actions.Style = "flex-wrap:wrap;";

        var body = ViewHelpers.Column(6);
        ViewHelpers.AddLabeled(body, ViewHelpers.L(_isSend ? "SettingSendLuaScript" : "SettingRecvLuaScript", "Lua script"), scriptCombo);
        body.Children!.Add(editor);
        body.Children!.Add(actions);
        if (!string.IsNullOrWhiteSpace(_testResult))
            body.Children!.Add(ViewHelpers.Text(_testResult));

        return ViewHelpers.Section(
            ViewHelpers.L(_isSend ? "SettingSendLuaScript" : "SettingRecvLuaScript", "Lua script"),
            _isSend
                ? ViewHelpers.L("ArcSendScriptDesc", "Runs before sending; return bytes or a byte table.")
                : ViewHelpers.L("ArcRecvScriptDesc", "Runs before displaying received data."),
            body,
            ArcIcons.Code);
    }

    private void ApplySelection()
    {
        if (_isSend) Global.setting.sendScript = _script;
        else Global.setting.recvScript = _script;
        Global.setting.Save();
    }

    /// <summary>
    /// 仅当当前编辑文本与上次落盘文本不同才自动保存，避免无变化的重复写盘。
    /// </summary>
    private bool SaveIfChanged()
    {
        if (string.Equals(_savedText, _text, StringComparison.Ordinal)) return true;
        return Save(notify: false);
    }

    private DateTime GetFileMtime()
    {
        try
        {
            var path = ScriptFileStore.GetPath(_kind, _script);
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>对齐旧 UI Window_Activated：文件 mtime 变新且当前无未保存编辑时重载。</summary>
    private void ReloadIfExternallyModified()
    {
        if (!string.Equals(_savedText, _text, StringComparison.Ordinal)) return;
        try
        {
            var path = ScriptFileStore.GetPath(_kind, _script);
            if (!File.Exists(path)) return;
            var mtime = File.GetLastWriteTimeUtc(path);
            if (mtime <= _editorMtime) return;
            _text = File.ReadAllText(path);
            _savedText = _text;
            _editorMtime = mtime;
            Llcom.Arc.LuaEnv.LuaLoader.ClearRun();
        }
        catch (Exception ex)
        {
            // 外部修改重载失败必须可见，避免静默吞掉异常后界面长期停留在旧内容。
            DeviceState.Shared.Add(string.Format(
                ViewHelpers.L("ArcStatusReloadScriptFailed", "Reload script failed: {0}"),
                $"{_script} ({ex.Message})"));
        }
    }

    private bool Save(bool notify = true)
    {
        try
        {
            ScriptFileStore.Write(_kind, _script, _text);
            Llcom.Arc.LuaEnv.LuaLoader.ClearRun();
            _savedText = _text;
            _editorMtime = GetFileMtime();
            if (notify) DeviceState.Shared.Add(ViewHelpers.StatusText($"Saved script: {_script}"));
            return true;
        }
        catch (Exception ex)
        {
            var message = $"Save script failed: {ex.Message}";
            DeviceState.Shared.Add(ViewHelpers.StatusText(message));
            _testResult = $"{ViewHelpers.L("ErrorScript", "Lua script error:")}\r\n{message}";
            return false;
        }
    }

    private void Test()
    {
        try
        {
            // 保存失败时中止测试，避免用磁盘上的旧脚本得到误导性结果。
            if (!Save())
            {
                Invalidate();
                return;
            }
            var result = ScriptTestService.Run(_kind, _script, _testInput, _testHex, out var error);
            _testResult = !string.IsNullOrWhiteSpace(error)
                ? $"{ViewHelpers.L("ErrorScript", "Lua script error:")}\r\n{error}"
                : $"HEX: {Global.Byte2Hex(result, " ")}\r\nTEXT: {Global.GetEncoding().GetString(result)}";
        }
        catch (Exception ex)
        {
            _testResult = $"{ViewHelpers.L("ErrorScript", "Lua script error:")}\r\n{ex}";
        }
        Invalidate();
    }

    private void Create()
    {
        // 对齐旧 UI LuaNoName/LuaExist/LuaCreateFail：空名、重名、非法名均提示且不切换/覆盖已有脚本。
        if (string.IsNullOrWhiteSpace(_newName))
        {
            _testResult = ViewHelpers.L("LuaNoName", "Please enter file name!");
            Invalidate();
            return;
        }
        // 新建前先保存当前编辑；保存失败时中止，避免丢编辑或基于旧状态创建。
        if (!SaveIfChanged())
        {
            Invalidate();
            return;
        }
        var status = ScriptFileStore.CreateChecked(_kind, _newName, out var created, out var error);
        if (status != ScriptFileStore.CreateStatus.Success)
        {
            _testResult = status switch
            {
                ScriptFileStore.CreateStatus.EmptyName => ViewHelpers.L("LuaNoName", "Please enter file name!"),
                ScriptFileStore.CreateStatus.Exists => ViewHelpers.L("LuaExist", "File is exist!"),
                _ => $"{ViewHelpers.L("LuaCreateFail", "Create file failed, please check.")} {error}".Trim(),
            };
            Invalidate();
            return;
        }
        _script = created!;
        _newName = "";
        _testResult = "";
        _text = ScriptFileStore.Read(_kind, _script);
        _savedText = _text;
        _editorMtime = GetFileMtime();
        ApplySelection();
        Invalidate();
    }

    private void OpenFolder()
    {
        var dir = ScriptCatalog.DirectoryFor(_kind);
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            DeviceState.Shared.Add(string.Format(
                ViewHelpers.L("ArcStatusOpenScriptFolderFailed", "Open script folder failed: {0}"),
                $"{dir} ({ex.Message})"));
            return;
        }
        // RevealFolderAsync 会 await 平台结果并在失败时写入可复制目录路径与排障提示。
        _ = PlatformOpenService.RevealFolderAsync(dir);
    }
}
