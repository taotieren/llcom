using System.Reflection;
using System.Text;
using Llcom.Arc.LuaEnv;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using NLua;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// macOS .app bundle 资源布局（Apple TN2206）与 Global.ContentRoot 解析回归测试。
/// 与 GlobalAppPath 集合共享运行，避免临时替换静态 ContentRoot 影响并行测试。
/// </summary>
[Collection("GlobalAppPath")]
public sealed class MacOsBundleTests
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    [Theory]
    [InlineData("/Applications/llcom.app/Contents/MacOS/", "/Applications/llcom.app/Contents/Resources/")]
    [InlineData("/Applications/llcom.app/Contents/MacOS", "/Applications/llcom.app/Contents/Resources/")]
    [InlineData("/Users/dev/Build/llcom.app/Contents/MacOS/", "/Users/dev/Build/llcom.app/Contents/Resources/")]
    public void ResolveContentRoot_AppBundleMacOsDirectory_PointsToContentsResources(string appPath, string expected)
    {
        Assert.Equal(expected, Global.ResolveContentRoot(appPath));
    }

    [Theory]
    [InlineData("/opt/llcom/")]
    [InlineData("/opt/llcom")]
    [InlineData("/tmp/llcom.app/Contents/Resources/")]
    [InlineData("/tmp/llcom.app/Contents/MacOS/subdir/")]
    [InlineData("/")]
    public void ResolveContentRoot_NonBundleDirectory_EqualsNormalizedAppPath(string appPath)
    {
        Assert.Equal(Path.GetFullPath(appPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            Global.ResolveContentRoot(appPath));
    }

    [Fact]
    public void ContentRoot_DefaultsToAppPath_OutsideAppBundle()
    {
        Assert.Equal(Global.AppPath, Global.ContentRoot);
        Assert.Equal(Global.ResolveContentRoot(Global.AppPath), Global.ContentRoot);
    }

    [Fact]
    public void SimulatedAppBundle_ReadOnlyResourcesAndLuaPackagePath_UseContentRoot()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"llcom-bundle-{Guid.NewGuid():N}");
        var bundle = Path.Combine(tempRoot, "llcom.app");
        var resources = Path.Combine(bundle, "Contents", "Resources");
        var coreScriptSource = RepoPath("llcom.Arc/Assets/DefaultFiles/core_script");
        Directory.CreateDirectory(Path.Combine(bundle, "Contents", "MacOS"));
        Directory.CreateDirectory(Path.Combine(resources, "core_script"));
        foreach (var file in Directory.EnumerateFiles(coreScriptSource, "*.lua"))
            File.Copy(file, Path.Combine(resources, "core_script", Path.GetFileName(file)));
        Directory.CreateDirectory(Path.Combine(resources, "Languages"));
        Directory.CreateDirectory(Path.Combine(resources, "user_script_send_convert"));
        File.WriteAllText(Path.Combine(resources, "Languages", "en-US.json"), "{\"Hello\":\"bundled\"}", Utf8NoBom);
        File.WriteAllText(Path.Combine(resources, "user_script_send_convert", "default.lua"),
            "-- bundled default\r\nreturn 'BUNDLED'\r\n", Utf8NoBom);
        File.WriteAllText(Path.Combine(resources, "LICENSE"), "bundled license", Utf8NoBom);
        File.WriteAllText(Path.Combine(resources, "反馈网址.txt"), "https://example.invalid", Utf8NoBom);

        var field = typeof(Global).GetField("_contentRoot",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var original = field!.GetValue(null);
        field.SetValue(null, resources + Path.DirectorySeparatorChar);
        try
        {
            var expectedContentRoot = resources + Path.DirectorySeparatorChar;
            Assert.Equal(expectedContentRoot, Global.ContentRoot);
            Assert.NotEqual(Global.AppPath, Global.ContentRoot);

            Assert.Equal("bundled license",
                Encoding.UTF8.GetString(Global.GetAssetsFileContent("LICENSE")));
            Assert.Equal("{\"Hello\":\"bundled\"}", Global.LoadLanguageFile("en-US"));
            Assert.Equal("https://example.invalid",
                Encoding.UTF8.GetString(Global.GetAssetsFileContent("反馈网址.txt")));
            Assert.Empty(Global.GetAssetsFileContent("../LICENSE"));

            Assert.Equal("-- bundled default\r\nreturn 'BUNDLED'\r\n",
                ScriptFileStore.Read("user_script_send_convert", "default"));
            Assert.Equal(Path.Combine(resources, "user_script_send_convert"),
                ScriptCatalog.ResourceDirectoryFor("user_script_send_convert"));
            Assert.Contains("default", ScriptCatalog.List("user_script_send_convert"));

            using var lua = new Lua();
            lua["runType"] = "script";
            LuaLoader.Initial(lua, "script");
            var packagePath = lua.DoString("return package.path")[0]?.ToString() ?? "";
            Assert.Contains(Path.Combine(resources, "core_script") + Path.DirectorySeparatorChar + "?.lua",
                packagePath, StringComparison.Ordinal);
        }
        finally
        {
            field.SetValue(null, original);
            try { Directory.Delete(tempRoot, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void ProfileInitializer_CopiesDefaultScriptsFromExplicitContentRoot()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"llcom-init-{Guid.NewGuid():N}");
        var app = Path.Combine(tempRoot, "app");
        var resources = Path.Combine(tempRoot, "Contents", "Resources");
        var profile = Path.Combine(tempRoot, "profile");
        try
        {
            Directory.CreateDirectory(Path.Combine(app, "core_script"));
            File.WriteAllText(Path.Combine(app, "core_script", "head.lua"), "-- stale app core", Utf8NoBom);
            Directory.CreateDirectory(Path.Combine(resources, "core_script"));
            File.WriteAllText(Path.Combine(resources, "core_script", "head.lua"), "-- bundled core", Utf8NoBom);
            Directory.CreateDirectory(Path.Combine(resources, "user_script_run"));
            File.WriteAllText(Path.Combine(resources, "user_script_run", "example.lua"), "-- bundled example", Utf8NoBom);

            ProfileInitializer.EnsureInitialized(app, profile, resources);

            Assert.Equal("-- bundled core", File.ReadAllText(Path.Combine(profile, "core_script", "head.lua")));
            Assert.Equal("-- bundled example", File.ReadAllText(Path.Combine(profile, "user_script_run", "example.lua")));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void GlobalSource_UsesContentRootForReadOnlyAssetLookups()
    {
        var source = ReadRepoFile("llcom.Arc/Tools/Global.cs");
        Assert.Contains("public static string ContentRoot =>", source, StringComparison.Ordinal);
        Assert.Contains("public static string ResolveContentRoot(string appPath)", source, StringComparison.Ordinal);
        Assert.Contains("Path.GetFullPath(ContentRoot)", source, StringComparison.Ordinal);
        Assert.Contains("Path.Combine(ContentRoot, \"Languages\"", source, StringComparison.Ordinal);
        Assert.Contains("ProfileInitializer.EnsureInitialized(AppPath, ProfilePath, ContentRoot)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishScript_UsesNonSingleFileOnlyForOsx_AndValidatesDylibs()
    {
        var script = ReadRepoFile("scripts/publish-arc.sh");

        Assert.Contains("PUBLISH_PROPS=(-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true)",
            script, StringComparison.Ordinal);
        Assert.Contains("osx-*) PUBLISH_PROPS=(-p:PublishSingleFile=false) ;;", script, StringComparison.Ordinal);
        Assert.Contains("\"${PUBLISH_PROPS[@]}\"", script, StringComparison.Ordinal);
        Assert.Contains("for DYLIB in \"liblua54.dylib\" \"libusb-1.0.dylib\" \"libSystem.IO.Ports.Native.dylib\"; do",
            script, StringComparison.Ordinal);
        Assert.Contains("\"$ZIP_VIEW/liblua54.dylib\" \"$ZIP_VIEW/libusb-1.0.dylib\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public void MacOsPackageScript_KeepsOnlyCodeAndDylibsInMacOS_AndMovesResourcesToResources()
    {
        var script = ReadRepoFile("scripts/package-arc-macos.sh");

        Assert.Contains("cp -f \"$DIST_DIR/llcom\" \"$APP/Contents/MacOS/llcom\"", script, StringComparison.Ordinal);
        Assert.Contains("cp -f \"$DIST_DIR/$NATIVE_DYLIB\" \"$APP/Contents/MacOS/$NATIVE_DYLIB\"", script, StringComparison.Ordinal);
        Assert.Contains("libSystem.IO.Ports.Native.dylib", script, StringComparison.Ordinal);
        Assert.Contains("cp -f \"$LIBUSB_SRC\" \"$APP/Contents/MacOS/libusb-1.0.dylib\"", script, StringComparison.Ordinal);
        Assert.Contains("cp -f \"$LIBUSB_SRC\" \"$APP/Contents/MacOS/libusb-1.0.0.dylib\"", script, StringComparison.Ordinal);
        Assert.Contains("! -name libSystem.IO.Ports.Native.dylib", script, StringComparison.Ordinal);
        foreach (var resource in new[]
                 {
                     "core_script", "user_script_run", "user_script_send_convert", "user_script_recv_convert",
                     "Languages", "icons", "LICENSE", "THIRD-PARTY-NOTICES.txt", "反馈网址.txt", "llcom.icns",
                 })
        {
            Assert.Contains(resource, script, StringComparison.Ordinal);
        }
        Assert.Contains("$APP/Contents/Resources/$RESOURCE_DIR", script, StringComparison.Ordinal);
        Assert.Contains("$APP/Contents/Resources/$RESOURCE_FILE", script, StringComparison.Ordinal);
        Assert.Contains("<string>15.0</string>", script, StringComparison.Ordinal);
        Assert.Contains("LLCOM_CODESIGN_IDENTITY", script, StringComparison.Ordinal);
        Assert.Contains("codesign --force --options runtime --timestamp", script, StringComparison.Ordinal);
        Assert.Contains("默认不执行代码签名与公证", script, StringComparison.Ordinal);
        Assert.Contains("Global.AppPath", script, StringComparison.Ordinal);
        Assert.Contains("Global.ContentRoot", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_DocumentsMacOsBundleLayout_NonSingleFilePublish_AndSigningPrerequisites()
    {
        var readme = ReadRepoFile("llcom.Arc/README.md");

        Assert.Contains("Contents/MacOS", readme, StringComparison.Ordinal);
        Assert.Contains("Contents/Resources", readme, StringComparison.Ordinal);
        Assert.Contains("Global.ContentRoot", readme, StringComparison.Ordinal);
        Assert.Contains("-p:PublishSingleFile=false", readme, StringComparison.Ordinal);
        Assert.Contains("IncludeNativeLibrariesForSelfExtract", readme, StringComparison.Ordinal);
        Assert.Contains("LLCOM_CODESIGN_IDENTITY", readme, StringComparison.Ordinal);
        Assert.Contains("notarytool", readme, StringComparison.Ordinal);
        Assert.Contains("Developer ID", readme, StringComparison.Ordinal);
    }

    private static string ReadRepoFile(string relativePath) =>
        File.ReadAllText(RepoPath(relativePath), Encoding.UTF8);

    private static string RepoPath(string relativePath) =>
        Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "llcom.Arc", "llcom.Arc.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
