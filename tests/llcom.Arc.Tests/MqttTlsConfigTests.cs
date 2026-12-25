using System.Collections;
using System.Reflection;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.UI;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;
using Llcom.Arc.Views;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Llcom.Arc.Tests;

/// <summary>
/// 验证 MQTT 页面的 WebSocket Path、TLS 指定证书以及证书路径/密码输入能真实写回并保存 setting。
/// </summary>
public class MqttTlsConfigTests
{
    private const string WsPath = "/arc/mqtt";
    private const string CaPath = "/tmp/llcom-arc-ca.crt";
    private const string ClientPath = "/tmp/llcom-arc-client.pfx";
    private const string ClientPassword = "arc-client-secret";

    [Fact]
    public void MqttPage_ExposesWebSocketPathAndTlsCertificateFields()
    {
        var setting = Global.setting;
        var original = Snapshot(setting);
        try
        {
            EnableAllFields(setting);
            var nodes = CollectNodes(BuildPage());

            var boxes = nodes.OfType<TextBox>().ToList();
            Assert.Contains(boxes, b => b.Text == WsPath);
            Assert.Contains(boxes, b => b.Text == CaPath);
            Assert.Contains(boxes, b => b.Text == ClientPath);
            Assert.Contains(boxes, b => b.Text == ClientPassword);

            var texts = CollectTexts(nodes);
            Assert.Contains(Loc("ArcWsPath", "WebSocket path"), texts);
            Assert.Contains(Loc("ArcTlsCert", "Specify certificate"), texts);
            Assert.Contains(Loc("ArcTlsCaPath", "CA certificate path (.crt)"), texts);
            Assert.Contains(Loc("ArcTlsClientPath", "Client certificate path (.pfx)"), texts);
            Assert.Contains(Loc("ArcTlsClientPassword", "Client certificate password"), texts);
            Assert.Equal(2, texts.Count(t => t == Loc("ArcBrowse", "Browse")));
            // WebSocket / Clean session / TLS / Specify certificate / Publish HEX 共 5 个开关
            Assert.Equal(5, nodes.OfType<CheckBox>().Count());
        }
        finally
        {
            Restore(setting, original);
        }
    }

    [Fact]
    public void MqttPage_EditingWebSocketAndCertificateFields_UpdatesAndSavesSettings()
    {
        var setting = Global.setting;
        var original = Snapshot(setting);
        try
        {
            EnableAllFields(setting);
            var boxes = CollectNodes(BuildPage()).OfType<TextBox>().ToList();

            var newWsPath = "/arc/ws-edited";
            var newCaPath = "/tmp/llcom-arc-ca-edited.crt";
            var newClientPath = "/tmp/llcom-arc-client-edited.pfx";
            var newClientPassword = "arc-edited-password";

            SetText(FindBox(boxes, WsPath), newWsPath);
            SetText(FindBox(boxes, CaPath), newCaPath);
            SetText(FindBox(boxes, ClientPath), newClientPath);
            SetText(FindBox(boxes, ClientPassword), newClientPassword);

            Assert.Equal(newWsPath, setting.mqttWsPath);
            Assert.Equal(newCaPath, setting.mqttTLSCertCaPath);
            Assert.Equal(newClientPath, setting.mqttTLSCertClientPath);
            Assert.Equal(newClientPassword, setting.mqttTLSCertClientPassword);

            var saved = LoadSavedSettings();
            Assert.Equal(newWsPath, saved["mqttWsPath"]?.Value<string>());
            Assert.Equal(newCaPath, saved["mqttTLSCertCaPath"]?.Value<string>());
            Assert.Equal(newClientPath, saved["mqttTLSCertClientPath"]?.Value<string>());
            Assert.Equal(newClientPassword, saved["mqttTLSCertClientPassword"]?.Value<string>());
        }
        finally
        {
            Restore(setting, original);
        }
    }

    [Fact]
    public void MqttPage_TogglingTlsAndWebSocketOptions_UpdatesAndSavesSettings()
    {
        var setting = Global.setting;
        var original = Snapshot(setting);
        try
        {
            setting.mqttWs = false;
            setting.mqttTLS = false;
            setting.mqttTLSCert = false;
            var nodes = CollectNodes(BuildPage());
            var checkRows = nodes.OfType<StackPanel>()
                .Where(row => row.Children!.OfType<CheckBox>().Any() && row.Children!.OfType<Span>().Any())
                .ToList();

            ToggleLabeled(checkRows, Loc("ArcWebSocket", "WebSocket"), true);
            ToggleLabeled(checkRows, Loc("ArcTls", "TLS"), true);
            Assert.True(setting.mqttWs);
            Assert.True(setting.mqttTLS);

            var saved = LoadSavedSettings();
            Assert.True(saved["mqttWs"]?.Value<bool>());
            Assert.True(saved["mqttTLS"]?.Value<bool>());

            var enabledNodes = CollectNodes(BuildPage());
            var enabledCheckRows = enabledNodes.OfType<StackPanel>()
                .Where(row => row.Children!.OfType<CheckBox>().Any() && row.Children!.OfType<Span>().Any())
                .ToList();
            ToggleLabeled(enabledCheckRows, Loc("ArcTlsCert", "Specify certificate"), true);
            Assert.True(setting.mqttTLSCert);
            Assert.True(LoadSavedSettings()["mqttTLSCert"]?.Value<bool>());
        }
        finally
        {
            Restore(setting, original);
        }
    }

