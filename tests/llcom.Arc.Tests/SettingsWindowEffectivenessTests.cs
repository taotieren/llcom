using System.Collections;
using System.Globalization;
using System.IO.Ports;
using System.Reflection;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Newtonsoft.Json.Linq;
using Xunit;
using ArcButton = AwA.Arc.Button;

namespace Llcom.Arc.Tests;

/// <summary>
/// 设置窗口（SettingsPage + ScriptEditorPanel）逐控件真实行为回归。
/// <para>
/// 通过反射驱动真实 Build() 生成的控件回调，验证串口参数持久化与回滚提示、
/// 所有显示/行为开关的落盘与可点击标签、日志目录反馈，以及 Lua 脚本编辑器的
/// 选择/自动保存/新建/测试/外部修改重载/失败可见性。
/// 不依赖真实串口、桌面渲染后端或外部文件管理器。
/// </para>
/// </summary>
[CollectionDefinition("SettingsWindowEffectiveness", DisableParallelization = true)]
public sealed class SettingsWindowEffectivenessCollection { }

[Collection("SettingsWindowEffectiveness")]
public sealed class SettingsWindowEffectivenessTests : IDisposable
{
    private const string SendKind = "user_script_send_convert";

    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private readonly string _savedCulture = LanguageService.Instance.Culture;
    private readonly int _savedBaudRate = Global.setting.baudRate;
    private readonly int _savedParity = Global.setting.parity;
    private readonly int _savedDataBits = Global.setting.dataBits;
    private readonly int _savedStopBit = Global.setting.stopBit;
    private readonly int _savedEncoding = Global.setting.encoding;
    private readonly int _savedTimeout = Global.setting.timeout;
    private readonly uint _savedMaxLength = Global.setting.maxLength;
    private readonly int _savedShowHexFormat = Global.setting.showHexFormat;
    private readonly string _savedTheme = Global.setting.theme;
    private readonly bool _savedAutoReconnect = Global.setting.autoReconnect;
    private readonly bool _savedHexSend = Global.setting.hexSend;
    private readonly bool _savedExtraEnter = Global.setting.extraEnter;
    private readonly bool _savedShowSend = Global.setting.showSend;
    private readonly bool _savedShowSendRaw = Global.setting.showSendRaw;
    private readonly bool _savedBitDelay = Global.setting.bitDelay;
    private readonly bool _savedTerminal = Global.setting.terminal;
    private readonly bool _savedEnableSymbol = Global.setting.EnableSymbol;
    private readonly bool _savedDisableLog = Global.setting.DisableLog;
    private readonly bool _savedTopmost = Global.setting.topmost;
    private readonly bool _savedLuaTestHex = Global.setting.luaTestHex;
    private readonly bool _savedLuaTestHexRev = Global.setting.luaTestHexRev;
    private readonly string _savedSendScript = Global.setting.sendScript;
    private readonly string _savedRecvScript = Global.setting.recvScript;
    private readonly List<string> _tempScripts = new();

    public SettingsWindowEffectivenessTests()
    {
        LanguageService.Instance.Load("en-US");
        DeviceState.Shared.Clear();
    }

    public void Dispose()
    {
        Global.setting.baudRate = _savedBaudRate;
        Global.setting.parity = _savedParity;
        Global.setting.dataBits = _savedDataBits;
        Global.setting.stopBit = _savedStopBit;
        Global.setting.encoding = _savedEncoding;
        Global.setting.timeout = _savedTimeout;
        Global.setting.maxLength = _savedMaxLength;
        Global.setting.showHexFormat = _savedShowHexFormat;
        Global.setting.theme = _savedTheme;
        Global.setting.autoReconnect = _savedAutoReconnect;
        Global.setting.hexSend = _savedHexSend;
        Global.setting.extraEnter = _savedExtraEnter;
        Global.setting.showSend = _savedShowSend;
        Global.setting.showSendRaw = _savedShowSendRaw;
        Global.setting.bitDelay = _savedBitDelay;
        Global.setting.terminal = _savedTerminal;
        Global.setting.EnableSymbol = _savedEnableSymbol;
        Global.setting.DisableLog = _savedDisableLog;
        Global.setting.topmost = _savedTopmost;
        Global.setting.luaTestHex = _savedLuaTestHex;
        Global.setting.luaTestHexRev = _savedLuaTestHexRev;
        Global.setting.sendScript = _savedSendScript;
        Global.setting.recvScript = _savedRecvScript;
        Global.setting.Save();
        ThemeService.Apply(_savedTheme);
        LuaLoader.ClearRun();
        foreach (var path in _tempScripts)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
        if (!string.Equals(LanguageService.Instance.Culture, _savedCulture, StringComparison.Ordinal))
            LanguageService.Instance.Load(_savedCulture);
        DeviceState.Shared.Clear();
    }

