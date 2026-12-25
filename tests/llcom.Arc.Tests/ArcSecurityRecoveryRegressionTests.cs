using System.Reflection;
using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Newtonsoft.Json;
using NLua;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>该集合独占运行，避免临时替换 Global.AppPath 时影响其他并行测试。</summary>
[CollectionDefinition("GlobalAppPath", DisableParallelization = true)]
public sealed class GlobalAppPathCollection { }

/// <summary>
/// 本轮安全与恢复修复的低成本回归测试：脚本路径穿越防护、配置脚本名清洗、
/// LuaRunEnv require 字符串转义、PageAsyncLoadGuard 取消后重试。
/// 全部无硬件/真实网络依赖；涉及全局单例或静态字段的用例均在 finally 中还原。
/// </summary>
[Collection("LuaRunEnv")]
public sealed class ArcSecurityRecoveryRegressionTests
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    [Theory]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("/tmp/escape")]
    [InlineData("C:\\Windows\\evil")]
    [InlineData("bad\0name")]
    public void ScriptFileStore_GetPathReadWrite_RejectsTraversalNames(string badName)
    {
        const string kind = "user_script_run";
        Assert.Null(ScriptFileStore.SanitizeScriptName(badName));
        Assert.Throws<ArgumentException>(() => ScriptFileStore.GetPath(kind, badName));
        Assert.Throws<ArgumentException>(() => ScriptFileStore.Read(kind, badName));
        Assert.Throws<ArgumentException>(() => ScriptFileStore.Write(kind, badName, "-- evil"));
        Assert.Throws<ArgumentException>(() => ScriptFileStore.GetPath("../escape", "ok"));
    }

    [Fact]
    public void ScriptFileStore_ChineseScriptName_RoundTripsInsideProfile()
    {
        const string kind = "user_script_run";
        var name = $"中文脚本_{Guid.NewGuid():N}";
        var path = ScriptFileStore.GetPath(kind, name);
        var baseDir = Path.GetFullPath(Path.Combine(Global.ProfilePath, kind));
        Assert.StartsWith(baseDir + Path.DirectorySeparatorChar, path, StringComparison.Ordinal);
        try
        {
            ScriptFileStore.Write(kind, name, "-- 中文内容\r\n");
            Assert.Equal("-- 中文内容\r\n", ScriptFileStore.Read(kind, name));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Settings_LoadFrom_SanitizesTraversalAndSeparatorsInScriptSettings()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"arc-settings-script-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempPath, """
                {
                  "sendScript": "../escape",
                  "recvScript": "sub/dir\\recv_中文",
                  "runScript": "/tmp/evil"
                }
                """, Utf8NoBom);
            var loaded = Settings.LoadFrom(tempPath);
            Assert.Equal("default", loaded.sendScript);
            Assert.Equal("recv_中文", loaded.recvScript);
            Assert.Equal("example", loaded.runScript);

            File.WriteAllText(tempPath, """
                {
                  "sendScript": "a/b",
                  "recvScript": "..\\outside",
                  "runScript": "子目录/运行脚本"
                }
                """, Utf8NoBom);
            var loaded2 = Settings.LoadFrom(tempPath);
            Assert.Equal("b", loaded2.sendScript);
            Assert.Equal("default", loaded2.recvScript);
            Assert.Equal("运行脚本", loaded2.runScript);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void LuaRunEnv_New_QuotesAndBackslashes_AreEscapedWithoutInjection()
    {
        var id = Guid.NewGuid().ToString("N");
        var marker = $"__arc_esc_{id}";
        var hostile = $"arc'_bs\\{id}'; os.execute('touch injected'); --";

        // LuaRunEnv.New 使用 JsonConvert.ToString 构造 require 字面量：确认引号/反斜杠被安全转义为单个字符串。
        using (var probe = new Lua())
        {
            probe.State.Encoding = Encoding.UTF8;
            var literal = "require " + JsonConvert.ToString(hostile);
            Assert.StartsWith("require \"", literal, StringComparison.Ordinal);
            Assert.Equal(hostile, probe.DoString("return " + JsonConvert.ToString(hostile))[0]?.ToString());
            Assert.Null(probe[marker]);
        }

        var relative = $"arc'_bs\\{id}.lua";
        var targetPath = Path.Combine(Global.ProfilePath, relative);
        // Lua 的 require 会把模块名中的 '.' 转成目录分隔符，因此映射为 arc'_bs/<id>.lua。
        var modulePath = Path.Combine(Global.ProfilePath, "arc'_bs", id + ".lua");
        var wasRunning = LuaRunEnv.isRunning;
        var wasCanRun = LuaRunEnv.canRun;

        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        File.WriteAllText(targetPath, $"_G['{marker}'] = 42", Utf8NoBom);
        if (!string.Equals(targetPath, modulePath, StringComparison.Ordinal))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(modulePath)!);
            File.WriteAllText(modulePath, $"_G['{marker}'] = 42", Utf8NoBom);
        }

        var luaField = Field(typeof(LuaRunEnv), "_lua");
        try
        {
            LuaRunEnv.New(relative);
            LuaRunEnv.canRun = true;
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline
                   && LuaRunEnv.isRunning
                   && (luaField.GetValue(null) is not Lua lua || lua[marker] is null))
            {
                Thread.Sleep(20);
            }

            var active = Assert.IsType<Lua>(luaField.GetValue(null));
            Assert.True(LuaRunEnv.isRunning);
            Assert.Equal(42d, Convert.ToDouble(active[marker]));
        }
        finally
        {
            LuaRunEnv.StopLua("");
            luaField.SetValue(null, null);
            LuaRunEnv.isRunning = wasRunning;
            LuaRunEnv.canRun = wasCanRun;
            if (File.Exists(targetPath)) File.Delete(targetPath);
            if (!string.Equals(targetPath, modulePath, StringComparison.Ordinal)
                && File.Exists(modulePath)) File.Delete(modulePath);
            foreach (var dir in new[] { Path.GetDirectoryName(targetPath), Path.GetDirectoryName(modulePath) })
            {
                if (!string.IsNullOrEmpty(dir)
                    && !string.Equals(Path.GetFullPath(dir), Path.GetFullPath(Global.ProfilePath), StringComparison.Ordinal)
                    && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    try { Directory.Delete(dir); } catch (IOException) { }
                }
            }
        }
    }

    [Fact]
    public void PageAsyncLoadGuard_CancelPending_ResetsInitialStartedForRetry()
    {
        var guard = new PageAsyncLoadGuard();
        Assert.True(guard.TryStartInitial());
        Assert.True(guard.InitialStarted);
        Assert.True(guard.IsLoading);
        Assert.False(guard.TryStartInitial());
        var generation = guard.Generation;

        guard.CancelPending();
        Assert.False(guard.IsLoading);
        Assert.False(guard.InitialStarted);
        Assert.True(guard.Generation > generation);
        Assert.False(guard.TryFinish(generation));

        Assert.True(guard.TryStartInitial());
        Assert.True(guard.TryFinish(guard.Generation));
        Assert.False(guard.IsLoading);
        Assert.True(guard.InitialStarted);
        Assert.False(guard.TryStartInitial());

        // 非在途状态取消不应抹掉已完成的初始加载标记。
        guard.CancelPending();
        Assert.True(guard.InitialStarted);
    }

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"field {type.Name}.{name} not found");
}

[Collection("GlobalAppPath")]
public sealed class LuaRuntimeCheckMissingResourceTests
{
    [Fact]
    public void LuaRuntimeCheck_DescribeOutOk_ReflectsMissingHeadLua()
    {
        var ready = LuaRuntimeCheck.Describe(out var okWhenReady);
        Assert.True(okWhenReady, ready);
        Assert.StartsWith("Lua runtime: ok", ready, StringComparison.Ordinal);

        // Global.AppPath 是只读静态属性，无法安全改指向；仅临时移开测试输出目录中的
        // core_script/head.lua 副本（非仓库源文件），并在 finally 立即还原。
        var headPath = Path.Combine(Global.AppPath, "core_script", "head.lua");
        Assert.True(File.Exists(headPath));
        var backupPath = headPath + $".bak-{Guid.NewGuid():N}";
        try
        {
            File.Move(headPath, backupPath);
            var missing = LuaRuntimeCheck.Describe(out var okMissing);
            Assert.False(okMissing);
            Assert.StartsWith("Lua runtime: unavailable", missing, StringComparison.Ordinal);
            Assert.Contains("head.lua", missing, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(backupPath)) File.Move(backupPath, headPath);
        }

        var recovered = LuaRuntimeCheck.Describe(out var okRecovered);
        Assert.True(okRecovered, recovered);
    }
}
