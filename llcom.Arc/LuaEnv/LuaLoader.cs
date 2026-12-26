using System.Collections;
using System.Text;
using Llcom.Arc.Tools;
using NLua;

namespace Llcom.Arc.LuaEnv;

/// <summary>
/// 脚本初始化与 send-convert 执行器。语义对齐当前主项目 llcom/LuaEnv/LuaLoader.cs。
/// </summary>
public static class LuaLoader
{
    private static readonly object RunnerLock = new();
    private static Lua? _runner;

    public static void Initial(Lua lua, string type = "script")
    {
        // NLua 默认 State.Encoding 为 us-ascii，会把中文路径与 Lua 字面量变成 '?'；
        // 统一 UTF-8 以匹配 UTF-8 文件系统与脚本源码编码。
        lua.State.Encoding = Encoding.UTF8;
        lua.RegisterFunction("apiUtf8ToHex", typeof(LuaApis).GetMethod(nameof(LuaApis.Utf8ToAsciiHex))!);
        lua.RegisterFunction("apiAscii2Utf8", typeof(LuaApis).GetMethod(nameof(LuaApis.Ascii2Utf8))!);
        lua.RegisterFunction("apiGetPath", typeof(LuaApis).GetMethod(nameof(LuaApis.GetPath))!);
        lua.RegisterFunction("apiPrintLog", typeof(LuaApis).GetMethod(nameof(LuaApis.PrintLog))!);
        lua.RegisterFunction("apiQuickSendList", typeof(LuaApis).GetMethod(nameof(LuaApis.QuickSendList))!);
        lua.RegisterFunction("apiInputBox", typeof(LuaApis).GetMethod(nameof(LuaApis.InputBox))!);
        lua.RegisterFunction("apiAddPoint", typeof(LuaApis).GetMethod(nameof(LuaApis.AddPoint))!);
        lua.RegisterFunction("apiSend", typeof(LuaApis).GetMethod(nameof(LuaApis.Send))!);

        if (type != "send")
        {
            lua.RegisterFunction("apiStartTimer", typeof(LuaRunEnv).GetMethod(nameof(LuaRunEnv.StartTimer))!);
            lua.RegisterFunction("apiStopTimer", typeof(LuaRunEnv).GetMethod(nameof(LuaRunEnv.StopTimer))!);
        }

        // 对齐 head.lua:32 与 package.path/cpath 的 requires 搜索目录，确保目录存在。
        try { Directory.CreateDirectory(Path.Combine(Global.ProfilePath, "user_script_run", "requires")); }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }

        // 只读 core_script 统一从 ContentRoot 加载（macOS .app 下位于 Contents/Resources）；
        // 用户脚本与 requires 仍在 ProfilePath（LuaApis.GetPath()）下读写。
        var rootHex = LuaApis.Utf8ToAsciiHex(LuaApis.GetPath());
        var contentHex = LuaApis.Utf8ToAsciiHex(Global.ContentRoot);
        lua.DoString($@"
local rootPath = '{rootHex}'
rootPath = rootPath:gsub('[%s%p]', ''):upper()
rootPath = rootPath:gsub('%x%x', function(c) return string.char(tonumber(c, 16)) end)
local contentRoot = '{contentHex}'
contentRoot = contentRoot:gsub('[%s%p]', ''):upper()
contentRoot = contentRoot:gsub('%x%x', function(c) return string.char(tonumber(c, 16)) end)
package.path = package.path..
';'..contentRoot..'core_script/?.lua'..
';'..contentRoot..'?.lua'..
';'..rootPath..'core_script/?.lua'..
';'..rootPath..'?.lua'..
';'..rootPath..'user_script_run/requires/?.lua'
package.cpath = package.cpath..
';'..contentRoot..'core_script/?.lua'..
';'..contentRoot..'?.lua'..
';'..rootPath..'core_script/?.lua'..
';'..rootPath..'?.lua'..
';'..rootPath..'user_script_run/requires/?.lua'
");
        lua.DoString("require 'core_script.head'");

        if (type == "send")
        {
            lua.DoString(@"
local script = {}
_G['!once!'] = function()
    runLimitStart(3)
    local path = _G['!file!']:fromHex()
    if not script[path] then
        local f = assert(io.open(path, 'rb'))
        local content = f:read('*a')
        f:close()
        -- 旧版 File.ReadAllText 会剥离 UTF-8 BOM，Lua 5.4 的 load(string) 不会；
        -- 迁移自旧版的带 BOM 脚本需先去掉前缀，否则报 unexpected symbol near '<239>'。
        if content:sub(1, 3) == '\xEF\xBB\xBF' then
            content = content:sub(4)
        end
        script[path] = load(content)
    end
    local result = script[path]()
    runLimitStop()
    -- Lua 字符串可能含任意二进制字节，转成 ASCII hex 避免 NLua UTF-8 解码损坏数据。
    if type(result) == 'string' then return result:toHex() end
    return result
end
");
        }
    }

    public static byte[]? Run(string file, ArrayList? args = null, string path = "user_script_send_convert/")
        => Run(file, args, path, out _);

    /// <summary>
    /// 与 Run 相同，但额外通过 error 返回脚本执行异常详情，供脚本测试区展示失败原因。
    /// 保留原有吞异常并打印日志的行为，避免影响正常数据转换调用方。
    /// </summary>
    public static byte[]? Run(string file, ArrayList? args, string path, out string? error)
    {
        error = null;
        var filePath = Path.Combine(Global.ProfilePath, path, file);
        if (!File.Exists(filePath)) return Array.Empty<byte>();

        lock (RunnerLock)
        {
            if (_runner == null)
            {
                _runner = new Lua();
                _runner["runType"] = "send";
                Initial(_runner, "send");
            }

            // !file! 固定为 UTF-8 字节 hex；io.open 重写会根据平台再做一次 UTF-8→ANSI 转换。
            _runner["!file!"] = LuaApis.Utf8ToHex(filePath);
            if (args != null)
                for (var i = 0; i < args.Count; i += 2)
                    _runner[(string)args[i]!] = args[i + 1];

            try
            {
                var func = _runner["!once!"] as LuaFunction;
                if (func == null) return Array.Empty<byte>();
                var result = func.Call();
                if (result.Length > 0 && result[0] is byte[] bytes) return bytes;
                if (result.Length > 0 && result[0] is string text) return Global.Hex2Byte(text);
                if (result.Length > 0 && result[0] is LuaTable table) return TableToBytes(table);
                return Array.Empty<byte>();
            }
            catch (Exception ex)
            {
                _runner.Dispose();
                _runner = null;
                error = ex.ToString();
                LuaApis.PrintLog("lua send-convert error:\r\n" + ex);
                return Array.Empty<byte>();
            }
        }
    }

    public static void ClearRun()
    {
        lock (RunnerLock)
        {
            _runner?.Dispose();
            _runner = null;
        }
    }

    private static byte[] TableToBytes(LuaTable table)
    {
        var values = new List<byte>();
        for (var i = 1; ; i++)
        {
            var value = table[i];
            if (value == null) break;
            values.Add(Convert.ToByte(value));
        }
        return values.ToArray();
    }
}
