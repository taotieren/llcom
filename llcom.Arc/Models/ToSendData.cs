using System.ComponentModel;

namespace Llcom.Arc.Models;

/// <summary>
/// 快捷发送项，字段与当前主项目 llcom/Model/ToSendData.cs 保持一致。
/// </summary>
public sealed class ToSendData : INotifyPropertyChanged
{
    private int _id;
    private string _text = "";
    private bool _hex;
    private string _commit = "";
    private string _recvScriptPath = "";
    private string _recvScriptPara = "";

    public static event EventHandler? DataChanged;

    public int id
    {
        get => _id;
        set => _id = value;
    }

    public string text
    {
        get => _text;
        set
        {
            _text = value;
            OnChanged(nameof(text));
        }
    }

    public bool hex
    {
        get => _hex;
        set
        {
            _hex = value;
            OnChanged(nameof(hex));
        }
    }

    public string commit
    {
        get => _commit;
        set
        {
            _commit = value;
            OnChanged(nameof(commit));
        }
    }

    public string recvScriptPath
    {
        get => _recvScriptPath;
        set
        {
            _recvScriptPath = value;
            OnChanged(nameof(recvScriptPath));
        }
    }

    public string recvScriptPara
    {
        get => _recvScriptPara;
        set
        {
            _recvScriptPara = value;
            OnChanged(nameof(recvScriptPara));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        DataChanged?.Invoke(this, EventArgs.Empty);
    }
}