    #region 串口参数与输入有效性

    [Fact]
    public void SettingsPage_SerialParams_PersistToSettingsJsonAndRefreshOnBuild()
    {
        var page = new SettingsPage();
        Call(page, "OnMount");
        try
        {
            var root = Build(page);
            var parityValues = SettingsPage.GetParityOptions().Values;
            var stopValues = SettingsPage.GetStopBitOptions().Values;
            var encodingCodes = SettingsPage.GetEncodingOptions().Codes;

            var parity = FindCombo(root, c => ItemsMatch(c, SettingsPage.GetParityOptions().Labels));
            var dataBits = FindCombo(root, c => ItemsMatch(c, new object?[] { 5, 6, 7, 8 }));
            var stopBits = FindCombo(root, c => ItemsMatch(c, SettingsPage.GetStopBitOptions().Labels));
            var encoding = FindCombo(root, c => ItemsMatch(c, SettingsPage.GetEncodingOptions().Labels));
            var baud = FindTextBox(root, "115200");
            var timeout = FindTextBox(root, "50");
            var maxLength = FindTextBox(root, "10240");

            Assert.Equal(Math.Max(0, Array.IndexOf(parityValues, _savedParity)), IntProp(parity, "DefaultSelectedIndex"));
            Assert.Equal(Math.Max(0, Array.IndexOf(new[] { 5, 6, 7, 8 }, _savedDataBits)), IntProp(dataBits, "DefaultSelectedIndex"));
            Assert.Equal(Math.Max(0, Array.IndexOf(stopValues, _savedStopBit)), IntProp(stopBits, "DefaultSelectedIndex"));
            Assert.Equal(Math.Max(0, Array.IndexOf(encodingCodes, _savedEncoding)), IntProp(encoding, "DefaultSelectedIndex"));
            Assert.Equal(_savedBaudRate.ToString(CultureInfo.InvariantCulture), StringProp(baud, "Text"));
            Assert.Equal(_savedTimeout.ToString(CultureInfo.InvariantCulture), StringProp(timeout, "Text"));
            Assert.Equal(_savedMaxLength.ToString(CultureInfo.InvariantCulture), StringProp(maxLength, "Text"));

            var parityIndex = Math.Max(0, Array.IndexOf(parityValues, (int)Parity.Odd));
            var dataBitsIndex = 2; // 7
            var stopIndex = Math.Max(0, Array.IndexOf(stopValues, (int)StopBits.Two));
            var encodingIndex = Math.Max(0, Array.IndexOf(encodingCodes, 1252));

            SelectCombo(parity, parityIndex);
            SelectCombo(dataBits, dataBitsIndex);
            SelectCombo(stopBits, stopIndex);
            SelectCombo(encoding, encodingIndex);
            SetText(timeout, "125");
            SetText(maxLength, "4096");

            Assert.Equal(parityValues[parityIndex], Global.setting.parity);
            Assert.Equal(7, Global.setting.dataBits);
            Assert.Equal(stopValues[stopIndex], Global.setting.stopBit);
            Assert.Equal(encodingCodes[encodingIndex], Global.setting.encoding);
            Assert.Equal(125, Global.setting.timeout);
            Assert.Equal(4096u, Global.setting.maxLength);

            var saved = SavedSettings();
            Assert.Equal(parityValues[parityIndex], saved["parity"]!.Value<int>());
            Assert.Equal(7, saved["dataBits"]!.Value<int>());
            Assert.Equal(stopValues[stopIndex], saved["stopBit"]!.Value<int>());
            Assert.Equal(encodingCodes[encodingIndex], saved["encoding"]!.Value<int>());
            Assert.Equal(125, saved["timeout"]!.Value<int>());
            Assert.Equal(4096u, saved["maxLength"]!.Value<uint>());

            // 再次 Build 时控件显示持久化后的配置，而不是旧值。
            var rebuilt = Build(page);
            Assert.Equal(parityIndex, IntProp(
                FindCombo(rebuilt, c => ItemsMatch(c, SettingsPage.GetParityOptions().Labels)),
                "DefaultSelectedIndex"));
            Assert.Equal("125", StringProp(FindTextBox(rebuilt, "50"), "Text"));
            Assert.Equal("4096", StringProp(FindTextBox(rebuilt, "10240"), "Text"));
        }
        finally
        {
            Call(page, "OnUnmount");
        }
    }

