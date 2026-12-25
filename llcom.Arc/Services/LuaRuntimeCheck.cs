using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Tools;
using NLua;

namespace Llcom.Arc.Services;

public static class LuaRuntimeCheck
{
    /// <summary>
    /// 真实初始化自检：验证语言资源与 core_script 加载链路，避免缺失资源时 --check 仍假阳性报 ok。
    /// 输出格式保持不变。
    /// </summary>
    public static string Describe() => Describe(out _);

    /// <summary>
    /// 与 <see cref="Describe()"/> 输出一致，同时通过 ok 返回资源与 Lua 运行时是否就绪，供 --check 决定退出码。
    /// </summary>
    public static string Describe(out bool ok)
    {
        try
        {
            foreach (var culture in new[] { "en-US", "zh-CN" })
            {
                if (Global.LoadLanguageFile(culture) is null)
                    throw new FileNotFoundException($"language resource missing: Languages/{culture}.json");
            }
            if (Global.GetAssetsFileContent("core_script/head.lua").Length == 0)
                throw new FileNotFoundException("core resource missing: core_script/head.lua");

            using var lua = new Lua();
            lua.State.Encoding = Encoding.UTF8;
            lua["runType"] = "script";
            LuaLoader.Initial(lua, "script");
            var result = lua.DoString("return 6 * 7");
            var value = result.Length > 0 ? result[0] : null;
            ok = true;
            return $"Lua runtime: ok ({value})";
        }
        catch (Exception ex)
        {
            ok = false;
            return $"Lua runtime: unavailable ({ex.Message})";
        }
    }
}