    [Fact]
    public void MqttPage_TogglingHexCheckBox_UpdatesAndSavesSettings()
    {
        var setting = Global.setting;
        var original = Snapshot(setting);
        try
        {
            setting.mqttHex = false;
            var checkRows = CollectNodes(BuildPage()).OfType<StackPanel>()
                .Where(row => row.Children!.OfType<CheckBox>().Any() && row.Children!.OfType<Span>().Any())
                .ToList();

            ToggleLabeled(checkRows, Loc("ArcHex", "HEX"), true);
            Assert.True(setting.mqttHex);
            Assert.True(LoadSavedSettings()["mqttHex"]?.Value<bool>());

            ToggleLabeled(checkRows, Loc("ArcHex", "HEX"), false);
            Assert.False(setting.mqttHex);
            Assert.False(LoadSavedSettings()["mqttHex"]?.Value<bool>());
        }
        finally
        {
            Restore(setting, original);
        }
    }

    private static (bool MqttWs, string MqttWsPath, bool MqttTLS, bool MqttTLSCert,
        string MqttTLSCertCaPath, string MqttTLSCertClientPath, string MqttTLSCertClientPassword,
        bool MqttHex) Snapshot(
        Llcom.Arc.Models.Settings setting) =>
        (setting.mqttWs, setting.mqttWsPath, setting.mqttTLS, setting.mqttTLSCert,
            setting.mqttTLSCertCaPath, setting.mqttTLSCertClientPath, setting.mqttTLSCertClientPassword,
            setting.mqttHex);

    private static void Restore(Llcom.Arc.Models.Settings setting, (
        bool MqttWs, string MqttWsPath, bool MqttTLS, bool MqttTLSCert,
        string MqttTLSCertCaPath, string MqttTLSCertClientPath, string MqttTLSCertClientPassword,
        bool MqttHex) original)
    {
        setting.mqttWs = original.MqttWs;
        setting.mqttWsPath = original.MqttWsPath;
        setting.mqttTLS = original.MqttTLS;
        setting.mqttTLSCert = original.MqttTLSCert;
        setting.mqttTLSCertCaPath = original.MqttTLSCertCaPath;
        setting.mqttTLSCertClientPath = original.MqttTLSCertClientPath;
        setting.mqttTLSCertClientPassword = original.MqttTLSCertClientPassword;
        setting.mqttHex = original.MqttHex;
        setting.Save();
    }

    private static void EnableAllFields(Llcom.Arc.Models.Settings setting)
    {
        setting.mqttWs = true;
        setting.mqttWsPath = WsPath;
        setting.mqttTLS = true;
        setting.mqttTLSCert = true;
        setting.mqttTLSCertCaPath = CaPath;
        setting.mqttTLSCertClientPath = ClientPath;
        setting.mqttTLSCertClientPassword = ClientPassword;
    }

    private static JObject LoadSavedSettings()
    {
        var path = Path.Combine(Global.ProfilePath, "settings.json");
        Assert.True(File.Exists(path), $"Settings file missing: {path}");
        return JObject.Parse(File.ReadAllText(path));
    }

    private static object BuildPage()
    {
        var page = new MqttPage();
        var build = typeof(Component).GetMethod(
            "Build", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(build);
        return build!.Invoke(page, null)!;
    }

    private static List<object> CollectNodes(object node)
    {
        var collected = new List<object>();
        CollectNodes(node, collected);
        return collected;
    }

    private static void CollectNodes(object node, List<object> collected)
    {
        collected.Add(node);
        var children = node.GetType().GetProperty("Children")?.GetValue(node);
        if (children is not IEnumerable enumerable) return;
        foreach (var child in enumerable)
            if (child is not null) CollectNodes(child, collected);
    }

    private static List<string> CollectTexts(List<object> nodes)
    {
        var texts = new List<string>();
        foreach (var node in nodes)
        {
            foreach (var prop in node.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (prop.PropertyType == typeof(string) && prop.GetValue(node) is string value)
                    texts.Add(value);
            }
        }
        return texts;
    }

    private static TextBox FindBox(List<TextBox> boxes, string text)
    {
        var box = boxes.FirstOrDefault(b => b.Text == text);
        Assert.True(box is not null, $"TextBox '{text}' not found");
        return box!;
    }

    private static void SetText(TextBox box, string text)
    {
        var handler = typeof(TextBox).GetProperty("TextChanged")?.GetValue(box) as Delegate;
        Assert.NotNull(handler);
        handler!.DynamicInvoke(text);
    }

    private static string Loc(string key, string fallback) =>
        LanguageService.Instance.T(key, fallback);

    private static void ToggleLabeled(List<StackPanel> checkRows, string label, bool value)
    {
        var row = Assert.Single(checkRows, r =>
            CollectTexts(CollectNodes(r)).Any(t => t == label));
        var check = Assert.Single(row.Children!.OfType<CheckBox>());
        var handler = typeof(CheckBox).GetProperty("IsCheckedChanged")?.GetValue(check) as Delegate;
        Assert.NotNull(handler);
        handler!.DynamicInvoke(value);
    }
}