    [Fact]
    public void SettingsPage_BaudText_ValidAppliesAndInvalidReportsVisibleError()
    {
        var page = new SettingsPage();
        Call(page, "OnMount");
        try
        {
            var root = Build(page);
            var baud = FindTextBox(root, "115200");
            DeviceState.Shared.Clear();

            // 非数字：不得静默忽略，也不得把输入框留在与配置不一致的状态。
            SetText(baud, "not-a-baud");
            Assert.Equal(_savedBaudRate, Global.setting.baudRate);
            Assert.Equal(_savedBaudRate.ToString(CultureInfo.InvariantCulture), StringProp(baud, "Text"));
            Assert.Contains(DeviceState.Shared.Entries,
                e => e.Contains(L("OtherRateFail", "Invalid baud rate"), StringComparison.Ordinal));

            // 越界数字：TryApplyBaudRate 返回标准失败提示并回滚。
            DeviceState.Shared.Clear();
            SetText(baud, "99999999");
            Assert.Equal(_savedBaudRate, Global.setting.baudRate);
            Assert.Equal(_savedBaudRate.ToString(CultureInfo.InvariantCulture), StringProp(baud, "Text"));
            Assert.Contains(DeviceState.Shared.Entries,
                e => e.Contains(L("OtherRateFail", "Custom baud rate set fail."), StringComparison.Ordinal)
                    && e.Contains("99999999", StringComparison.Ordinal));

            // 合法数字：真实写入并持久化，无错误提示。
            DeviceState.Shared.Clear();
            SetText(baud, "57600");
            Assert.Equal(57600, Global.setting.baudRate);
            Assert.Equal(57600, SavedSettings()["baudRate"]!.Value<int>());
            Assert.DoesNotContain(DeviceState.Shared.Entries,
                e => e.Contains(L("OtherRateFail", "Custom baud rate set fail."), StringComparison.Ordinal));
        }
        finally
        {
            Call(page, "OnUnmount");
        }
    }

    [Fact]
    public void SettingsPage_UpdateSerialFailure_RollsBackControlSettingAndShowsMessage()
    {
        var page = new SettingsPage();
        var root = Build(page);
        var parity = FindCombo(root, c => ItemsMatch(c, SettingsPage.GetParityOptions().Labels));
        var expectedIndex = Math.Max(0, Array.IndexOf(SettingsPage.GetParityOptions().Values, Global.setting.parity));
        DeviceState.Shared.Clear();

        // -1 在任何平台都是非法校验值，直接触发 TryApplySerialParam 的失败/回滚分支，无需真实硬件。
        Call(page, "UpdateSerial", Uart.SerialParam.Parity, -1, parity);

        Assert.Equal(_savedParity, Global.setting.parity);
        Assert.Contains(DeviceState.Shared.Entries, e => e.Contains("Parity invalid value: -1", StringComparison.Ordinal));
        Assert.Equal(expectedIndex, IntProp(parity, "DefaultSelectedIndex"));
        Assert.Equal(expectedIndex, IntProp(parity, "SelectedIndex"));
    }

