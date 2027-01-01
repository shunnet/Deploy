namespace Snet.Deploy;

/// <summary>为 Snet 属性面板指定口令、实时文本及多行编辑器。</summary>
public partial class ServerEditor : System.Windows.Controls.UserControl
{
    /// <summary>使用属性工厂，避免手写输入控件或回填密码。</summary>
    public ServerEditor()
    {
        InitializeComponent();
        PropertyLocalizer.Attach(ConnectionPanel);
        ConnectionPanel.ConfigureEditors(editors =>
        {
            editors.AutoUpdateText = true;
            editors.Password(nameof(ConnectionSettings.Secret));
            editors.Password(nameof(ConnectionSettings.Passphrase));
            editors.Password(nameof(ConnectionSettings.SudoPassword));
        });
    }
}
