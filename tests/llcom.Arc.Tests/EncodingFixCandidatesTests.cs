using System.Collections;
using System.Reflection;
using System.Text;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Views;
using Xunit;
using ArcButton = AwA.Arc.Button;

namespace Llcom.Arc.Tests;

/// <summary>
/// 旧 UI EncodingFixPage.xaml.cs:34-80 的 6×6 去对角编码对全组合候选与一键复制回归测试。
/// 全部断言基于编码对与解码结果，不硬编码中英文界面文案。
/// </summary>
public sealed class EncodingFixCandidatesTests
{
    static EncodingFixCandidatesTests() =>
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static readonly MethodInfo BuildMethod = typeof(Component).GetMethod(
        "Build",
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    private static readonly string[] OldUiEncodings =
    {
        "UTF-8", "GBK", "windows-1252", "Big5", "Shift_Jis", "iso-8859-1",
    };

    private static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    private static Node Build(EncodingFixPage page) => (Node)BuildMethod.Invoke(page, null)!;

    private static T? Prop<T>(object obj, string name) where T : class
        => obj.GetType().GetProperty(name)?.GetValue(obj) as T;

    private static string? StringProp(object obj, string name)
        => obj.GetType().GetProperty(name)?.GetValue(obj) as string;

    private static IEnumerable<Node> Walk(Node node)
    {
        yield return node;
        if (node.GetType().GetProperty("Children")?.GetValue(node) is not IEnumerable children)
            yield break;
        foreach (var child in children)
        {
            if (child is Node childNode)
            {
                foreach (var descendant in Walk(childNode))
                    yield return descendant;
            }
            else if (child is IEnumerable nested && child is not string)
            {
                foreach (var item in nested)
                {
                    if (item is Node nestedNode)
                    {
                        foreach (var descendant in Walk(nestedNode))
                            yield return descendant;
                    }
                }
            }
        }
    }

    private static void SetInput(TextBox box, string text)
    {
        var changed = Prop<Action<string>>(box, "TextChanged");
        Assert.NotNull(changed);
        changed!(text);
    }

    private static void Click(ArcButton button)
    {
        var onClick = Prop<Delegate>(button, "OnClick");
        Assert.NotNull(onClick);
        var args = onClick!.Method.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray();
        onClick.DynamicInvoke(args);
    }

    [Fact]
    public void Encodings_MatchOldUiSixEncodings()
    {
        Assert.Equal(OldUiEncodings.Length, EncodingFixService.Encodings.Count);
        for (var i = 0; i < OldUiEncodings.Length; i++)
            Assert.Equal(OldUiEncodings[i], EncodingFixService.Encodings[i], ignoreCase: true);
    }

    [Fact]
    public void BuildCandidates_EnumeratesAllThirtyPairsInOldUiOrder()
    {
        const string input = "Hello 123";
        var candidates = EncodingFixService.BuildCandidates(input);

        var expected = new List<(string From, string Target)>();
        foreach (var target in EncodingFixService.Encodings)
        foreach (var from in EncodingFixService.Encodings)
        {
            if (string.Equals(from, target, StringComparison.OrdinalIgnoreCase))
                continue;
            expected.Add((from, target));
        }

        Assert.Equal(30, expected.Count);
        Assert.Equal(expected, candidates.Select(c => (c.From, c.Target)));
        Assert.All(candidates, c =>
        {
            Assert.False(string.Equals(c.From, c.Target, StringComparison.OrdinalIgnoreCase));
            Assert.False(string.IsNullOrEmpty(c.Result));
            Assert.Equal(EncodingFixService.Apply(input, c.From, c.Target), c.Result);
            Assert.Equal(c.Target, c.Raw);
            Assert.Contains(c.From, c.Pair);
            Assert.Contains(c.Target, c.Pair);
        });
    }

    [Fact]
    public void BuildCandidates_EmptyInputReturnsEmpty()
    {
        Assert.Empty(EncodingFixService.BuildCandidates(""));
    }

    [Fact]
    public void BuildCandidates_RecoversGarbledChineseText()
    {
        var original = "中文测试";
        var garbled = Encoding.GetEncoding("iso-8859-1")
            .GetString(Encoding.GetEncoding("GBK").GetBytes(original));

        var candidates = EncodingFixService.BuildCandidates(garbled);
        // windows-1252 与 iso-8859-1 对 0x80-0xFF 的多数字节映射一致，两者都可能还原出原文。
        Assert.Contains(candidates, c =>
            c.From == "iso-8859-1" && c.Target == "GBK" && c.Result == original);
    }

    [Fact]
    public void Apply_SingleConversionBehaviorUnchanged()
    {
        Assert.Equal("中文", EncodingFixService.Apply("中文", "UTF-8", "UTF-8"));
        Assert.Equal("A", EncodingFixService.Apply("A", "GBK", "windows-1252"));
        Assert.Equal(
            Encoding.GetEncoding("GBK").GetString(Encoding.GetEncoding("UTF-8").GetBytes("测试")),
            EncodingFixService.Apply("测试", "UTF-8", "GBK"));
    }

    [Fact]
    public void EncodingFixPage_InputChangeShowsAllCandidatesWithPerItemCopy()
    {
        var page = new EncodingFixPage();
        var root = Build(page);
        var input = Walk(root).OfType<TextBox>()
            .First(b => b.AcceptsReturn && !b.IsReadOnly);
        SetInput(input, "Hello 123");

        root = Build(page);
        var candidates = EncodingFixService.BuildCandidates("Hello 123");
        Assert.Equal(30, candidates.Count);

        var copyLabel = L("ArcCopy", "Copy");
        var copyButtons = Walk(root).OfType<ArcButton>()
            .Where(b => Walk(b).OfType<TextNode>().Any(s => StringProp(s, "Text") == copyLabel))
            .ToArray();
        // 30 个候选各一个复制按钮，另加单次转换区的复制按钮。
        Assert.Equal(candidates.Count + 1, copyButtons.Length);

        var texts = Walk(root).OfType<TextNode>()
            .Select(s => StringProp(s, "Text") ?? "")
            .ToArray();
        foreach (var candidate in candidates)
            Assert.Contains(candidate.Pair, texts);
    }

    [Fact]
    public void EncodingFixPage_CopyFallbackPlacesResultInOutputWhenClipboardUnavailable()
    {
        var page = new EncodingFixPage();
        var root = Build(page);
        var input = Walk(root).OfType<TextBox>()
            .First(b => b.AcceptsReturn && !b.IsReadOnly);
        SetInput(input, "中文测试");

        root = Build(page);
        var copyLabel = L("ArcCopy", "Copy");
        var candidateCopy = Walk(root).OfType<ArcButton>()
            .Where(b => Walk(b).OfType<TextNode>().Any(s => StringProp(s, "Text") == copyLabel))
            .Skip(1)
            .First();
        Click(candidateCopy);

        var output = Walk(Build(page)).OfType<TextBox>()
            .First(b => b.IsReadOnly);
        Assert.Contains(output.Text, EncodingFixService.BuildCandidates("中文测试").Select(c => c.Result));
    }
}