    [Fact]
    public void SettingsPage_ExternalSettingsChanged_RefreshesRenderedControls()
    {
        var page = new SettingsPage();
        Call(page, "OnMount");
        try
        {
            Build(page);
            var nextBaud = _savedBaudRate == 230400 ? 115200 : 230400;
            Global.setting.baudRate = nextBaud;
            Global.setting.showHexFormat = (_savedShowHexFormat + 1) % 3;
            Global.setting.Save();

            var rebuilt = Build(page);
            Assert.Equal(nextBaud.ToString(CultureInfo.InvariantCulture),
                StringProp(FindTextBox(rebuilt, "115200"), "Text"));
            Assert.Equal(Global.setting.showHexFormat, IntProp(
                FindCombo(rebuilt, c => ItemsMatch(c, new[]
                {
                    L("ArcDisplayBoth", "Text + Hex"),
                    L("ArcDisplayText", "Text"),
                    L("ArcDisplayHex", "Hex"),
                })), "DefaultSelectedIndex"));
        }
        finally
        {
            Call(page, "OnUnmount");
        }
    }

    #endregion

    #region 显示与行为开关

    [Fact]
    public void SettingsPage_TogglesAndSelectors_PersistAndKeepClickableLabels()
    {
        var root = Build(new SettingsPage());
        (string Key, string Fallback, Func<bool> Get, string JsonKey)[] toggles =
        {
            ("ArcAutoReconnect", "Auto reconnect", () => Global.setting.autoReconnect, "autoReconnect"),
            ("ArcHexSend", "Hex send", () => Global.setting.hexSend, "hexSend"),
            ("ArcExtraEnter", "+CRLF", () => Global.setting.extraEnter, "extraEnter"),
            ("ArcShowSend", "Show sent data", () => Global.setting.showSend, "showSend"),
            ("ArcShowSendRaw", "Show raw send", () => Global.setting.showSendRaw, "showSendRaw"),
            ("ArcBitDelay", "Split by timeout", () => Global.setting.bitDelay, "bitDelay"),
            ("ArcTerminal", "Terminal mode", () => Global.setting.terminal, "terminal"),
            ("ArcEnableSymbol", "Show symbols", () => Global.setting.EnableSymbol, "EnableSymbol"),
            ("ArcDisableLog", "Disable log", () => Global.setting.DisableLog, "DisableLog"),
            ("ArcTopmost", "Always on top", () => Global.setting.topmost, "topmost"),
        };

        var boxes = Walk(root).OfType<CheckBox>().ToArray();
        Assert.Equal(toggles.Length, boxes.Length);

        foreach (var (key, fallback, get, jsonKey) in toggles)
        {
            var label = L(key, fallback);
            var box = Assert.Single(boxes, b => TextOf(b) == label);
            Assert.NotNull(box.Children);
            // 标签是包在 Span 里的：与 CheckBoxLabelClickableTests 一致，按子节点子树提取 TextNode 文本。
            Assert.Contains(box.Children!.Cast<Node>(), c => TextOf(c) == label);

            var original = get();
            SetChecked(box, !original);
            Assert.Equal(!original, get());
            Assert.Equal(!original, SavedSettings()[jsonKey]!.Value<bool>());
        }

        var display = FindCombo(root, c => ItemsMatch(c, new[]
        {
            L("ArcDisplayBoth", "Text + Hex"),
            L("ArcDisplayText", "Text"),
            L("ArcDisplayHex", "Hex"),
        }));
        SelectCombo(display, 2);
        Assert.Equal(2, Global.setting.showHexFormat);
        Assert.Equal(2, SavedSettings()["showHexFormat"]!.Value<int>());

        var theme = FindCombo(root, c => ItemsMatch(c, new[]
        {
            L("ArcThemeLight", "Light"),
            L("ArcThemeDark", "Dark"),
            L("ArcThemeSystem", "System"),
        }));
        SelectCombo(theme, 1);
        Assert.Equal(ThemeService.Dark, Global.setting.theme);
        Assert.Equal(ThemeService.Dark, SavedSettings()["theme"]!.Value<string>());
        Assert.Contains(DeviceState.Shared.Entries,
            e => e.Contains(L("ArcThemeSaved", "Theme saved and applied"), StringComparison.Ordinal));
    }

