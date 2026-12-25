using System.Collections;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 发送转换 Lua 脚本执行失败。对齐旧 UI sendUartData 的 ErrorScript 弹窗并中止发送。
/// </summary>
public sealed class LuaSendScriptException : Exception
{
    public LuaSendScriptException(string message) : base(message) { }
    public LuaSendScriptException(string message, Exception innerException)
        : base(message, innerException) { }
}

/// <summary>
/// 发送前 Lua 转换。语义来自旧 UI MainWindow.xaml.cs:810-833 sendUartData()：
/// 无条件运行 {sendScript}.lua（含 default.lua），传入 ["uartData", data]；
/// 脚本异常向上抛出由调用方中止发送并展示 ErrorScript；
/// 正常返回值（含空数组）不再回退原文，最后按 extraEnter 追加 CRLF。
/// </summary>
public static class SendConvertService
{
    private const string DefaultScript = "default";
    private const string ScriptPath = "user_script_send_convert/";

    public static byte[] Convert(byte[] data, string? script = null)
    {
        var name = string.IsNullOrWhiteSpace(script) ? Global.setting.sendScript : script;
        if (string.IsNullOrWhiteSpace(name)) name = DefaultScript;

        byte[] converted;
        try
        {
            // LuaLoader.Run 内部吞掉异常并经 error 返回；必须检测 error 才能中止发送。
            converted = LuaLoader.Run(
                $"{name}.lua",
                new ArrayList { "uartData", data },
                ScriptPath,
                out var error) ?? Array.Empty<byte>();
            if (error != null)
                throw new LuaSendScriptException(error);
        }
        catch (LuaSendScriptException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LuaApis.PrintLog("lua send-convert error:\r\n" + ex);
            throw new LuaSendScriptException(ex.ToString(), ex);
        }

        // 旧 UI 对 Lua 返回的空数组同样走 extraEnter 分支（仍会追加 CRLF），不回退原文。
        return AppendExtraEnter(converted);
    }

    public static byte[] AppendExtraEnter(byte[] data)
    {
        if (!Global.setting.extraEnter) return data;
        return data.Concat(new byte[] { 0x0D, 0x0A }).ToArray();
    }
}
