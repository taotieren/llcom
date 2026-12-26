using System.Text;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Tests;

/// <summary>
/// 测试临时脚本目录助手。始终以生产服务实际读取的 <see cref="Global.ProfilePath"/> 为根
/// （非 root 便携部署时等于 AppContext.BaseDirectory，Unix root 下回退用户数据目录），
/// 写入前记录文件原始状态，释放时仅删除本次新建文件并恢复被覆盖内容。
/// </summary>
internal sealed class TestScriptDirectory : IDisposable
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    private readonly List<(string Path, byte[]? Content)> _backups = new();

    public TestScriptDirectory(string kind)
    {
        DirectoryPath = Path.GetFullPath(Path.Combine(Global.ProfilePath, kind));
        Directory.CreateDirectory(DirectoryPath);
    }

    public string DirectoryPath { get; }

    /// <summary>写入临时脚本（文件名为含 .lua 的文件名），并记录其原始内容以便还原。</summary>
    public string Write(string fileName, string content)
    {
        var path = Resolve(fileName);
        TrackPath(path);
        File.WriteAllText(path, content, Utf8NoBom);
        return path;
    }

    /// <summary>仅记录文件原始状态；用于生产代码可能自动创建的文件（如 default.lua）。</summary>
    public void Track(string fileName) => TrackPath(Resolve(fileName));

    private string Resolve(string fileName)
    {
        var prefix = DirectoryPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(prefix, fileName));
        if (!full.StartsWith(prefix, StringComparison.Ordinal))
            throw new ArgumentException("测试脚本文件名必须位于当前脚本目录内", nameof(fileName));
        return full;
    }

    private void TrackPath(string path)
    {
        foreach (var backup in _backups)
        {
            if (string.Equals(backup.Path, path, StringComparison.Ordinal)) return;
        }
        _backups.Add((path, File.Exists(path) ? File.ReadAllBytes(path) : null));
    }

    public void Dispose()
    {
        for (var i = _backups.Count - 1; i >= 0; i--)
        {
            var (path, content) = _backups[i];
            try
            {
                if (content is null)
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                else File.WriteAllBytes(path, content);
            }
            catch { }
        }
        _backups.Clear();
    }
}
