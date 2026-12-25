using System.Text.RegularExpressions;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// C# 运行时遗留清理回归：单文件发布无 IL3000、MCP serverInfo.version 与程序集版本同源。
/// </summary>
public sealed class RuntimeCleanupTests
{
    private sealed class EmptyExecutor : IMcpToolExecutor
    {
        public IReadOnlyList<McpToolInfo> ListTools() => Array.Empty<McpToolInfo>();

        public McpToolResult CallTool(string name, JObject? arguments) =>
            new($"Unknown tool: {name}", IsError: true);
    }

    [Fact]
    public void ServerVersion_MatchesAssemblyVersion_AndCsprojVersion()
    {
        var assemblyVersion = typeof(McpProtocol).Assembly.GetName().Version?.ToString() ?? "0.0.0.0";
        Assert.Equal(assemblyVersion, McpProtocol.ServerVersion);
        Assert.Matches(@"^\d+\.\d+\.\d+\.\d+$", McpProtocol.ServerVersion);
        Assert.Equal(ReadCsprojVersion(), McpProtocol.ServerVersion);
    }

    [Fact]
    public void Initialize_ReturnsAssemblyDerivedServerVersion()
    {
        var response = JObject.Parse(McpProtocol.Dispatch(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""", new EmptyExecutor()));
        var result = Assert.IsType<JObject>(response["result"]);
        Assert.Equal("2025-03-26", result["protocolVersion"]?.Value<string>());

        var serverInfo = Assert.IsType<JObject>(result["serverInfo"]);
        Assert.Equal("llcom", serverInfo["name"]?.Value<string>());
        Assert.Equal(McpProtocol.ServerVersion, serverInfo["version"]?.Value<string>());
        Assert.Equal(
            typeof(McpProtocol).Assembly.GetName().Version?.ToString() ?? "0.0.0.0",
            serverInfo["version"]?.Value<string>());
    }

    [Fact]
    public void FindNativeLibrary_WithoutNativeDll_ReturnsNullWithoutThrowing()
    {
        var baseCandidate = Path.Combine(AppContext.BaseDirectory, SerialMonitorService.NativeLibraryName);
        var appCandidate = Path.Combine(Global.AppPath, SerialMonitorService.NativeLibraryName);
        var found = SerialMonitorService.FindNativeLibrary();

        if (File.Exists(baseCandidate) || File.Exists(appCandidate))
        {
            Assert.NotNull(found);
            Assert.Equal(SerialMonitorService.NativeLibraryName, Path.GetFileName(found));
            Assert.True(File.Exists(found));
        }
        else
        {
            Assert.Null(found);
        }

        var status = SerialMonitorService.Detect();
        Assert.Equal(found is not null, status.NativeDllPresent);
        Assert.False(status.CanEnumerate);
    }

    [Fact]
    public void SerialMonitorService_UsesAppContextBaseDirectory_AndNeverAssemblyLocation()
    {
        var source = ReadRepoFile("llcom.Arc/Services/SerialMonitorService.cs");
        Assert.DoesNotContain("Assembly.Location", source, StringComparison.Ordinal);
        Assert.Contains("AppContext.BaseDirectory", source, StringComparison.Ordinal);
    }

    [Fact]
    public void McpProtocol_DerivesServerVersionFromAssembly_WithoutHardcodedCsprojVersion()
    {
        var source = ReadRepoFile("llcom.Arc/Services/McpProtocol.cs");
        Assert.Contains("Assembly.GetExecutingAssembly()", source, StringComparison.Ordinal);
        Assert.Contains("GetName().Version", source, StringComparison.Ordinal);
        Assert.DoesNotContain($"\"{ReadCsprojVersion()}\"", source, StringComparison.Ordinal);
    }

    private static string ReadCsprojVersion()
    {
        var csproj = ReadRepoFile("llcom.Arc/llcom.Arc.csproj");
        var match = Regex.Match(csproj, @"<Version>([^<]+)</Version>");
        Assert.True(match.Success, "csproj <Version> not found.");
        return match.Groups[1].Value.Trim();
    }

    private static string ReadRepoFile(string relativePath) =>
        File.ReadAllText(Path.Combine(
            FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar)));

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
