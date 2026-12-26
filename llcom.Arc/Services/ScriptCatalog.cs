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

    /// <summary>只读默认脚本目录（macOS .app 下位于 Contents/Resources，其它平台与 AppPath 一致）。</summary>
    public static string ResourceDirectoryFor(string kind) => Path.Combine(Global.ContentRoot, kind);

    private static string[] ListInternal(string dirName)
    {
        var files = new[] { DirectoryFor(dirName), ResourceDirectoryFor(dirName) }
            .Where(Directory.Exists)
            .SelectMany(dir => Directory.GetFiles(dir, "*.lua", SearchOption.TopDirectoryOnly))
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !string.IsNullOrWhiteSpace(name) && name != "default")
            .Select(name => name!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        return new[] { "default" }.Concat(files).ToArray();
    }
}
