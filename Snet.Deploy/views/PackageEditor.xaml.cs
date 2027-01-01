namespace Snet.Deploy;

/// <summary>为 Snet 属性面板指定实时文本编辑器。</summary>
public partial class PackageEditor : System.Windows.Controls.UserControl
{
    /// <summary>实时同步发布配置与服务预览。</summary>
    public PackageEditor()
    {
        InitializeComponent();
        PropertyLocalizer.Attach(ConnectionPanel);
        PropertyLocalizer.Attach(PublishPanel);
        ConnectionPanel.ConfigureEditors(editors =>
        {
            editors.AutoUpdateText = true;
        });
        PublishPanel.ConfigureEditors(editors =>
        {
            editors.AutoUpdateText = true;
        });
    }
}
