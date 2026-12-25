using System.Reflection;
using System.Text;
using AwAUI.UI;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Newtonsoft.Json;
using NLua;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 第五轮修复回归测试：跨平台 UTF-8 Lua 路径、Lua 运行时自检、语言资源完整性、
/// quickSend 反序列化隔离、MqttChannel.ToQos 数值兼容、LuaPage 刷新事件订阅。
/// 全部无硬件/真实网络依赖，且不污染全局状态或工作区文件。
/// </summary>
public sealed class ArcResourcesRegressionTests
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    private static readonly string[] RequiredLanguageKeys =
    {
        "AboutCheckUpdate", "AboutAutoUpdateDisabled", "AboutDownloadUpdate", "AboutOfficialSite",
        "AboutUpdateInvalid", "AboutUpdateAvailable", "AboutUpToDate", "AboutUpdateCheckFailed",
        "ArcServer", "ArcNetLab", "ArcNetLabDesc", "ArcPlotSample",
        "OnlineScriptDownloadTitle", "OnlineScriptDownloadRename", "OnlineScriptDetails",
        "ArcSerialMonitorHint", "ArcClipboardUnavailable", "ArcTopmost",
        "ArcSaveAs",
    };

    [Fact]
    public void Utf8ToAsciiHex_MatchesPlatformCodePage_AndLuaLoaderInitialLoadsChineseScript()
    {
        const string sample = "AB中文测试";
        var expectedEncoding = OperatingSystem.IsWindows()
            ? (CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.GetEncoding("GB18030"))
            : Encoding.UTF8;
        var expectedHex = BitConverter.ToString(expectedEncoding.GetBytes(sample)).Replace("-", "");
        Assert.Equal(expectedHex, LuaApis.Utf8ToAsciiHex(sample));

        var tempDir = Path.Combine(Path.GetTempPath(), $"arc-cn-{Guid.NewGuid():N}");
        const string moduleName = "中文脚本_回归";
        var requiresDir = Path.Combine(Global.ProfilePath, "user_script_run", "requires");
        var requiresExisted = Directory.Exists(requiresDir);
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, moduleName + ".lua"),
            "return _G['__arc_cn_loaded'] == nil and 42 or 0", Utf8NoBom);

        try
        {
            using var lua = new Lua();
            lua["runType"] = "script";
            LuaLoader.Initial(lua, "script");

            Assert.Equal(Encoding.UTF8, lua.State.Encoding);
            Assert.True(Directory.Exists(requiresDir));
            var packagePath = lua.DoString("return package.path")[0]?.ToString() ?? "";
            var packageCpath = lua.DoString("return package.cpath")[0]?.ToString() ?? "";
            Assert.Contains("user_script_run/requires/?.lua", packagePath, StringComparison.Ordinal);
            Assert.Contains("user_script_run/requires/?.lua", packageCpath, StringComparison.Ordinal);

            var dirHex = LuaApis.Utf8ToAsciiHex(tempDir + Path.DirectorySeparatorChar + "?.lua");
            lua.DoString($@"
local extra = ('{dirHex}'):gsub('[%s%p]', ''):upper()
extra = extra:gsub('%x%x', function(c) return string.char(tonumber(c, 16)) end)
package.path = package.path .. ';' .. extra
");
            // head.lua 重载了 require，经 apiUtf8ToHex/fromHex 还原模块名后按 UTF-8 命中中文文件名。
            var loaded = lua.DoString($"return require('{moduleName}')");
            Assert.Equal(42d, Convert.ToDouble(loaded[0]));
        }
        finally
        {
            if (!requiresExisted && Directory.Exists(requiresDir))
            {
                try { Directory.Delete(requiresDir, true); } catch (IOException) { }
            }
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void Utf8ToHex_And_WindowsAnsiPathRoundTrip_SimulateHeadLuaIoOpen()
    {
        const string sample = "AB中文测试";
        Assert.Equal(BitConverter.ToString(Encoding.UTF8.GetBytes(sample)).Replace("-", ""),
            LuaApis.Utf8ToHex(sample));

        // GetLuaAnsiEncoding 对称性：Unix UTF-8，Windows 系统 ANSI 回退 GB18030。
        var ansiMethod = typeof(LuaApis).GetMethod("GetLuaAnsiEncoding",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(ansiMethod);
        var ansi = (Encoding)ansiMethod!.Invoke(null, null)!;
        if (!OperatingSystem.IsWindows()) Assert.Equal(Encoding.UTF8.CodePage, ansi.CodePage);
        Assert.Equal(BitConverter.ToString(ansi.GetBytes(sample)).Replace("-", ""),
            LuaApis.Utf8ToAsciiHex(sample));
        Assert.Equal(Encoding.UTF8.GetBytes(sample), LuaApis.Ascii2Utf8(ansi.GetBytes(sample)));

        // 纯编码模拟 Windows 中文 ANSI 代码页下 !file! → !once! → head.lua io.open 的链路：
        // !file! 为 UTF-8 hex，:fromHex() 得 UTF-8 Lua 路径，NLua(UTF8) 解为正确 CLR 字符串，
        // apiUtf8ToHex 再转 ANSI 字节 hex，:fromHex() 得系统文件 API 期望的 ANSI 路径。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var windowsAnsi = Encoding.GetEncoding("GB18030");
        const string windowsPath = @"C:\用户目录\发送转换\中文脚本.lua";
        var fileHex = LuaApis.Utf8ToHex(windowsPath);
        var clrPath = Encoding.UTF8.GetString(Global.Hex2Byte(fileHex));
        Assert.Equal(windowsPath, clrPath);
        var apiHex = BitConverter.ToString(windowsAnsi.GetBytes(clrPath)).Replace("-", "");
        Assert.Equal(windowsPath, windowsAnsi.GetString(Global.Hex2Byte(apiHex)));

        // 旧约定的二次转码：ANSI 字节被 NLua 按 UTF-8 解码产生 U+FFFD，再转 ANSI 变成 '?'，无法命中文件。
        var legacyDecoded = Encoding.UTF8.GetString(windowsAnsi.GetBytes(windowsPath));
        Assert.Contains('\uFFFD', legacyDecoded);
        var doubleConverted = BitConverter.ToString(windowsAnsi.GetBytes(legacyDecoded)).Replace("-", "");
        Assert.NotEqual(windowsPath, windowsAnsi.GetString(Global.Hex2Byte(doubleConverted)));
    }

    [Fact]
    public void LuaLoader_Run_ChinesePathWithUtf8Bom_ExecutesViaUtf8FileHexAndIoOpen()
    {
        var subDir = "中文目录_回归";
        var dir = Path.Combine(Global.ProfilePath, "user_script_send_convert", subDir);
        Directory.CreateDirectory(dir);
        var helperName = "数据文件_回归.txt";
        var helperPath = Path.Combine(dir, helperName);
        const string helperContent = "BOM路径OK-中文";
        File.WriteAllText(helperPath, helperContent, Utf8NoBom);

        var scriptName = "带BOM转换_回归.lua";
        var scriptPath = Path.Combine(dir, scriptName);
        var scriptBody =
            $"local f = assert(io.open([[{helperPath}]], 'rb'))\r\n" +
            "local text = f:read('*a')\r\n" +
            "f:close()\r\n" +
            $"assert(_G['!file!'] == '{LuaApis.Utf8ToHex(scriptPath)}', 'file hex is not UTF-8')\r\n" +
            "return text\r\n";
        File.WriteAllText(scriptPath, "\uFEFF" + scriptBody, Utf8NoBom);

        try
        {
            var result = LuaLoader.Run(Path.Combine(subDir, scriptName), null,
                "user_script_send_convert/", out var error);
            Assert.Null(error);
            Assert.NotNull(result);
            Assert.Equal(helperContent, Encoding.UTF8.GetString(result!));
        }
        finally
        {
            LuaLoader.ClearRun();
            if (File.Exists(scriptPath)) File.Delete(scriptPath);
            if (File.Exists(helperPath)) File.Delete(helperPath);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void LuaRuntimeCheck_Describe_ReportsOkWhenLanguageResourcesExist()
    {
        var hasLanguages = Global.LoadLanguageFile("en-US") is not null
            && Global.LoadLanguageFile("zh-CN") is not null;
        var description = LuaRuntimeCheck.Describe();
        if (!hasLanguages)
        {
            // 若测试环境未拷贝 Languages/，按设计应返回 unavailable，跳过 ok 断言。
            Assert.StartsWith("Lua runtime: unavailable", description, StringComparison.Ordinal);
            return;
        }

        Assert.StartsWith("Lua runtime: ok", description, StringComparison.Ordinal);
        Assert.Contains("(42)", description, StringComparison.Ordinal);
    }

    [Fact]
    public void LanguageResources_ZhCnAndEnUs_HaveIdenticalKeysAndNoDuplicates()
    {
        var zhPath = FindRepoFile("llcom.Arc", "Assets", "Languages", "zh-CN.json");
        var enPath = FindRepoFile("llcom.Arc", "Assets", "Languages", "en-US.json");
        Assert.NotNull(zhPath);
        Assert.NotNull(enPath);

        var zh = ReadUniqueJsonMap(zhPath!);
        var en = ReadUniqueJsonMap(enPath!);
        // 只设下限，避免后续新增语言 key 时每次都需同步修改测试断言。
        Assert.True(zh.Count >= 430, $"zh-CN key count too small: {zh.Count}");
        Assert.True(en.Count >= 430, $"en-US key count too small: {en.Count}");
        Assert.Equal(zh.Keys.OrderBy(k => k, StringComparer.Ordinal),
            en.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(zh.Values, value => Assert.False(string.IsNullOrWhiteSpace(value)));
        Assert.All(en.Values, value => Assert.False(string.IsNullOrWhiteSpace(value)));
        foreach (var key in RequiredLanguageKeys)
        {
            Assert.Contains(key, zh.Keys);
            Assert.Contains(key, en.Keys);
        }
    }

    [Fact]
    public void Settings_QuickSend_IsJsonIgnoredAndLegacyJsonDoesNotOverwriteFirstList()
    {
        var property = typeof(Settings).GetProperty(nameof(Settings.quickSend));
        Assert.NotNull(property);
        Assert.NotNull(property!.GetCustomAttribute<JsonIgnoreAttribute>());

        var settingsPath = Path.Combine(Global.ProfilePath, "settings.json");
        var originalSettings = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null;
        var tempPath = Path.Combine(Path.GetTempPath(), $"arc-settings-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempPath, """
                {
                  "quickSend": [ { "text": "STALE", "hex": false } ],
                  "quickSendSelect": 3,
                  "quickSendList": [
                    [ { "text": "KEEP0", "hex": false } ],
                    [ { "text": "KEEP1", "hex": false } ],
                    [],
                    [ { "text": "SELECTED3", "hex": false } ],
                    [], [], [], [], [], []
                  ]
                }
                """, Utf8NoBom);

            var loaded = Settings.LoadFrom(tempPath);
            Assert.Equal(3, loaded.quickSendSelect);
            Assert.Equal("KEEP0", loaded.quickSendList[0][0].text);
            Assert.Equal("SELECTED3", loaded.quickSend[0].text);
            Assert.DoesNotContain("\"quickSend\":", JsonConvert.SerializeObject(loaded), StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            if (originalSettings is null)
            {
                if (File.Exists(settingsPath)) File.Delete(settingsPath);
            }
            else
            {
                File.WriteAllText(settingsPath, originalSettings, Utf8NoBom);
            }
        }
    }

    [Fact]
    public void MqttChannel_ToQos_ClampsIntegersAndIConvertibleFallback()
    {
        var method = typeof(MqttChannel).GetMethod("ToQos", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        static int Invoke(MethodInfo m, object? value) => (int)m.Invoke(null, new[] { value })!;

        Assert.Equal(0, Invoke(method!, (sbyte)-5));
        Assert.Equal(1, Invoke(method!, (sbyte)1));
        Assert.Equal(2, Invoke(method!, (sbyte)9));
        Assert.Equal(0, Invoke(method!, (ushort)0));
        Assert.Equal(2, Invoke(method!, (ushort)7));
        Assert.Equal(1, Invoke(method!, 1.4d));
        Assert.Equal(2, Invoke(method!, 1.6d));
        Assert.Equal(0, Invoke(method!, double.NaN));
        // 枚举实现 IConvertible 且 GetTypeCode()==Int32，命中兜底分支并钳制到 0..2。
        Assert.Equal(1, Invoke(method!, QosLike.One));
        Assert.Equal(2, Invoke(method!, QosLike.High));
        Assert.Equal(0, Invoke(method!, QosLike.Negative));
        // 非数值 IConvertible 仍归 0。
        Assert.Equal(0, Invoke(method!, "2"));
        Assert.Equal(0, Invoke(method!, true));
        Assert.Equal(0, Invoke(method!, null));
    }

    [Fact]
    public void LuaPage_OnMountSubscribesAndOnUnmountUnsubscribesRefreshEvent()
    {
        var eventField = typeof(Global).GetField("RefreshLuaScriptListEvent",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(eventField);
        var original = eventField!.GetValue(null) as Delegate;
        var originalListeners = original?.GetInvocationList() ?? Array.Empty<Delegate>();
        var page = new LuaPage();
        var scriptField = typeof(LuaPage).GetField("_script", BindingFlags.Instance | BindingFlags.NonPublic);
        var scriptName = scriptField?.GetValue(page)?.ToString() ?? "example.lua";
        var scriptPath = Path.Combine(Global.ProfilePath, "user_script_run", scriptName);
        var originalScript = File.Exists(scriptPath) ? File.ReadAllText(scriptPath) : null;

        var mount = typeof(Component).GetMethod("OnMount", BindingFlags.Instance | BindingFlags.NonPublic);
        var unmount = typeof(Component).GetMethod("OnUnmount", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(mount);
        Assert.NotNull(unmount);

        try
        {
            mount!.Invoke(page, null);
            var mountedListeners = (eventField.GetValue(null) as Delegate)?.GetInvocationList()
                ?? Array.Empty<Delegate>();
            Assert.Equal(originalListeners.Length + 1, mountedListeners.Length);
            Assert.Contains(mountedListeners, d => d.Target == page && d.Method.Name == "OnRefreshScriptList");

            Global.RefreshLuaScriptList();
        }
        finally
        {
            unmount!.Invoke(page, null);
            eventField.SetValue(null, original);
            if (originalScript is null)
            {
                if (File.Exists(scriptPath)) File.Delete(scriptPath);
            }
            else
            {
                File.WriteAllText(scriptPath, originalScript, Utf8NoBom);
            }
        }

        var finalListeners = (eventField.GetValue(null) as Delegate)?.GetInvocationList()
            ?? Array.Empty<Delegate>();
        Assert.Equal(originalListeners.Length, finalListeners.Length);
        Assert.DoesNotContain(finalListeners, d => d.Target == page);
    }

    private enum QosLike : int
    {
        Negative = -3,
        One = 1,
        High = 9,
    }

    private static string? FindRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    private static Dictionary<string, string> ReadUniqueJsonMap(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = new JsonTextReader(new StreamReader(path, Encoding.UTF8));
        Assert.True(reader.Read());
        Assert.Equal(JsonToken.StartObject, reader.TokenType);
        while (reader.Read() && reader.TokenType != JsonToken.EndObject)
        {
            Assert.Equal(JsonToken.PropertyName, reader.TokenType);
            var key = reader.Value?.ToString() ?? "";
            Assert.True(reader.Read());
            Assert.Equal(JsonToken.String, reader.TokenType);
            Assert.True(map.TryAdd(key, reader.Value?.ToString() ?? ""), $"duplicate language key: {key}");
        }
        return map;
    }
}
