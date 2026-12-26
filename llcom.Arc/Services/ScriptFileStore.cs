using Llcom.Arc.Tools;

namespace Llcom.Arc.Services;

/// <summary>
/// 发送/接收转换脚本文件读写。脚本名不带扩展名。
/// </summary>
public static class ScriptFileStore
{
    public const string UserScriptRunKind = "user_script_run";

    public enum SaveStatus
    {
        Success,
        Exists,
        InvalidName,
        Failed,
    }

    public static string Read(string kind, string name)
    {
        var clean = SanitizeScriptName(name)
            ?? throw new ArgumentException("Invalid script name.", nameof(name));
        var path = GetPath(kind, clean);
        var resource = ResolvePath(Global.ContentRoot, kind, clean);
        if (string.Equals(clean, "default", StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(resource) && File.Exists(path)) return File.ReadAllText(path);
            return File.Exists(resource)
                ? File.ReadAllText(resource)
                : "-- " + clean + "\r\n";
        }
        if (File.Exists(path)) return File.ReadAllText(path);
        return File.Exists(resource) ? File.ReadAllText(resource) : "-- " + clean + "\r\n";
    }

    public static void Write(string kind, string name, string content)
    {
        var path = GetPath(kind, name);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, content);
    }

    public static string Create(string kind, string name)
    {
        var clean = SanitizeScriptName(name) ?? "new script";
        var path = GetPath(kind, clean);
        if (!File.Exists(path)) Write(kind, clean, "-- " + clean + "\r\n");
        return clean;
    }

    public enum CreateStatus
    {
        Success,
        EmptyName,
        InvalidName,
        Exists,
        Failed,
    }

    /// <summary>
    /// 严格新建脚本：空名、非法名、重名均返回明确状态，绝不静默改名或覆盖已有脚本。
    /// 对齐旧 UI llcom/View/MainWindow.xaml.cs:959-983 与 SettingWindow.xaml.cs:289-313 的校验语义。
    /// </summary>
    public static CreateStatus CreateChecked(
        string kind, string? name, out string? createdName, out string? error)
    {
        createdName = null;
        error = null;
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "Empty file name";
            return CreateStatus.EmptyName;
        }

        var clean = SanitizeScriptName(name);
        if (clean is null || !IsSafeSegment(kind))
        {
            error = "Invalid file name";
            return CreateStatus.InvalidName;
        }

        try
        {
            var path = GetPath(kind, clean);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(path))
            {
                error = "File already exists";
                return CreateStatus.Exists;
            }
            File.WriteAllText(path, "-- " + clean + "\r\n");
            createdName = clean;
            return CreateStatus.Success;
        }
        catch (ArgumentException)
        {
            error = "Invalid file name";
            return CreateStatus.InvalidName;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return CreateStatus.Failed;
        }
    }

    public static string GetPath(string kind, string name) =>
        ResolvePath(Global.ProfilePath, kind, name);

    /// <summary>
    /// 解析脚本完整路径：校验 kind 目录段与 name 文件名，并通过 GetFullPath + 前缀边界检查
    /// 确保结果始终落在对应根目录下，拒绝 ..、路径分隔符、NUL 与绝对路径。
    /// </summary>
    private static string ResolvePath(string root, string kind, string name)
    {
        if (!IsSafeSegment(kind))
            throw new ArgumentException("Invalid script category.", nameof(kind));
        var clean = SanitizeScriptName(name)
            ?? throw new ArgumentException("Invalid script name.", nameof(name));
        var baseDir = Path.GetFullPath(Path.Combine(root, kind));
        var path = Path.GetFullPath(Path.Combine(baseDir, clean + ".lua"));
        if (!path.StartsWith(baseDir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("Invalid script name.", nameof(name));
        return path;
    }

    private static bool IsSafeSegment(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment)) return false;
        var value = segment.Trim();
        if (value.Contains("..", StringComparison.Ordinal)) return false;
        var invalid = Path.GetInvalidFileNameChars()
            .Concat(new[] { '/', '\\', ':', '\0' })
            .Distinct()
            .ToArray();
        if (value.IndexOfAny(invalid) >= 0) return false;
        if (value.All(c => c == '.' || char.IsWhiteSpace(c))) return false;
        return !Path.IsPathRooted(value);
    }

    /// <summary>
    /// 规范化用户输入的本地脚本名：去掉末尾 .lua，拒绝路径分隔符、..、NUL 及非法文件名字符。
    /// 返回 null 表示文件名不可用。
    /// </summary>
    public static string? SanitizeScriptName(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var name = input.Trim();
        if (name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
            name = name[..^4].Trim();
        if (string.IsNullOrEmpty(name)) return null;
        if (name.Contains("..", StringComparison.Ordinal)) return null;

        var invalid = Path.GetInvalidFileNameChars()
            .Concat(new[] { '/', '\\', ':', '\0' })
            .Distinct()
            .ToArray();
        if (name.IndexOfAny(invalid) >= 0) return null;
        if (name.All(c => c == '.' || char.IsWhiteSpace(c))) return null;
        return name;
    }

    /// <summary>
    /// 保存在线脚本到 user_script_run。重名时返回 Exists 且不覆盖已有文件。
    /// </summary>
    public static SaveStatus SaveUserScript(
        string? inputName,
        string scriptContent,
        out string? filePath,
        out string? error)
    {
        filePath = null;
        error = null;
        var name = SanitizeScriptName(inputName);
        if (name is null)
        {
            error = "Invalid file name";
            return SaveStatus.InvalidName;
        }

        try
        {
            var baseDir = Path.GetFullPath(Path.Combine(Global.ProfilePath, UserScriptRunKind));
            var path = Path.GetFullPath(Path.Combine(baseDir, name + ".lua"));
            if (!path.StartsWith(baseDir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                error = "Invalid file name";
                return SaveStatus.InvalidName;
            }

            if (File.Exists(path))
            {
                filePath = path;
                error = "File already exists";
                return SaveStatus.Exists;
            }

            Directory.CreateDirectory(baseDir);
            File.WriteAllText(path, scriptContent ?? "");
            filePath = path;
            Global.RefreshLuaScriptList();
            return SaveStatus.Success;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return SaveStatus.Failed;
        }
    }
}
