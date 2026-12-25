using System.Collections;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 接收显示前 Lua 转换。语义来自旧 UI DataShowPage.xaml.cs:199-203：
/// 无条件运行 {recvScript}.lua（含 default.lua），传入 ["uartData", data]，
/// 路径 "user_script_recv_convert/"；异常时写日志并丢弃该次显示，不静默回退原文。
/// 快捷发送期间的临时接收脚本由 QuickSendReceiveScriptService 提供。
/// </summary>
public static class ReceiveConvertService
{
    public static byte[] Convert(byte[] data, string? script = null)
    {
        var name = string.IsNullOrWhiteSpace(script)
            ? QuickSendReceiveScriptService.EffectiveScript
            : script;
        if (string.IsNullOrWhiteSpace(name)) name = QuickSendReceiveScriptService.DefaultScript;

        try
        {
            // LuaLoader.Run 内部吞异常并经 error 返回；此处记录日志并丢弃数据，
            // 避免向未捕获异常的 DeviceState.OnDataShow 事件链抛出。
            var result = LuaLoader.Run(
                $"{name}.lua",
                new ArrayList { "uartData", data },
                QuickSendReceiveScriptService.ScriptPath,
                out var error) ?? Array.Empty<byte>();
            if (error != null)
            {
                LuaApis.PrintLog("lua receive-convert error:\r\n" + error);
                return Array.Empty<byte>();
            }

            // default.lua 等透传脚本返回同一份 uartData；保持引用身份以兼容现有调用方。
            return result.Length == data.Length && result.AsSpan().SequenceEqual(data)
                ? data
                : result;
        }
        catch (Exception ex)
        {
            LuaApis.PrintLog("lua receive-convert error:\r\n" + ex);
            return Array.Empty<byte>();
        }
    }
}