    [Fact]
    public void SettingsPage_LogFolderButton_WiredToRevealWithFailurePath()
    {
        var root = Build(new SettingsPage());
        var button = FindButton(root, L("ArcOpenLogFolder", "Open log folder"));
        Assert.NotNull(Prop<Delegate>(button, "OnClick"));

        var source = File.ReadAllText(Path.Combine(RepoRoot(), "llcom.Arc", "Views", "SettingsPage.cs"));
        Assert.Contains("Directory.CreateDirectory(dir)", source, StringComparison.Ordinal);
        Assert.Contains("await PlatformServices.Detached.Launcher.RevealAsync(dir)", source, StringComparison.Ordinal);
        Assert.Contains("ReportRevealFailure(dir, null)", source, StringComparison.Ordinal);
        Assert.Contains("ReportRevealFailure(dir, ex.Message)", source, StringComparison.Ordinal);

        DeviceState.Shared.Clear();
        var dir = Path.Combine(Global.ProfilePath, Logger.LogDirectoryName);
        Call(typeof(SettingsPage), "ReportRevealFailure", dir, null);
        Assert.Contains(DeviceState.Shared.Entries,
            e => e.Contains(dir, StringComparison.Ordinal)
                && e.Contains(L("ArcStatusOpenUrlFailed", "Open URL failed: {0}").Split('{')[0].Trim(), StringComparison.Ordinal));
    }

    #endregion

    #region Lua 脚本编辑器

    [Fact]
    public void ScriptEditorPanel_SelectEditTestCreate_UseRealStoresAndReportErrors()
    {
        var first = CreateScript(SendKind, "-- first\r\n");
        var second = CreateScript(SendKind, "-- second\r\n");
        var createdName = "test-created-" + Guid.NewGuid().ToString("N");
        _tempScripts.Add(ScriptFileStore.GetPath(SendKind, createdName));

        var panel = new ScriptEditorPanel(SendKind, first);
        var root = Build(panel);
        var combo = Assert.Single(Walk(root).OfType<ComboBox>());
        var editor = FindTextBox(root, "-- Lua script");
        var testInput = FindTextBox(root, L("ArcPayload", "Test input"));
        var newName = FindTextBox(root, L("LuaFileName", "File name"));

        Assert.NotNull(Prop<Delegate>(FindButton(root, L("ArcSave", "Save")), "OnClick"));
        var testButton = FindButton(root, L("SettingLuaTestScript", "Test script"));
        Assert.NotNull(Prop<Delegate>(testButton, "OnClick"));
        var newButton = FindButton(root, L("LuaNewScript", "New script"));
        Assert.NotNull(Prop<Delegate>(newButton, "OnClick"));
        Assert.NotNull(Prop<Delegate>(FindButton(root, L("LuaOpenFolder", "Open script folder")), "OnClick"));
        Assert.NotNull(Prop<Delegate>(FindButton(root, L("LuaApiReference", "API reference")), "OnClick"));

        // 选择脚本：先触发编辑落盘，再切换；验证旧脚本先保存、新脚本重载并持久化 sendScript。
        var secondIndex = Items(combo).ToList().IndexOf(second);
        Assert.True(secondIndex >= 0);
        SetChecked(Assert.Single(Walk(root).OfType<CheckBox>()), true);
        Assert.True(Global.setting.luaTestHex);
        Assert.True(SavedSettings()["luaTestHex"]!.Value<bool>());

        SetText(editor, "-- first edited\r\n");
        Assert.Equal("-- first edited\r\n", File.ReadAllText(ScriptFileStore.GetPath(SendKind, first)));

        SelectCombo(combo, secondIndex);
        Assert.Equal("-- first edited\r\n", File.ReadAllText(ScriptFileStore.GetPath(SendKind, first)));
        Assert.Equal(second, Global.setting.sendScript);
        Assert.Equal(second, SavedSettings()["sendScript"]!.Value<string>());
        // SelectedIndexChanged 内部会 Invalidate() 重建控件树，需从新树读取刷新后的编辑器。
        editor = FindTextBox(Build(panel), "-- Lua script");
        Assert.Equal("-- second\r\n", StringProp(editor, "Text"));

        // 编辑自动保存 + 测试脚本真实执行 Lua。
        SetText(editor, "-- return XYZ\r\nreturn 'XYZ'\r\n");
        Assert.Equal("-- return XYZ\r\nreturn 'XYZ'\r\n", File.ReadAllText(ScriptFileStore.GetPath(SendKind, second)));
        SetText(testInput, "41 42 43");
        Click(testButton);
        var result = GetField<string>(panel, "_testResult");
        Assert.Contains("58 59 5A", result, StringComparison.Ordinal);

        // 脚本语法错误可见，不显示误导性的 HEX 成功结果。
        SetText(editor, "this is not valid lua !!!");
        Click(testButton);
        result = GetField<string>(panel, "_testResult");
        Assert.Contains(L("ErrorScript", "Lua script error:"), result, StringComparison.Ordinal);
        Assert.DoesNotContain("HEX:", result, StringComparison.Ordinal);

        // 新建脚本：真实写盘、切换选择并持久化。
        SetText(newName, createdName);
        Click(newButton);
        Assert.True(File.Exists(ScriptFileStore.GetPath(SendKind, createdName)));
        Assert.Equal(createdName, Global.setting.sendScript);
        Assert.Equal(createdName, SavedSettings()["sendScript"]!.Value<string>());
        Assert.Equal("", GetField<string>(panel, "_newName"));

        // 重名与空名给出明确提示且不覆盖已有脚本（Create 成功后同样会重建控件树）。
        root = Build(panel);
        newName = FindTextBox(root, L("LuaFileName", "File name"));
        newButton = FindButton(root, L("LuaNewScript", "New script"));
        SetText(newName, createdName);
        Click(newButton);
        Assert.Contains(L("LuaExist", "File is exist!"), GetField<string>(panel, "_testResult"), StringComparison.Ordinal);
        SetText(newName, "   ");
        Click(newButton);
        Assert.Contains(L("LuaNoName", "Please enter file name!"), GetField<string>(panel, "_testResult"), StringComparison.Ordinal);

        // 卸载保存未落盘编辑。
        SetText(FindTextBox(Build(panel), "-- Lua script"), "-- on unmount\r\n");
        Call(panel, "OnUnmount");
        Assert.Equal("-- on unmount\r\n", File.ReadAllText(ScriptFileStore.GetPath(SendKind, createdName)));
    }

