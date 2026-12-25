using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using Llcom.Arc.Models;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using NLua;
using Xunit;
using ArcLuaEnv = Llcom.Arc.LuaEnv.LuaEnv;

namespace Llcom.Arc.Tests;

/// <summary>
/// 第六轮状态缓存/并发修复回归测试：Settings.Changed 重入与并发保存、LuaApis.SendChannels
/// 并发字典、MainPage 页面缓存、QuickSendPage *.lclst 导入过滤、Logger.ClearLogFile 共享锁、
/// LuaRunEnv 会话重启。无硬件/真实网络依赖，涉及全局文件/单例的用例均在 finally 还原。
/// </summary>
[Collection("LuaRunEnv")]
public sealed class ArcStateConcurrencyRegressionTests
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new InvalidOperationException($"field {type.Name}.{name} not found");

    private static MethodInfo Method(Type type, string name) =>
        type.GetMethod(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new InvalidOperationException($"method {type.Name}.{name} not found");

    private static (string Path, byte[]? Content) BackupFile(string path) =>
        (path, File.Exists(path) ? File.ReadAllBytes(path) : null);

    private static void RestoreFile((string Path, byte[]? Content) backup)
    {
        try
        {
            if (backup.Content is null)
            {
                if (File.Exists(backup.Path)) File.Delete(backup.Path);
            }
            else File.WriteAllBytes(backup.Path, backup.Content);
        }
        catch { }
    }

    [Fact]
    public async Task Settings_Changed_FiresOnceWithReentrancyAndConcurrentSaveIsSafe()
    {
        // Global.ProfilePath 为只读静态属性，故备份 settings.json 内容并在 finally 精确还原，
        // 使用独立 Settings 实例，不改动 Global.setting 单例。
        var backup = BackupFile(Path.Combine(Global.ProfilePath, "settings.json"));
        var settings = new Settings();
        var count = 0;
        EventHandler handler = (_, _) =>
        {
            count++;
            if (count == 1) settings.Save(); // 重入保护：处理器内再次 Save 不得递归广播
        };
        try
        {
            Settings.Changed += handler;
            settings.Save();
            Assert.Equal(1, count);
            Assert.True(File.Exists(backup.Path));

            // _raisingChanged 为 ThreadStatic，各线程独立广播；SaveLock 保证文件写入不抛异常。
            const int threads = 6, iterations = 20;
            var tasks = Enumerable.Range(0, threads).Select(_ => Task.Run(() =>
            {
                for (var i = 0; i < iterations; i++) settings.Save();
            })).ToArray();
            await Task.WhenAll(tasks);
            Assert.Equal(1 + threads * iterations, count);
        }
        finally
        {
            Settings.Changed -= handler;
            RestoreFile(backup);
        }
    }

    [Fact]
    public void LuaApis_SendChannels_IsConcurrentDictionary()
    {
        var field = Field(typeof(LuaApis), "SendChannels");
        Assert.True(field.IsStatic);
        Assert.True(field.FieldType.IsGenericType);
        Assert.Equal(typeof(ConcurrentDictionary<,>), field.FieldType.GetGenericTypeDefinition());
        Assert.IsType(field.FieldType, field.GetValue(null));
    }

    [Fact]
    public void MainPage_BuildTool_CachesSameComponentPerTool()
    {
        var cacheField = Field(typeof(MainPage), "_toolPages");
        var buildTool = Method(typeof(MainPage), "BuildTool");
        var toolType = typeof(MainPage).GetNestedType("Tool", BindingFlags.NonPublic);
        Assert.NotNull(toolType);
        Assert.True(cacheField.FieldType.IsGenericType
                    && cacheField.FieldType.GetGenericTypeDefinition() == typeof(Dictionary<,>));

        var page = new MainPage();
        var quickSend = Enum.Parse(toolType!, "QuickSend");
        var settings = Enum.Parse(toolType!, "Settings");
        // 多栏并存后 BuildTool 按工具取缓存实例：同一工具始终复用，不同工具各自缓存。
        var first = buildTool.Invoke(page, new[] { quickSend });
        Assert.Same(first, buildTool.Invoke(page, new[] { quickSend }));

        var second = buildTool.Invoke(page, new[] { settings });
        Assert.NotSame(first, second);
        Assert.Same(first, buildTool.Invoke(page, new[] { quickSend }));
        Assert.Equal(2, ((IDictionary)cacheField.GetValue(page)!).Count);
    }

    [Fact]
    public void QuickSendPage_CreateJsonOptions_ImportFilterIncludesLclst()
    {
        var createOptions = Method(typeof(QuickSendPage), "CreateJsonOptions");
        var page = new QuickSendPage();

        static string[] Patterns(object options) =>
            ((IEnumerable)options.GetType().GetProperty("FileTypes")!.GetValue(options)!)
            .Cast<object>()
            .SelectMany(t => ((IEnumerable)t.GetType().GetProperty("Patterns")!.GetValue(t)!).Cast<string>())
            .ToArray();

        var importPatterns = Patterns(createOptions.Invoke(page, new object[] { false })!);
        Assert.Contains("*.lclst", importPatterns);
        Assert.Contains("*.json", importPatterns);

        var exportPatterns = Patterns(createOptions.Invoke(page, new object[] { true })!);
        Assert.Contains("*.json", exportPatterns);
        Assert.DoesNotContain("*.lclst", exportPatterns);
    }

    [Fact]
    public async Task Logger_ClearLogFile_SharesAppendLockAndIsThreadSafe()
    {
        // 用独立文件名 + 临时归档目录，避免与共享 uart.log 的其它测试竞争。
        var tempDir = Path.Combine(Path.GetTempPath(), $"arc-r6-log-{Guid.NewGuid():N}");
        var archiveDir = Path.Combine(tempDir, "archive");
        Directory.CreateDirectory(archiveDir);
        var fileName = $"clear-race-{Guid.NewGuid():N}.log";
        var activePath = Path.Combine(Global.ProfilePath, Logger.LogDirectoryName, fileName);
        var sync = Field(typeof(Logger), "UartLock").GetValue(null)!;
        var append = Method(typeof(Logger), "Append");
        try
        {
            File.WriteAllText(activePath, "stale-content", Utf8NoBom);
            Assert.Same(sync, Logger.GetLogSyncRoot(fileName));

            var appends = Enumerable.Range(0, 4).Select(t => Task.Run(() =>
            {
                for (var i = 0; i < 25; i++)
                    append.Invoke(null, new[] { sync, fileName, "INF", archiveDir, $"clear-race-{t}-{i}" });
            })).ToArray();
            var clears = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            {
                for (var i = 0; i < 10; i++) Logger.ClearLogFile(activePath);
            })).ToArray();
            await Task.WhenAll(appends.Concat(clears));

            Assert.True(File.Exists(activePath));
            var content = File.ReadAllText(activePath, Utf8NoBom);
            Assert.DoesNotContain("stale-content", content, StringComparison.Ordinal);
            foreach (var line in content.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
                Assert.Contains("[INF]", line, StringComparison.Ordinal);
        }
        finally
        {
            try { if (File.Exists(activePath)) File.Delete(activePath); } catch { }
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LuaRunEnv_NewTwice_RestartsSessionAndFiresCallbackAgain()
    {
        var name = $"arc-r6-restart-{Guid.NewGuid():N}";
        var relative = $"user_script_run/{name}.lua";
        var path = Path.Combine(Global.ProfilePath, "user_script_run", $"{name}.lua");
        var wasRunning = LuaRunEnv.isRunning;
        var wasCanRun = LuaRunEnv.canRun;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,
            "apiSetCb('arc-r6-restart', function(data) _G.__arc_r6_result = tostring(data) end)",
            Utf8NoBom);

        var luaField = Field(typeof(LuaRunEnv), "_lua");
        var cbField = Field(typeof(LuaRunEnv), "_triggerCB");
        try
        {
            static void WaitForCallback(FieldInfo cbField)
            {
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (cbField.GetValue(null) is null && DateTime.UtcNow < deadline)
                    Thread.Sleep(20);
                Assert.NotNull(cbField.GetValue(null));
            }

            LuaRunEnv.New(relative);
            LuaRunEnv.canRun = true;
            WaitForCallback(cbField);
            var lua = Assert.IsType<Lua>(luaField.GetValue(null));
            LuaRunEnv.ChannelReceived("arc-r6-restart", "payload-1");
            Assert.Equal("payload-1", lua["__arc_r6_result"]?.ToString());

            // 真实 StopLua → New 重启：StopLua 处置后清空 _tokenSource，
            // 再次 New 不会因已释放的 CTS 抛 ObjectDisposedException，且回调会再次触发。
            LuaRunEnv.StopLua("");
            LuaRunEnv.New(relative);
            LuaRunEnv.canRun = true;
            WaitForCallback(cbField);
            var lua2 = Assert.IsType<Lua>(luaField.GetValue(null));
            Assert.NotSame(lua, lua2);
            LuaRunEnv.ChannelReceived("arc-r6-restart", "payload-2");
            Assert.Equal("payload-2", lua2["__arc_r6_result"]?.ToString());
        }
        finally
        {
            LuaRunEnv.StopLua("");
            LuaLoader.ClearRun();
            LuaRunEnv.isRunning = wasRunning;
            LuaRunEnv.canRun = wasCanRun;
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
