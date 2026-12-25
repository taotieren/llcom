using System.Collections;
using AwA.Arc;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 旧 UI 设置窗口中的脚本测试：用示例 uartData 执行转换脚本并返回结果。
/// </summary>
public static class ScriptTestService
{
    public static byte[] Run(string kind, string script, string input, bool hex)
        => Run(kind, script, input, hex, out _);

    /// <summary>与 Run 相同，但额外输出脚本执行错误，供测试区展示 ErrorScript 提示。</summary>
    public static byte[] Run(string kind, string script, string input, bool hex, out string? error)
    {
        var data = hex ? HexCodec.Parse(input) : Global.GetEncoding().GetBytes(input);
        var path = kind == "user_script_recv_convert"
            ? "user_script_recv_convert/"
            : "user_script_send_convert/";
        return LuaLoader.Run($"{script}.lua", new ArrayList { "uartData", data }, path, out error)
            ?? Array.Empty<byte>();
    }
}