    [Fact]
    public void ScriptEditorPanel_ExternalModification_ReloadsAndReportsFailure()
    {
        var name = CreateScript(SendKind, "-- v1\r\n");
        var path = ScriptFileStore.GetPath(SendKind, name);
        var panel = new ScriptEditorPanel(SendKind, name);

        Assert.Equal("-- v1\r\n", StringProp(FindTextBox(Build(panel), "-- Lua script"), "Text"));

        File.WriteAllText(path, "-- v2\r\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        Assert.Equal("-- v2\r\n", StringProp(FindTextBox(Build(panel), "-- Lua script"), "Text"));

        // 重载异常不能静默吞掉。
        SetField(panel, "_script", "../invalid-script-name");
        DeviceState.Shared.Clear();
        Call(panel, "ReloadIfExternallyModified");
        Assert.Contains(DeviceState.Shared.Entries,
            e => e.Contains("Reload script failed", StringComparison.Ordinal)
                && e.Contains("../invalid-script-name", StringComparison.Ordinal));
    }

    [Fact]
    public void ScriptEditorPanel_SaveFailure_VisibleInStatusAndEditorPanel()
    {
        var panel = new ScriptEditorPanel(SendKind, "default");
        SetField(panel, "_script", "../invalid-script-name");
        SetField(panel, "_text", "-- dirty\r\n");
        SetField(panel, "_savedText", "-- clean\r\n");
        DeviceState.Shared.Clear();

        var root = Build(panel);
        Assert.Contains(DeviceState.Shared.Entries, e => e.Contains("Save script failed:", StringComparison.Ordinal));

        DeviceState.Shared.Clear();
        Click(FindButton(root, L("ArcSave", "Save")));
        Assert.Contains(DeviceState.Shared.Entries, e => e.Contains("Save script failed:", StringComparison.Ordinal));
        Assert.Contains(L("ErrorScript", "Lua script error:"), GetField<string>(panel, "_testResult"), StringComparison.Ordinal);
        Assert.Contains("Save script failed:", TextOf(Build(panel)), StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptEditorPanel_OpenFolderAndApiDocument_UsePlatformOpenService()
    {
        var root = Build(new ScriptEditorPanel(SendKind, "default"));
        Assert.NotNull(Prop<Delegate>(FindButton(root, L("LuaOpenFolder", "Open script folder")), "OnClick"));
        Assert.NotNull(Prop<Delegate>(FindButton(root, L("LuaApiReference", "API reference")), "OnClick"));

        var source = File.ReadAllText(Path.Combine(RepoRoot(), "llcom.Arc", "Views", "ScriptEditorPanel.cs"));
        Assert.Contains("Directory.CreateDirectory(dir)", source, StringComparison.Ordinal);
        Assert.Contains("PlatformOpenService.RevealFolderAsync(dir)", source, StringComparison.Ordinal);
        Assert.Contains("ArcStatusOpenScriptFolderFailed", source, StringComparison.Ordinal);
        Assert.Contains("PlatformOpenService.OpenUrlAsync(Global.apiDocumentUrl)", source, StringComparison.Ordinal);
    }

    #endregion

    #region Helpers

    private static JObject SavedSettings() =>
        JObject.Parse(File.ReadAllText(Path.Combine(Global.ProfilePath, "settings.json")));

    private static string RepoRoot() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));

    private string CreateScript(string kind, string content)
    {
        var name = "test-settings-" + Guid.NewGuid().ToString("N");
        _tempScripts.Add(ScriptFileStore.GetPath(kind, name));
        ScriptFileStore.Write(kind, name, content);
        return name;
    }

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static Node Build(Component component) => (Node)BuildMethod.Invoke(component, null)!;

    private static void Call(object target, string method, params object?[] args)
    {
        var type = target as Type ?? target.GetType();
        var m = type.GetMethod(method, BindingFlags.Instance | BindingFlags.Static
            | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(m);
        m!.Invoke(target is Type ? null : target, args.Length == 0 ? null : args);
    }

    private static T? Prop<T>(object obj, string name) where T : class
        => obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj) as T;

    private static string? StringProp(object obj, string name) => Prop<string>(obj, name);

    private static int IntProp(object obj, string name) =>
        Convert.ToInt32(obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(obj), CultureInfo.InvariantCulture);

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static bool ItemsMatch(ComboBox combo, IEnumerable expected) =>
        Items(combo).SequenceEqual(expected.Cast<object?>());

    private static object?[] Items(ComboBox combo) =>
        (Prop<IEnumerable>(combo, "ItemsSource")?.Cast<object?>().ToArray()) ?? Array.Empty<object?>();

    private static ComboBox FindCombo(Node root, Func<ComboBox, bool> predicate) =>
        Walk(root).OfType<ComboBox>().FirstOrDefault(predicate)
        ?? throw new InvalidOperationException("Expected ComboBox not found");

    private static TextBox FindTextBox(Node root, string watermark) =>
        Walk(root).OfType<TextBox>().FirstOrDefault(b => StringProp(b, "Watermark") == watermark)
        ?? throw new InvalidOperationException($"TextBox '{watermark}' not found");

    private static ArcButton FindButton(Node root, string label) =>
        Walk(root).OfType<ArcButton>().FirstOrDefault(b => TextOf(b) == label)
        ?? throw new InvalidOperationException($"Button '{label}' not found");

    private static void Click(ArcButton button)
    {
        var onClick = Prop<Delegate>(button, "OnClick");
        Assert.NotNull(onClick);
        var args = onClick!.Method.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray();
        onClick.DynamicInvoke(args);
    }

    private static void SelectCombo(ComboBox combo, int index)
    {
        var changed = Prop<Delegate>(combo, "SelectedIndexChanged");
        Assert.NotNull(changed);
        changed!.DynamicInvoke(index);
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
                    if (item is Node nestedNode)
                        foreach (var descendant in Walk(nestedNode))
                            yield return descendant;
            }
        }
    }

    private static string TextOf(Node node) =>
        string.Concat(Walk(node).OfType<TextNode>().Select(n => StringProp(n, "Text") ?? ""));

    #endregion
}
