using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Svg;
using AwAUI.UI;
using Llcom.Arc.Services;
using UiOrientation = AwAUI.Controls.Primitives.Orientation;

namespace Llcom.Arc.Views;

internal static class ViewHelpers
{
    public static CardTitle Title(string text)
    {
        var title = new CardTitle { Children = new NodeList() };
        title.Children!.Add(text);
        return title;
    }

    public static CardDescription Description(string text)
    {
        var description = new CardDescription { Children = new NodeList() };
        description.Children!.Add(text);
        return description;
    }

    public static CardHeader Header(string title, string? description = null, SvgDocument? icon = null)
    {
        var header = new CardHeader { Children = new NodeList() };
        if (icon != null)
            header.Children!.Add(new AwAUI.UI.Icon(icon) { Size = "18px", Label = title });
        header.Children!.Add(Title(title));
        if (!string.IsNullOrEmpty(description))
            header.Children!.Add(Description(description));
        return header;
    }

    public static Card Section(string title, string description, Node content, SvgDocument? icon = null)
    {
        var card = new Card { Children = new NodeList(), Elevated = true };
        card.Children!.Add(Header(title, description, icon));

        var body = new CardContent { Children = new NodeList() };
        body.Children!.Add(content);
        card.Children!.Add(body);
        return card;
    }

    public static AwA.Arc.Button ActionButton(
        string text,
        Action onClick,
        ButtonVariant variant = ButtonVariant.Secondary,
        ControlSize size = ControlSize.Small)
    {
        var button = new AwA.Arc.Button
        {
            Children = new NodeList(),
            Variant = variant,
            Size = size,
            OnClick = _ => onClick(),
        };
        button.Children!.Add(new Span(text));
        return button;
    }

    public static AwA.Arc.Button IconButton(
        string text,
        AwAUI.Svg.SvgDocument icon,
        Action onClick,
        ButtonVariant variant = ButtonVariant.Ghost,
        ControlSize size = ControlSize.Small)
    {
        var button = new AwA.Arc.Button
        {
            Children = new NodeList(),
            Variant = variant,
            Size = size,
            OnClick = _ => onClick(),
        };
        button.Children!.Add(new AwAUI.UI.Icon(icon)
        {
            Size = "18px",
            Label = text,
        });
        button.Children!.Add(new Span(text));
        return button;
    }

    public static AwA.Arc.Button IconOnlyButton(
        string label,
        AwAUI.Svg.SvgDocument icon,
        Action onClick,
        ButtonVariant variant = ButtonVariant.Ghost,
        ControlSize size = ControlSize.Small)
    {
        var button = new AwA.Arc.Button
        {
            Children = new NodeList(),
            Variant = variant,
            Size = size,
            OnClick = _ => onClick(),
        };
        button.Children!.Add(new AwAUI.UI.Icon(icon)
        {
            Size = "16px",
            Label = label,
        });
        return button;
    }

    public static Span Text(string text) => new(text);

    public static Badge Badge(string text, BadgeVariant variant = BadgeVariant.Secondary)
    {
        var badge = new Badge { Children = new NodeList(), Variant = variant };
        badge.Children!.Add(new Span(text));
        return badge;
    }

    public static string L(string key, string fallback) => LanguageService.Instance.T(key, fallback);

