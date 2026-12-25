using System.Reflection;
using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using NLua;
using Xunit;
using ArcLuaEnv = Llcom.Arc.LuaEnv.LuaEnv;

namespace Llcom.Arc.Tests;

/// <summary>
/// 第四轮致命修复回归测试：Lua 全局 tiggerCB、LuaApis.ToBytes、发送转换脚本异常、
/// DisableLog 下文件日志、旧 UI 可读字符显示。全部不依赖真实串口/网络，且不污染全局状态。
/// </summary>
[Collection("LuaRunEnv")]
public sealed class ArcLuaAndLogRegressionTests
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"field {type.Name}.{name} not found");

    [Fact]
    public void LuaEnv_GlobalTiggerCB_IsCallableAndFiresCallback()
    {
        using var env = new ArcLuaEnv();
        Assert.IsType<LuaFunction>(env.lua["tiggerCB"]);
        // 修复点：优先取全局 tiggerCB（而非 sys.tiggerCB 回退），并能触发回调。
        Assert.IsType<LuaFunction>(Field(typeof(ArcLuaEnv), "triggerCB").GetValue(env));

        env.DoString("apiSetCb('arc-env-reg', function(data) _G.__arc_env_result = tostring(data) end)");
        env.addTigger("arc-env-reg", "env-payload");
        Assert.Equal("env-payload", env.lua["__arc_env_result"]?.ToString());
    }

    [Fact]
    public void LuaRunEnv_GlobalTiggerCB_IsCallableAndFiresCallback()
    {
        var name = $"arc-reg-{Guid.NewGuid():N}";
        var relative = $"user_script_run/{name}.lua";
        var path = Path.Combine(Global.ProfilePath, "user_script_run", $"{name}.lua");
        var wasRunning = LuaRunEnv.isRunning;
        var wasCanRun = LuaRunEnv.canRun;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,
            "apiSetCb('arc-run-reg', function(data) _G.__arc_run_result = tostring(data) end)",
            Utf8NoBom);

        var luaField = Field(typeof(LuaRunEnv), "_lua");
        var cbField = Field(typeof(LuaRunEnv), "_triggerCB");
        try
        {
            LuaRunEnv.New(relative);
            LuaRunEnv.canRun = true;
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (cbField.GetValue(null) is null && DateTime.UtcNow < deadline)
                Thread.Sleep(20);

            var lua = Assert.IsType<Lua>(luaField.GetValue(null));
            Assert.IsType<LuaFunction>(lua["tiggerCB"]);
            Assert.IsType<LuaFunction>(cbField.GetValue(null));

            LuaRunEnv.ChannelReceived("arc-run-reg", "run-payload");
            Assert.Equal("run-payload", lua["__arc_run_result"]?.ToString());
        }
        finally
        {
            LuaRunEnv.StopLua("");
            cbField.SetValue(null, null);
            LuaRunEnv.isRunning = wasRunning;
            LuaRunEnv.canRun = wasCanRun;
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LuaApis_ToBytes_ConvertsByteArrayStringLuaTableAndEmpty()
    {
        var bytes = new byte[] { 0x00, 0x41, 0xFF };
        Assert.Same(bytes, LuaApis.ToBytes(bytes));
        Assert.Equal(Global.GetEncoding().GetBytes("AB中"), LuaApis.ToBytes("AB中"));
        Assert.Empty(LuaApis.ToBytes(null));
        Assert.Equal(new byte[] { 0xFF }, LuaApis.ToBytes(300.0));

        using var lua = new Lua();
        lua.State.Encoding = Encoding.UTF8;
        lua.NewTable("arc_bytes");
        var table = lua.GetTable("arc_bytes");
        table[1] = 0x41;
        table[2] = 0x42;
        table[3] = 0x7F;
        Assert.Equal(new byte[] { 0x41, 0x42, 0x7F }, LuaApis.ToBytes(table));
    }

    [Fact]
    public void SendConvertService_Convert_RunsDefaultScriptAndThrowsOnScriptError()
    {
        var sendScript = Global.setting.sendScript;
        var extraEnter = Global.setting.extraEnter;
        var name = $"arc-reg-throw-{Guid.NewGuid():N}";
        var path = Path.Combine(Global.ProfilePath, "user_script_send_convert", $"{name}.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "error('arc-regression-send-error')", Utf8NoBom);
        try
        {
            Global.setting.sendScript = "default";
            Global.setting.extraEnter = false;
            // default.lua 为 return uartData，实际执行才能原样返回输入字节。
            var raw = new byte[] { 0x41, 0x42 };
            Assert.Equal(raw, SendConvertService.Convert(raw));

            var ex = Assert.Throws<LuaSendScriptException>(
                () => SendConvertService.Convert(raw, name));
            Assert.Contains("arc-regression-send-error", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            LuaLoader.ClearRun();
            Global.setting.sendScript = sendScript;
            Global.setting.extraEnter = extraEnter;
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Logger_Append_WritesFileLogWhenDisableLogTrue()
    {
        var disableLog = Global.setting.DisableLog;
        var path = Path.Combine(Global.ProfilePath, Logger.LogDirectoryName, "uart.log");
        var marker = $"ARC-DISABLE-LOG-{Guid.NewGuid():N}";
        var before = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
        var showCount = 0;
        EventHandler<DataShow> handler = (_, _) => showCount++;
        Logger.DataShowTask += handler;
        try
        {
            Global.setting.DisableLog = true;
            Logger.ShowData(new byte[] { 0x41 }, true);
            Logger.AddUartLogInfo(marker);

            Assert.Equal(0, showCount);
            Assert.Contains(marker, File.ReadAllText(path, Encoding.UTF8), StringComparison.Ordinal);
        }
        finally
        {
            Logger.DataShowTask -= handler;
            Global.setting.DisableLog = disableLog;
            if (File.Exists(path))
            {
                var lines = File.ReadAllLines(path, Encoding.UTF8)
                    .Where(line => !line.Contains(marker, StringComparison.Ordinal));
                File.WriteAllText(path, string.Join(Environment.NewLine, lines) + Environment.NewLine, Utf8NoBom);
                if (before.Length == 0 && lines.All(string.IsNullOrEmpty)) File.Delete(path);
            }
        }
    }

    [Fact]
    public void TrafficFormatter_FormatReadable_MatchesLegacyUiSymbols()
    {
        var encoding = Global.setting.encoding;
        try
        {
            Global.setting.encoding = 65001;
            var crlf = new byte[] { (byte)'A', 0x0D, 0x0A, (byte)'B' };
            Assert.Equal("A␍␊\r\nB", TrafficFormatter.FormatReadable(crlf, true));
            Assert.Equal("A\r\nB", TrafficFormatter.FormatReadable(crlf, false));
            Assert.Equal(TrafficFormatter.FormatReadable(crlf, true), TrafficFormatter.Format(crlf, true));

            Assert.Equal("␍\rX", TrafficFormatter.FormatReadable(new byte[] { 0x0D, (byte)'X' }, true));
            Assert.Equal("␀␁␉\t␟␡",
                TrafficFormatter.FormatReadable(new byte[] { 0x00, 0x01, 0x09, 0x1F, 0x7F }, true));
            Assert.Equal("AB", TrafficFormatter.FormatReadable(new byte[] { 0x41, 0x00, 0x42 }, false));

            var gbk = Encoding.GetEncoding(936);
            var data = gbk.GetBytes("中文").Concat(new byte[] { 0x00, 0x0D }).ToArray();
            Assert.Equal("中文\r", TrafficFormatter.FormatReadable(data, true, gbk));
            Assert.Equal("中文\r", TrafficFormatter.Format(data, true, gbk));
        }
        finally
        {
            Global.setting.encoding = encoding;
        }
    }
}
