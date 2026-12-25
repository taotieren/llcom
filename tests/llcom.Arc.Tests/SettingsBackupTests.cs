using System.Text;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// settings.json 备份/损坏保护与首次启动快捷发送示例的回归测试。
/// 与 ArcSecurityRecoveryRegressionTests 共用独占集合，避免静态 LastLoadError 受并行测试干扰。
/// </summary>
[Collection("GlobalAppPath")]
public sealed class SettingsBackupTests
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private static string NewTempPath()
        => Path.Combine(Path.GetTempPath(), $"llcom-settings-backup-{Guid.NewGuid():N}.json");

    private static void Cleanup(string path)
    {
        foreach (var candidate in new[] { path, Settings.GetBackupPath(path) })
        {
            try { if (File.Exists(candidate)) File.Delete(candidate); } catch { }
        }
    }

    [Fact]
    public void FirstRunLoad_WritesSixQuickSendExamplesAndBackup()
    {
        var path = NewTempPath();
        try
        {
            Assert.False(File.Exists(path));
            var loaded = Settings.LoadFrom(path, out var error);

            Assert.Null(error);
            Assert.Null(Settings.LastLoadError);
            Assert.True(File.Exists(path));
            Assert.True(File.Exists(Settings.GetBackupPath(path)));

            loaded.EnsureQuickSendLists();
            Assert.Equal(10, loaded.quickSendList.Count);
            var items = loaded.quickSendList[0];
            Assert.Equal(6, items.Count);
            Assert.Equal(new[]
            {
                "example string",
                "lua可通过接口获取此处数据",
                "aa 01 02 0d 0a",
                "此处数据会被lua处理",
                "右击序号可以更改这一行的位置",
                "",
            }, items.Select(i => i.text));
            Assert.Equal(1, items[0].id);
            Assert.Equal("右击更改此处文字", items[0].commit);
            Assert.False(items[0].hex);
            Assert.Equal(3, items[2].id);
            Assert.Equal("Hex数据也能发", items[2].commit);
            Assert.True(items[2].hex);
            Assert.Equal(6, items[5].id);
            Assert.False(items[5].hex);
            Assert.All(Enumerable.Range(1, 9), i => Assert.Empty(loaded.quickSendList[i]));
            Assert.Equal(File.ReadAllText(path), File.ReadAllText(Settings.GetBackupPath(path)));

            // 内存中直接 new Settings() 不应被注入示例。
            Assert.Empty(new Settings().quickSendList);
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void UserClearsQuickSend_RestartDoesNotRestoreExamples()
    {
        var path = NewTempPath();
        try
        {
            var first = Settings.LoadFrom(path, out _);
            Assert.Equal(6, first.quickSendList[0].Count);

            // 模拟用户清空后保存配置（只写目标文件，避免触碰 Global 配置路径）。
            first.quickSendList[0].Clear();
            first.SaveTo(path);
            var clearedJson = File.ReadAllText(path);

            var second = Settings.LoadFrom(path, out var error);
            Assert.Null(error);
            Assert.Empty(second.quickSendList[0]);
            Assert.Equal(10, second.quickSendList.Count);
            Assert.Equal(clearedJson, File.ReadAllText(Settings.GetBackupPath(path)));
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void SuccessfulLoad_RefreshesBackupByDeletingOldAndCopyingCurrent()
    {
        var path = NewTempPath();
        var backup = Settings.GetBackupPath(path);
        try
        {
            new Settings { baudRate = 57600 }.SaveTo(path);
            File.WriteAllText(backup, "{\"baudRate\":1}", Utf8NoBom); // 过期备份

            var first = Settings.LoadFrom(path, out var error1);
            Assert.Null(error1);
            Assert.Equal(57600, first.baudRate);
            Assert.Equal(File.ReadAllText(path), File.ReadAllText(backup));
            Assert.Contains("57600", File.ReadAllText(backup));

            new Settings { baudRate = 460800 }.SaveTo(path);
            var second = Settings.LoadFrom(path, out var error2);
            Assert.Null(error2);
            Assert.Equal(460800, second.baudRate);
            Assert.Equal(File.ReadAllText(path), File.ReadAllText(backup));
            Assert.Contains("460800", File.ReadAllText(backup));
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void CorruptJsonWithBackup_KeepsBothFilesAndExposesError()
    {
        var path = NewTempPath();
        var backup = Settings.GetBackupPath(path);
        try
        {
            new Settings { baudRate = 230400, mqttServer = "keep.local" }.SaveTo(path);
            Settings.LoadFrom(path, out _);
            var goodBackup = File.ReadAllText(backup);
            Assert.Contains("keep.local", goodBackup);

            const string corrupt = "{ this is not valid json";
            File.WriteAllText(path, corrupt, Utf8NoBom);

            var loaded = Settings.LoadFrom(path, out var error);
            Assert.NotNull(error);
            Assert.Equal(error, Settings.LastLoadError);
            Assert.Contains(path, error!, StringComparison.Ordinal);
            Assert.Contains(backup, error!, StringComparison.Ordinal);
            Assert.Equal(corrupt, File.ReadAllText(path));
            Assert.Equal(goodBackup, File.ReadAllText(backup));
            Assert.Empty(loaded.quickSendList);

            // 兼容原 LoadFrom(string) 签名：同样暴露错误且不覆写损坏文件或备份。
            var compat = Settings.LoadFrom(path);
            Assert.NotNull(Settings.LastLoadError);
            Assert.Equal(115200, compat.baudRate);
            Assert.Equal(corrupt, File.ReadAllText(path));
            Assert.Equal(goodBackup, File.ReadAllText(backup));
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void CorruptJsonWithoutBackup_DoesNotCreateBackupOrOverwrite_ClearsErrorAfterRecovery()
    {
        var path = NewTempPath();
        var backup = Settings.GetBackupPath(path);
        try
        {
            const string corrupt = "not-json-at-all";
            File.WriteAllText(path, corrupt, Utf8NoBom);

            var loaded = Settings.LoadFrom(path, out var error);
            Assert.NotNull(error);
            Assert.Equal(error, Settings.LastLoadError);
            Assert.Contains(backup, error!, StringComparison.Ordinal);
            Assert.Equal(corrupt, File.ReadAllText(path));
            Assert.False(File.Exists(backup));
            Assert.Empty(loaded.quickSendList);

            new Settings { baudRate = 38400 }.SaveTo(path);
            var recovered = Settings.LoadFrom(path, out var okError);
            Assert.Null(okError);
            Assert.Null(Settings.LastLoadError);
            Assert.Equal(38400, recovered.baudRate);
            Assert.True(File.Exists(backup));
            Assert.Equal(File.ReadAllText(path), File.ReadAllText(backup));
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void FirstRunBackup_CanRecoverCorruptedSettings()
    {
        var path = NewTempPath();
        var backup = Settings.GetBackupPath(path);
        try
        {
            var first = Settings.LoadFrom(path, out _);
            Assert.Equal(6, first.quickSendList[0].Count);
            var firstRunBackup = File.ReadAllText(backup);

            File.WriteAllText(path, "{ broken", Utf8NoBom);
            Settings.LoadFrom(path, out var error);
            Assert.NotNull(error);
            Assert.Equal(firstRunBackup, File.ReadAllText(backup));

            File.Copy(backup, path, true);
            var restored = Settings.LoadFrom(path, out var restoreError);
            Assert.Null(restoreError);
            Assert.Null(Settings.LastLoadError);
            Assert.Equal(6, restored.quickSendList[0].Count);
            Assert.Equal("example string", restored.quickSendList[0][0].text);
            Assert.Equal(firstRunBackup, File.ReadAllText(backup));
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void TenQuickSendLists_ArePreservedAcrossLoadAndBackup()
    {
        var path = NewTempPath();
        try
        {
            var settings = new Settings();
            settings.EnsureQuickSendLists();
            settings.quickSendSelect = 7;
            settings.quickListName9 = "Ninth";
            for (var i = 0; i < 10; i++)
            {
                settings.quickSendList[i] = new List<ToSendData>
                {
                    new() { id = 1, text = $"list-{i}", commit = $"c-{i}" },
                };
            }
            settings.SaveTo(path);

            var loaded = Settings.LoadFrom(path, out var error);
            Assert.Null(error);
            Assert.Equal(7, loaded.quickSendSelect);
            Assert.Equal(10, loaded.quickSendList.Count);
            Assert.Equal("list-0", loaded.quickSendList[0][0].text);
            Assert.Equal("list-7", loaded.quickSend[0].text);
            Assert.Equal("list-9", loaded.quickSendList[9][0].text);
            Assert.Equal("Ninth", loaded.GetQuickListName(9));
            Assert.Equal(File.ReadAllText(path), File.ReadAllText(Settings.GetBackupPath(path)));
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void TryLoadFrom_ExposesNonBlockingErrorOutParameter()
    {
        var method = typeof(Settings).GetMethod("TryLoadFrom", new[] { typeof(string).MakeByRefType() });
        Assert.NotNull(method);
        Assert.Equal(typeof(Settings), method!.ReturnType);
        Assert.Equal(typeof(string), method.GetParameters()[0].ParameterType.GetElementType());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildLoadErrorNotice_IgnoresEmptyError(string? loadError)
    {
        Assert.Null(LlcomArcApp.BuildLoadErrorNotice(loadError));
    }

    [Fact]
    public void PublishLoadErrorIfAny_PushesBackupRecoveryNoticeToDeviceState()
    {
        var path = NewTempPath();
        var backup = Settings.GetBackupPath(path);
        var cleanPath = NewTempPath();
        try
        {
            File.WriteAllText(path, "{ broken", Utf8NoBom);
            Settings.LoadFrom(path, out var error);
            Assert.NotNull(error);
            Assert.Equal(error, Settings.LastLoadError);

            DeviceState.Shared.Clear();
            LlcomArcApp.PublishLoadErrorIfAny();

            var notice = Assert.Single(DeviceState.Shared.Entries);
            Assert.Contains("Settings load failed:", notice, StringComparison.Ordinal);
            Assert.Contains(path, notice, StringComparison.Ordinal);
            Assert.Contains(backup, notice, StringComparison.Ordinal);
            Assert.Contains("恢复配置", notice, StringComparison.Ordinal);
        }
        finally
        {
            // 恢复静态 LastLoadError 为空，避免影响同集合后续测试。
            new Settings().SaveTo(cleanPath);
            Settings.LoadFrom(cleanPath, out _);
            DeviceState.Shared.Clear();
            Cleanup(path);
            Cleanup(cleanPath);
        }
    }
}