    /// <summary>
    /// 将 Services/UI 产出的英文状态串映射为当前语言文案；动态参数保留原文细节，
    /// 未识别的字符串（如含技术细节的错误信息）原样返回，避免丢失诊断信息。
    /// </summary>
    public static string StatusText(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return status ?? "";
        var exact = status switch
        {
            "Stopped" => L("ArcStatusStopped", "Stopped"),
            "Connecting..." => L("ArcStatusConnecting", "Connecting..."),
            "Disconnecting..." => L("ArcStatusDisconnecting", "Disconnecting..."),
            "Connected" => L("ArcStatusConnected", "Connected"),
            "Disconnected" => L("ArcStatusDisconnected", "Disconnected"),
            "Reconnecting..." => L("ArcStatusReconnecting", "Reconnecting..."),
            "Listening..." => L("ArcStatusListening", "Listening..."),
            "Subscribed" => L("ArcStatusSubscribed", "Subscribed"),
            "Subscribing..." => L("ArcStatusSubscribing", "Subscribing..."),
            "Unsubscribing..." => L("ArcStatusUnsubscribing", "Unsubscribing..."),
            "Publishing..." => L("ArcStatusPublishing", "Publishing..."),
            "No subscriptions" => L("ArcNoSubscriptions", "No subscriptions"),
            "Ready" => L("ArcReady", "Ready"),
            "Invalid listen IP" => L("ArcStatusInvalidListenIp", "Invalid listen IP"),
            "Network channel is not running" => L("ArcStatusChannelNotRunning", "Network channel is not running"),
            "UDP has no remote target yet" => L("ArcStatusUdpNoRemote", "UDP has no remote target yet"),
            "USB connected" => L("ArcStatusUsbConnected", "USB connected"),
            "USB disconnected" => L("ArcStatusUsbDisconnected", "USB disconnected"),
            "Connected (requesting port...)" => L("ArcStatusRequestingPort", "Connected (requesting port...)"),
            "No subscribe topic" => L("ArcStatusNoSubscribeTopic", "No subscribe topic"),
            "No publish topic" => L("ArcStatusNoPublishTopic", "No publish topic"),
            "Command sent" => L("ArcStatusCommandSent", "Command sent"),
            "Refreshed" => L("ArcStatusRefreshed", "Refreshed"),
            "USB connect error: endpoint does not belong to selected device" =>
                L("ArcStatusUsbEndpointMismatch", "USB connect error: endpoint does not belong to selected device"),
            "Copied" => L("ArcStatusCopied", "Copied"),
            _ => null,
        };
        if (exact is not null) return exact;

        // 前缀模板按最长匹配优先，保留动态参数/错误详情。
        var templates = new (string Prefix, string Key, string Fallback)[]
        {
            ("Connected to ", "ArcStatusConnectedToTarget", "Connected to {0}"),
            ("Connected: ", "ArcStatusConnectedTo", "Connected: {0}"),
            ("Listening on ", "ArcStatusListeningOn", "Listening on {0}"),
            ("Subscribed: ", "ArcStatusSubscribedTo", "Subscribed: {0}"),
            ("USB send error: ", "ArcStatusUsbSendError", "USB send error: {0}"),
            ("USB connect error: ", "ArcStatusUsbConnectError", "USB connect error: {0}"),
            ("USB unavailable: ", "ArcStatusUsbUnavailable", "USB unavailable: {0}"),
            ("USB error: ", "ArcStatusUsbError", "USB error: {0}"),
            ("Save file dialog unavailable: ", "ArcStatusSaveDialogUnavailable", "Save file dialog unavailable: {0}"),
            ("Saved traffic: ", "ArcStatusSavedTraffic", "Saved traffic: {0}"),
            ("Save traffic failed: ", "ArcStatusSaveTrafficFailed", "Save traffic failed: {0}"),
            ("Quick send import failed: ", "ArcStatusQuickSendImportFailed", "Quick send import failed: {0}"),
            ("Quick send export failed: ", "ArcStatusQuickSendExportFailed", "Quick send export failed: {0}"),
            ("SSCOM import failed: ", "ArcStatusSscomImportFailed", "SSCOM import failed: {0}"),
            ("Quick send error: ", "ArcStatusQuickSendError", "Quick send error: {0}"),
            ("Open script folder failed: ", "ArcStatusOpenScriptFolderFailed", "Open script folder failed: {0}"),
            ("Save script failed: ", "ArcStatusSaveScriptFailed", "Save script failed: {0}"),
            ("Saved script: ", "ArcStatusSavedScript", "Saved script: {0}"),
            ("Open log folder failed: ", "ArcStatusOpenLogFolderFailed", "Open log folder failed: {0}"),
            ("Copy failed: ", "ArcStatusCopyFailed", "Copy failed: {0}"),
            ("Open URL failed: ", "ArcStatusOpenUrlFailed", "Open URL failed: {0}"),
            ("Certificate selection failed: ", "ArcStatusCertificateSelectionFailed", "Certificate selection failed: {0}"),
            ("Error: ", "ArcStatusError", "Error: {0}"),
            ("Loaded: ", "ArcStatusLoaded", "Loaded: {0}"),
            ("Started: ", "ArcStatusStarted", "Started: {0}"),
            ("Saved: ", "ArcStatusSaved", "Saved: {0}"),
            ("Reloaded: ", "ArcStatusReloaded", "Reloaded: {0}"),
            ("Created: ", "ArcStatusCreated", "Created: {0}"),
        };
        foreach (var (prefix, key, fallback) in templates)
        {
            if (status.StartsWith(prefix, StringComparison.Ordinal))
                return string.Format(L(key, fallback), status[prefix.Length..]);
        }
        return status;
    }

    public static void AddText(StackPanel stack, string text) => stack.Children!.Add(Text(text));

    public static void AddLabeled(StackPanel stack, string label, Node control)
    {
        stack.Children!.Add(new Span(label)
        {
            Style = "font-size:12px; color:var(--arc-text-secondary);",
        });
        stack.Children!.Add(control);
    }

    public static StackPanel Column(int spacing = 8) => new()
    {
        Children = new NodeList(),
        Orientation = UiOrientation.Vertical,
        Spacing = spacing,
    };

    public static StackPanel Row(int spacing = 8) => new()
    {
        Children = new NodeList(),
        Orientation = UiOrientation.Horizontal,
        Spacing = spacing,
    };
}
