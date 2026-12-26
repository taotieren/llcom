using System.Text;
using Llcom.Arc.Tools;
using Newtonsoft.Json;

namespace Llcom.Arc.Services;

/// <summary>
/// 读取现有 Languages/*.json 的轻量本地化服务。
/// 键名与当前主项目语言文件保持一致，不修改语言资源格式。
/// </summary>
public sealed class LanguageService
{
    private static readonly LanguageService _instance = new();

    private Dictionary<string, string> _strings = new(StringComparer.Ordinal);
    private string _culture = "";

    public static LanguageService Instance => _instance;

    public event EventHandler? Changed;

    public string Culture => string.IsNullOrWhiteSpace(_culture) ? "en-US" : _culture;

    public IReadOnlyList<string> Cultures { get; private set; } = new[] { "en-US", "zh-CN" };

    private LanguageService()
    {
        var requested = Global.setting?.language;
        Load(string.IsNullOrWhiteSpace(requested) ? "en-US" : requested);
    }

    public void Load(string culture)
    {
        var requested = string.IsNullOrWhiteSpace(culture) ? "en-US" : culture.Trim();
        var json = ReadLanguageJson(requested);
        if (json is null)
        {
            requested = "en-US";
            json = ReadLanguageJson("en-US");
        }

        _strings = new Dictionary<string, string>(StringComparer.Ordinal);
        if (json is not null)
        {
            try
            {
                var loaded = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
                if (loaded != null) _strings = loaded;
            }
            catch
            {
                // 语言文件损坏时回退到英文默认文本。
            }
        }

        _culture = requested;
        // 构造函数会在 Global.setting 初始化期间被调用，此时 setting 可能尚未就绪。
        if (Global.setting != null)
        {
            Global.setting.language = requested;
            Global.setting.Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 仅读取语言资源、不写盘：优先取 ContentRoot 安装包只读资源（macOS .app 下位于 Contents/Resources，
    /// 其它平台与 AppPath 一致，升级后随包更新且不写入签名封印），
    /// 安装包缺失时才回退到 ProfilePath 下的用户覆盖文件。
    /// </summary>
    private static string? ReadLanguageJson(string culture)
    {
        if (string.IsNullOrWhiteSpace(culture)
            || culture.Contains("..", StringComparison.Ordinal)
            || culture.Contains('\0')
            || culture.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;

        try
        {
            var installed = Global.LoadLanguageFile(culture);
            if (installed != null) return installed;

            var overridePath = Path.Combine(Global.ProfilePath, "Languages", culture + ".json");
            return File.Exists(overridePath) ? File.ReadAllText(overridePath, Encoding.UTF8) : null;
        }
        catch
        {
            return null;
        }
    }

    public string T(string key, string fallback)
    {
        return _strings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : fallback;
    }
}
