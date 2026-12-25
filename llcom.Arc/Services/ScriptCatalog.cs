using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 旧 UI 设置窗口中的发送/接收转换脚本列表。
/// 脚本名不带扩展名，default 固定存在。
/// </summary>
public static class ScriptCatalog
{
    public static string[] SendScripts() => ListInternal("user_script_send_convert");

    public static string[] ReceiveScripts() => ListInternal("user_script_recv_convert");

    public static string[] List(string kind) => ListInternal(kind);

    public static string DirectoryFor(string kind) => Path.Combine(Global.ProfilePath, kind);

    private static string[] ListInternal(string dirName)
    {
        var dir = DirectoryFor(dirName);
        var files = Directory.Exists(dir)
            ? Directory.GetFiles(dir, "*.lua", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileNameWithoutExtension)
                .Where(name => !string.IsNullOrWhiteSpace(name) && name != "default")
                .Select(name => name!)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray()
            : Array.Empty<string>();
        return new[] { "default" }.Concat(files).ToArray();
    }
}
