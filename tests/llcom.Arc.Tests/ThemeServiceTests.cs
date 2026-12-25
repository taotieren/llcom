using AwA.Arc;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 亮色/暗色/跟随系统主题服务的回归测试。与 SettingsBackupTests 共用独占集合，
/// 避免 LoadFrom 改写静态 LastLoadError 影响并行测试；全局配置与 ArcTheme 状态在 finally 中还原。
/// </summary>
[Collection("GlobalAppPath")]
public sealed class ThemeServiceTests
{
    [Theory]
    [InlineData(null, ThemeService.Light)]
    [InlineData("", ThemeService.Light)]
    [InlineData("   ", ThemeService.Light)]
    [InlineData("sepia", ThemeService.Light)]
    [InlineData("light", ThemeService.Light)]
    [InlineData("LIGHT", ThemeService.Light)]
    [InlineData("dark", ThemeService.Dark)]
    [InlineData("DARK", ThemeService.Dark)]
    [InlineData("Dark", ThemeService.Dark)]
    [InlineData("system", ThemeService.System)]
    [InlineData("SYSTEM", ThemeService.System)]
    public void Normalize_AcceptsDarkSystemAndFallsBackToLight(string? value, string expected)
        => Assert.Equal(expected, ThemeService.Normalize(value));

    [Theory]
    [InlineData("{\"theme\":\"sepia\"}", ThemeService.Light)]
    [InlineData("{\"theme\":\"dark\"}", ThemeService.Dark)]
    [InlineData("{\"theme\":\"DARK\"}", ThemeService.Dark)]
    [InlineData("{\"theme\":\"system\"}", ThemeService.System)]
    [InlineData("{}", ThemeService.Light)]
    public void LoadFrom_SanitizesAndPreservesTheme(string json, string expected)
    {
        var path = Path.Combine(Path.GetTempPath(), $"llcom-theme-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        try
        {
            var loaded = Settings.LoadFrom(path);
            Assert.Equal(expected, loaded.theme);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            var backup = Settings.GetBackupPath(path);
            if (File.Exists(backup)) File.Delete(backup);
        }
    }

    [Theory]
    [InlineData("dark", ThemeService.Dark, ArcAppearance.Dark)]
    [InlineData("DARK", ThemeService.Dark, ArcAppearance.Dark)]
    [InlineData("light", ThemeService.Light, ArcAppearance.Light)]
    [InlineData("invalid", ThemeService.Light, ArcAppearance.Light)]
    [InlineData("system", ThemeService.Light, ArcAppearance.Light)]
    public void Apply_KeepsArcThemeAndServiceInSync(
        string theme, string expectedMode, ArcAppearance expectedAppearance)
    {
        var original = Global.setting.theme;
        try
        {
            Global.setting.theme = theme;
            ThemeService.Apply(Global.setting.theme);
            Assert.Equal(expectedMode, ThemeService.Current);
            Assert.Equal(expectedAppearance, ArcTheme.Current.Appearance);
        }
        finally
        {
            Global.setting.theme = original;
            ThemeService.Apply(original);
        }
    }

    [Theory]
    [InlineData("light", WindowTheme.Light)]
    [InlineData("dark", WindowTheme.Dark)]
    [InlineData("system", WindowTheme.System)]
    [InlineData("invalid", WindowTheme.Light)]
    public void ToWindowTheme_MapsConfiguredMode(string theme, WindowTheme expected)
        => Assert.Equal(expected, ThemeService.ToWindowTheme(theme));

    [Fact]
    public void SystemTheme_TracksPrefersDarkChanged_AndSyncsArcRootAndWindowTheme()
    {
        var original = Global.setting.theme;
        var appearance = new FakeAppearancePreference { PrefersDark = false };
        var root = new UIRoot(new TestDispatcher());
        var windowThemes = new List<WindowTheme>();
        void OnWindowThemeChanged(WindowTheme theme) => windowThemes.Add(theme);

        try
        {
            ThemeService.ApplyToRoot(root);
            ThemeService.WindowThemeChanged += OnWindowThemeChanged;
            Global.setting.theme = ThemeService.System;
            ThemeService.BindAppearance(appearance);

            Assert.Equal(ThemeService.Light, ThemeService.Current);
            Assert.Equal(ArcAppearance.Light, ArcTheme.Current.Appearance);
            Assert.Equal(ThemeService.Light, root.RootElement.GetAttributeOverride("data-theme"));
            Assert.Equal(WindowTheme.System, windowThemes[^1]);

            appearance.PrefersDark = true;
            appearance.RaiseChanged();

            Assert.Equal(ThemeService.Dark, ThemeService.Current);
            Assert.Equal(ArcAppearance.Dark, ArcTheme.Current.Appearance);
            Assert.Equal(ThemeService.Dark, root.RootElement.GetAttributeOverride("data-theme"));
            Assert.Equal(WindowTheme.System, windowThemes[^1]);

            appearance.PrefersDark = false;
            appearance.RaiseChanged();

            Assert.Equal(ThemeService.Light, ThemeService.Current);
            Assert.Equal(ArcAppearance.Light, ArcTheme.Current.Appearance);
            Assert.Equal(ThemeService.Light, root.RootElement.GetAttributeOverride("data-theme"));

            // 显式 dark/light 时系统偏好不应覆盖用户选择，原生标题栏同步为 Dark。
            Global.setting.theme = ThemeService.Dark;
            ThemeService.Apply(Global.setting.theme);
            appearance.PrefersDark = true;
            appearance.RaiseChanged();
            Assert.Equal(ThemeService.Dark, ThemeService.Current);
            Assert.Equal(WindowTheme.Dark, windowThemes[^1]);
        }
        finally
        {
            ThemeService.WindowThemeChanged -= OnWindowThemeChanged;
            ThemeService.BindAppearance(null);
            Global.setting.theme = original;
            ThemeService.Apply(original);
        }
    }

    private sealed class FakeAppearancePreference : IAppearancePreference
    {
        private bool _prefersDark;
        public bool PrefersDark
        {
            get => _prefersDark;
            set => _prefersDark = value;
        }

        public event Action<bool>? PrefersDarkChanged;
        public void RaiseChanged() => PrefersDarkChanged?.Invoke(_prefersDark);
    }

    private sealed class TestDispatcher : IDispatcher
    {
        public bool CheckAccess() => true;
        public void Post(Action action) => action();
    }
}
