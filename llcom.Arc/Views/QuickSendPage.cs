using System.Reflection;
using System.Text;
using AwA.Arc;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Llcom.Arc.Models;
using Llcom.Arc.Services;
using Llcom.Arc.Tools;

namespace Llcom.Arc.Views;

public sealed class QuickSendPage : Component
{
    private int _listIndex;
    private bool _clearConfirmVisible;
    private string _clearConfirmText = "";
    private string _clearConfirmNotice = "";
    private ComboBox? _listCombo;
    private string[] _listNames = Array.Empty<string>();

    private static readonly MethodInfo ComponentInvalidate =
        typeof(Component).GetMethod("Invalidate", BindingFlags.Instance | BindingFlags.NonPublic)!;

    protected override void OnMount()
    {
        Settings.Changed += OnSettingsChanged;
    }

    protected override void OnUnmount()
    {
        Settings.Changed -= OnSettingsChanged;
        _listCombo = null;
    }

    protected override Node Build()
    {
        var setting = Global.setting;
        setting.EnsureQuickSendLists();
        // 旧 UI MainWindow.xaml.cs:1349 切换列表即持久化 quickSendSelect；此处启动时恢复，
        // 保证下拉框、列表名与 setting.quickSend 指向同一张表，避免错位编辑。
        _listIndex = Math.Clamp(setting.quickSendSelect, 0, 9);
        setting.quickSendSelect = _listIndex;

        _listNames = Enumerable.Range(0, 10).Select(i => setting.GetQuickListName(i)).ToArray();
        var list = new ComboBox
        {
            ItemsSource = _listNames,
            DefaultSelectedIndex = _listIndex,
            Style = "width:100%;",
        };
        _listCombo = list;
        list.SelectedIndexChanged = index =>
        {
            SelectList(index);
            Invalidate();
        };

        var listName = new TextBox { Text = setting.GetQuickListName(_listIndex), Watermark = ViewHelpers.L("ArcListName", "List name") };
        listName.TextChanged = value =>
        {
            setting.SetQuickListName(_listIndex, value);
            RefreshListNames();
        };

        var actions = ViewHelpers.Row();
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcAdd", "Add"), () =>
        {
            setting.quickSend.Add(new ToSendData
            {
                id = setting.quickSend.Count + 1,
                commit = string.Format(ViewHelpers.L("ArcQuickSendItem", "Item {0}"), setting.quickSend.Count + 1),
                text = "",
                hex = false,
            });
            setting.Save();
            Invalidate();
        }, ButtonVariant.Primary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("QuickSendRemoveLast", "Remove last one"), DeleteLast, ButtonVariant.Ghost));
        actions.Children!.Add(ViewHelpers.IconOnlyButton(ViewHelpers.L("QuickSendImport", "Import"), ArcIcons.Download, () => _ = ImportJsonAsync(), ButtonVariant.Secondary));
        actions.Children!.Add(ViewHelpers.IconOnlyButton(ViewHelpers.L("QuickSendExport", "Export"), ArcIcons.Upload, () => _ = ExportJsonAsync(), ButtonVariant.Secondary));
        actions.Children!.Add(ViewHelpers.IconOnlyButton(ViewHelpers.L("QuickSendImportSSCOM", "Import SSCOM"), ArcIcons.File, () => _ = ImportSscomAsync(), ButtonVariant.Secondary));
        actions.Children!.Add(ViewHelpers.ActionButton(ViewHelpers.L("ArcClear", "Clear"), () =>
        {
            _clearConfirmVisible = true;
            _clearConfirmText = "";
            _clearConfirmNotice = "";
            Invalidate();
        }, ButtonVariant.Danger));
        actions.Style = "flex-wrap:wrap;";

        var items = ViewHelpers.Column(10);
        var quickSend = setting.quickSend.ToArray();
        for (var i = 0; i < quickSend.Length; i++)
            items.Children!.Add(BuildItem(quickSend[i], i, quickSend.Length));
        if (quickSend.Length == 0)
            items.Children!.Add(ViewHelpers.Text(ViewHelpers.L("ArcNoQuickSendItems", "No quick-send items. Add one to get started.")));

        var card = new Card { Children = new NodeList(), Elevated = true };
        card.Children!.Add(ViewHelpers.Header(
            ViewHelpers.L("ArcQuickSend", "Quick Send"),
            ViewHelpers.L("ArcQuickSendDesc", "Reusable payload buttons and list profiles"),
            ArcIcons.Zap));

        var profile = ViewHelpers.Column(8);
        profile.Children!.Add(new Span(ViewHelpers.L("ArcItems", "List"))
        {
            Style = "font-size:12px; color:var(--arc-text-secondary);",
        });
        profile.Children!.Add(list);
        profile.Children!.Add(new Span(ViewHelpers.L("ArcListName", "List name"))
        {
            Style = "font-size:11px; color:var(--arc-text-secondary);",
        });
        profile.Children!.Add(listName);
        profile.Children!.Add(actions);
        if (_clearConfirmVisible)
        {
            var confirm = ViewHelpers.Row(8);
            confirm.Style = "flex-wrap:wrap; align-items:center;";
            confirm.Children!.Add(new Span(ViewHelpers.L("DeleteConfirmationMsg", "Type YES to confirm"))
            {
                Style = "font-size:12px; color:var(--arc-warning);",
            });
            var yes = new TextBox { Text = _clearConfirmText, Watermark = "YES", Style = "width:80px;" };
            yes.TextChanged = value => _clearConfirmText = value;
            confirm.Children!.Add(yes);
            confirm.Children!.Add(ViewHelpers.ActionButton(
                ViewHelpers.L("InputDialogConfirm", "OK"),
                ConfirmClear,
                ButtonVariant.Danger));
            confirm.Children!.Add(ViewHelpers.ActionButton(
                ViewHelpers.L("InputDialogCancel", "Cancel"),
                CancelClear,
                ButtonVariant.Ghost));
            profile.Children!.Add(confirm);
            if (!string.IsNullOrEmpty(_clearConfirmNotice))
            {
                profile.Children!.Add(new Span(_clearConfirmNotice)
                {
                    Style = "font-size:11px; color:var(--arc-danger);",
                });
            }
        }
        card.Children!.Add(profile);
        card.Children!.Add(items);
        return card;
    }

    private Node BuildItem(ToSendData item, int index, int count)
    {
        var name = new TextBox { Text = item.commit, Watermark = ViewHelpers.L("ArcName", "Button name") };
        name.TextChanged = value =>
        {
            item.commit = value;
            Global.setting.Save();
        };

        var text = new TextBox { Text = item.text, Watermark = ViewHelpers.L("ArcPayload", "Payload") };
        text.TextChanged = value =>
        {
            item.text = value;
            Global.setting.Save();
        };

        var recvScript = BuildRecvScriptCombo(item);

        // 旧 UI MainWindow.xaml:417-440 的 recvScriptPara 图标为 Collapsed，接收脚本不消费该参数。
        // 按“禁止假功能”原则不渲染可编辑参数框；仅保留 ToSendData.recvScriptPara 字段以兼容配置/导入导出。

        var hex = new CheckBox { DefaultIsChecked = item.hex };
        hex.IsCheckedChanged = value =>
        {
            item.hex = value ?? false;
            Global.setting.Save();
        };
        // 标签放进 CheckBox.Children（AwAUI 渲染为 label part），点 "Hex" 文字与点小方块等价；
        // 标签留在外面时只有小方块可点，点文字不会切换开关。
        hex.Children = new NodeList { new Span(ViewHelpers.L("ArcHexSend", "Hex")) { Style = "font-size:12px;" } };

        var send = ViewHelpers.IconButton(
            ViewHelpers.L("ArcSendAction", "Send"),
            ArcIcons.Send,
            () => SendItem(item),
            ButtonVariant.Secondary);
        var up = ViewHelpers.IconButton(ViewHelpers.L("ArcMoveUp", "Move up"), ArcIcons.ArrowUp, () => Move(index, -1), ButtonVariant.Ghost);
        var down = ViewHelpers.IconButton(ViewHelpers.L("ArcMoveDown", "Move down"), ArcIcons.ArrowDown, () => Move(index, 1), ButtonVariant.Ghost);
        var delete = ViewHelpers.IconButton(ViewHelpers.L("ArcDelete", "Delete"), ArcIcons.Trash2, () => Delete(index), ButtonVariant.Danger);

        var header = ViewHelpers.Row(6);
        header.Children!.Add(send);
        header.Children!.Add(up);
        header.Children!.Add(down);
        header.Children!.Add(delete);
        header.Children!.Add(hex);
        header.Style = "flex-wrap:wrap;";

        var wrapper = ViewHelpers.Column(4);
        wrapper.Children!.Add(header);
        wrapper.Children!.Add(new Span(ViewHelpers.L("ArcName", "Button name"))
        {
            Style = "font-size:11px; color:var(--arc-text-secondary);",
        });
        wrapper.Children!.Add(name);
        wrapper.Children!.Add(text);
        wrapper.Children!.Add(recvScript);
        return wrapper;
    }

    private async Task ImportJsonAsync()
    {
        try
        {
            var file = await Platform.Files.OpenFileAsync(CreateJsonOptions(false));
            if (file == null) return;
            var json = await ReadTextAsync(file);
            var imported = QuickSendStore.ImportJson(json);
            Global.setting.quickSend.AddRange(imported);
            Global.setting.Save();
            Invalidate();
        }
        catch (Exception ex)
        {
            DeviceState.Shared.Add(ViewHelpers.StatusText($"Quick send import failed: {ex.Message}"));
        }
    }

    private async Task ExportJsonAsync()
    {
        try
        {
            var file = await Platform.Files.SaveFileAsync(CreateJsonOptions(true));
            if (file == null) return;
            await WriteTextAsync(file, QuickSendStore.ExportJson(Global.setting.quickSend));
            DeviceState.Shared.Add(ViewHelpers.L("QuickSendSaveFileDone", "Quick send data exported"));
        }
        catch (Exception ex)
        {
            DeviceState.Shared.Add(ViewHelpers.StatusText($"Quick send export failed: {ex.Message}"));
        }
    }

    private async Task ImportSscomAsync()
    {
        try
        {
            var type = new FilePickerFileType(ViewHelpers.L("QuickSendSSCOMFile", "SSCOM config")) { Patterns = { "*.ini" } };
            var options = new FilePickerOptions { Title = ViewHelpers.L("QuickSendImportSSCOM", "Import SSCOM") };
            options.FileTypes.Add(type);
            var file = await Platform.Files.OpenFileAsync(options);
            if (file == null) return;
            var imported = QuickSendStore.ImportSscom(file.Path);
            Global.setting.quickSend.AddRange(imported);
            Global.setting.Save();
            Invalidate();
        }
        catch (Exception ex)
        {
            DeviceState.Shared.Add(ViewHelpers.StatusText($"SSCOM import failed: {ex.Message}"));
        }
    }

    private FilePickerOptions CreateJsonOptions(bool save)
    {
        // 旧 UI MainWindow.xaml.cs:1357,1388 过滤 *.lclst；JSON 结构兼容，导入同时接受两种后缀。
        var type = new FilePickerFileType(ViewHelpers.L("QuickSendLLCOMFile", "LLCOM quick send"));
        if (save)
            type.Patterns.Add("*.json");
        else
        {
            type.Patterns.Add("*.json");
            type.Patterns.Add("*.lclst");
        }
        var options = new FilePickerOptions
        {
            Title = save ? ViewHelpers.L("QuickSendExport", "Export") : ViewHelpers.L("QuickSendImport", "Import"),
            // 旧 UI MainWindow.xaml.cs:1387 用当前列表名作为导出默认文件名。
            SuggestedFileName = save ? BuildExportFileName() : "quicksend.json",
            DefaultExtension = ".json",
        };
        options.FileTypes.Add(type);
        return options;
    }

    private string BuildExportFileName()
    {
        var name = Global.setting.GetQuickListName(_listIndex) ?? "";
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            var bad = c is '<' or '>' or '/' or '\\' or '|' or ':' or '"' or '?' or '*'
                || invalid.Contains(c);
            builder.Append(bad ? '-' : c);
        }
        var cleaned = builder.ToString().Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "quicksend.json" : cleaned;
    }

    private static async Task<string> ReadTextAsync(StorageFile file)
    {
        using var stream = await file.OpenReadAsync();
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    private static async Task WriteTextAsync(StorageFile file, string text)
    {
        using var stream = await file.OpenWriteAsync();
        using var writer = new StreamWriter(stream);
        await writer.WriteAsync(text);
    }

    private static void SendItem(ToSendData item)
    {
        byte[] raw;
        byte[] data;
        try
        {
            // HEX 发送入口容错清洗，对齐旧 UI Hex2Byte（过滤非 HEX、丢弃奇数尾位、不抛异常）。
            raw = item.hex ? HexSendInput.Parse(item.text) : Global.GetEncoding().GetBytes(item.text);
            data = SendConvertService.Convert(raw);
        }
        catch (Exception ex)
        {
            DeviceState.Shared.Add(ViewHelpers.StatusText($"Quick send error: {ex.Message}"));
            return;
        }

        void Transmit()
        {
            try
            {
                using (QuickSendReceiveScriptService.SuppressSendRestore())
                {
                    QuickSendReceiveScriptService.ArmQuickSend(item);
                    Global.uart.SendData(data, raw);
                }
                DeviceState.Shared.Add(string.Format(
                    ViewHelpers.L("ArcStatusQuickSendSent", "Quick send {0}: {1} bytes"),
                    item.commit, data.Length));
            }
            catch (Exception ex)
            {
                QuickSendReceiveScriptService.Restore();
                DeviceState.Shared.Add(ViewHelpers.StatusText($"Quick send error: {ex.Message}"));
            }
        }

        _ = SerialConnectionService.Shared.SendWithAutoOpenAsync(Transmit);
    }

    private void Move(int index, int delta)
    {
        var list = Global.setting.quickSend;
        var target = index + delta;
        if (target < 0 || target >= list.Count) return;
        (list[index], list[target]) = (list[target], list[index]);
        Global.setting.Save();
        Invalidate();
    }

    private void Delete(int index)
    {
        var list = Global.setting.quickSend;
        if (index < 0 || index >= list.Count) return;
        list.RemoveAt(index);
        for (var i = 0; i < list.Count; i++)
            list[i].id = i + 1;
        Global.setting.Save();
        Invalidate();
    }

    private void DeleteLast()
    {
        var list = Global.setting.quickSend;
        if (list.Count == 0) return;
        list.RemoveAt(list.Count - 1);
        Global.setting.Save();
        Invalidate();
    }

    private void SelectList(int index)
    {
        var setting = Global.setting;
        setting.EnsureQuickSendLists();
        _listIndex = Math.Clamp(index, 0, 9);
        setting.quickSendSelect = _listIndex;
        setting.Save();
        CancelClearState();
    }

    /// <summary>
    /// 仅重建下拉组件的 ItemsSource，不整页 Invalidate，避免输入列表名时 TextBox 失焦。
    /// 名称快照相同则直接返回，配合 Settings.Save 的重入保护杜绝循环刷新。
    /// </summary>
    private void RefreshListNames()
    {
        var names = Enumerable.Range(0, 10).Select(i => Global.setting.GetQuickListName(i)).ToArray();
        if (_listNames.SequenceEqual(names)) return;
        _listNames = names;
        var combo = _listCombo;
        if (combo is null) return;
        combo.ItemsSource = names;
        ComponentInvalidate.Invoke(combo, null);
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        var dispatcher = Root?.Platform.Backend?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) RefreshListNames();
        else dispatcher.Post(RefreshListNames);
    }

    private void ConfirmClear()
    {
        // 对齐旧 UI MainWindow.xaml.cs:1425-1434：只有输入 "YES" 才清空当前列表。
        if (!string.Equals(_clearConfirmText.Trim(), "YES", StringComparison.Ordinal))
        {
            _clearConfirmNotice = ViewHelpers.L("DeleteConfirmationMsg", "Type YES to confirm");
            Invalidate();
            return;
        }
        Global.setting.quickSend.Clear();
        Global.setting.Save();
        CancelClear();
    }

    private void CancelClear()
    {
        CancelClearState();
        Invalidate();
    }

    private void CancelClearState()
    {
        _clearConfirmVisible = false;
        _clearConfirmText = "";
        _clearConfirmNotice = "";
    }

    private static ComboBox BuildRecvScriptCombo(ToSendData item)
    {
        // 旧 UI MainWindow.xaml:389-416 / MainWindow.xaml.cs:1497-1545：
        // 左键从 user_script_recv_convert 中的 *.lua 选择，右键清除；此处合并为带清空项的下拉。
        var candidates = RecvScriptCandidates(item.recvScriptPath);
        var selected = Math.Max(0, Array.IndexOf(candidates, item.recvScriptPath ?? ""));
        var combo = new ComboBox
        {
            ItemsSource = candidates,
            DefaultSelectedIndex = selected,
            ItemText = value =>
            {
                var text = value?.ToString() ?? "";
                return text.Length == 0 ? ViewHelpers.L("ArcClear", "Clear") : text;
            },
            Style = "width:100%;",
        };
        combo.SelectedIndexChanged = index =>
        {
            if (index < 0 || index >= candidates.Length) return;
            item.recvScriptPath = candidates[index] ?? "";
            Global.setting.Save();
        };
        return combo;
    }

    private static string[] RecvScriptCandidates(string? current)
    {
        var scripts = ScriptCatalog.ReceiveScripts();
        var normalized = (current ?? "").Trim();
        if (normalized.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[..^4];
        if (normalized.Length > 0 && !scripts.Contains(normalized, StringComparer.Ordinal))
            scripts = scripts.Append(normalized).ToArray();
        return new[] { "" }.Concat(scripts).ToArray();
    }
}
