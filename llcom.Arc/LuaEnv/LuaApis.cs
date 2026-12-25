using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using Llcom.Arc.Models;
using Llcom.Arc.Tools;
using NLua;

namespace Llcom.Arc.LuaEnv;

/// <summary>
/// 跨平台 Lua API，保持当前主项目的调用语义。
/// </summary>
public static class LuaApis
{
    public static event EventHandler? PrintLuaLog;
    public static event EventHandler<LinePlotPoint>? LinePlotAdd;

    public static Func<string, string, string?, Task<(bool Ok, string Value)>>? InputBoxHandler { get; set; }

    public static void PrintLog(string log)
    {
        Logger.AddLuaLog(log);
        PrintLuaLog?.Invoke(DateTime.Now.ToString("[HH:mm:ss:ffff]") + log, EventArgs.Empty);
    }

    /// <summary>
    /// Lua 字符串与本地 ANSI 字节互转共用的平台编码决策。
    /// Windows 文件 API 使用系统 ANSI 代码页（中文系统为 GBK/GB18030），取 CodePagesEncodingProvider
    /// 的代码页 0（.NET Core 的 Encoding.Default 是 UTF-8，不能代表系统 ANSI），失败回退 GB18030；
    /// Linux/macOS 文件系统与 Lua 字符串本身即 UTF-8，恒等映射才能命中中文文件名。
    /// </summary>
    private static Encoding GetLuaAnsiEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (!OperatingSystem.IsWindows()) return Encoding.UTF8;
        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.GetEncoding("GB18030");
        }
        catch (Exception)
        {
            return Encoding.GetEncoding("GB18030");
        }
    }

    /// <summary>
    /// 将 CLR 字符串编码为 UTF-8 字节的 hex，供 !file! 等 Lua 路径统一传参。
    /// Lua 侧只做一次 fromHex() 得到 UTF-8 路径，再由 head.lua 的 io.open 重写
    /// 统一完成 UTF-8→ANSI(Windows)/恒等(Unix)，避免 Windows 上 ANSI 字节被误当 UTF-8 二次转码。
    /// </summary>
    public static string Utf8ToHex(string input) =>
        BitConverter.ToString(Encoding.UTF8.GetBytes(input)).Replace("-", "");

    public static string Utf8ToAsciiHex(string input)
    {
        var encoding = GetLuaAnsiEncoding();
        return BitConverter.ToString(encoding.GetBytes(input)).Replace("-", "");
    }

    public static byte[] Ascii2Utf8(byte[] input)
    {
        // 与 Utf8ToAsciiHex 共用同一编码决策：Unix 直接按 UTF-8 解码，避免把 Lua 错误信息解成乱码；
        // Windows 仍按系统 ANSI（中文系统 GBK/GB18030）解码，保持旧 UI 语义。
        return Encoding.UTF8.GetBytes(GetLuaAnsiEncoding().GetString(input));
    }

    public static string GetPath() => Global.ProfilePath;

    public static string QuickSendList(int id)
    {
        var qs = Global.setting.quickSend;
        if (qs.Count < id || id <= 0) return "";
        return qs[id - 1].hex ? "H" + qs[id - 1].text : "S" + qs[id - 1].text;
    }

    public static bool InputBox(string prompt, out string returnValue, string defaultInput = "", string? title = null)
    {
        var handler = InputBoxHandler;
        if (handler == null)
        {
            returnValue = defaultInput;
            return false;
        }
        try
        {
            var result = handler(prompt, defaultInput, title).GetAwaiter().GetResult();
            returnValue = result.Value;
            return result.Ok;
        }
        catch
        {
            // 弹窗不可用时返回取消语义，避免 UI 异常穿透到 Lua 回调导致脚本崩溃。
            returnValue = defaultInput;
            return false;
        }
    }

    public static void AddPoint(double n, int l) =>
        LinePlotAdd?.Invoke(null, new LinePlotPoint { N = n, Line = l });

    private static readonly ConcurrentDictionary<string, Func<byte[]?, LuaTable?, bool>> SendChannels = new();

    private static readonly FieldInfo? LuaBaseInterpreterField =
        typeof(LuaBase).GetField("_lua", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? LuaTablePushMethod =
        typeof(LuaTable).GetMethod("Push", BindingFlags.Instance | BindingFlags.NonPublic);
    // 旧版 LuaTable.Get<byte[]>() 取原始字节的复合通道字段；topic/client/from 等仍保持文本语义。
    private static readonly string[] BinaryFields = { "payload", "data" };

    public static void SendChannelsRegister(string channel, Func<byte[]?, LuaTable?, bool> callback) =>
        SendChannels[channel] = callback;

    // 默认参数让 NLua 支持双参 apiSend("uart", "ok!") 与三参 apiSend("mqtt", nil, {...})。
    public static bool Send(string channel, byte[]? data, LuaTable? table = null)
    {
        if (!SendChannels.TryGetValue(channel, out var callback)) return false;
        if (table is null || LuaBaseInterpreterField?.GetValue(table) is not Lua interpreter)
            return callback(data, table);

        var state = interpreter.State;
        var encoding = state.Encoding;
        var top = state.GetTop();
        var overridden = new List<(string Field, byte[] Original)>();
        try
        {
            // NLua 的 LuaTable[string] 会按 State.Encoding(UTF8) 解码 Lua 字符串，0x80-0xFF 不可逆；
            // 先用 Latin1 一字节一字符无损读出原始字节，再以 byte[] 临时替换二进制字段供通道回调读取。
            state.Encoding = Encoding.Latin1;
            foreach (var field in BinaryFields)
            {
                if (table[field] is string latin1)
                    overridden.Add((field, Encoding.Latin1.GetBytes(latin1)));
            }
            state.Encoding = encoding;
            foreach (var (field, raw) in overridden)
                table[field] = raw;

            return callback(data, table);
        }
        finally
        {
            state.Encoding = encoding;
            if (overridden.Count > 0)
            {
                // 回调结束后还原 Lua 表，避免污染脚本复用的 table。
                try
                {
                    LuaTablePushMethod?.Invoke(table, new object[] { state });
                    foreach (var (field, original) in overridden)
                    {
                        state.PushBuffer(original);
                        state.SetField(-2, field);
                    }
                }
                catch { }
            }
            state.SetTop(top);
        }
    }

    /// <summary>
    /// 将 Lua 表字段或返回值统一转成字节数组。NLua 在 State.Encoding 非 null 时把 Lua 字符串
    /// 读成 string，而旧 XLua 的 LuaTable.Get&lt;byte[]&gt; 会自动转成 byte[]；此处补齐等价语义。
    /// </summary>
    public static byte[] ToBytes(object? value)
    {
        switch (value)
        {
            case null:
                return Array.Empty<byte>();
            case byte[] bytes:
                return bytes;
            case string text:
                return Global.GetEncoding().GetBytes(text);
            case LuaTable table:
            {
                var list = new List<byte>();
                for (var i = 1; ; i++)
                {
                    var item = table[i];
                    if (item == null) break;
                    try { list.Add(Convert.ToByte(item)); }
                    catch { break; }
                }
                return list.ToArray();
            }
            case double d:
                return double.IsFinite(d)
                    ? new[] { (byte)Math.Clamp(Math.Round(d), 0, 255) }
                    : Array.Empty<byte>();
            case float f:
                return float.IsFinite(f)
                    ? new[] { (byte)Math.Clamp(Math.Round((double)f), 0, 255) }
                    : Array.Empty<byte>();
            case IConvertible c:
                try { return new[] { c.ToByte(System.Globalization.CultureInfo.InvariantCulture) }; }
                catch { return Array.Empty<byte>(); }
            default:
                return Array.Empty<byte>();
        }
    }

    public static void SendChannelsReceived(string channel, object data) =>
        LuaRunEnv.ChannelReceived(channel, data);
}
