namespace Snet.Deploy;

/// <summary>为 Snet 属性面板指定实时文本编辑器。</summary>
public partial class PackageEditor : System.Windows.Controls.UserControl
{
    /// <summary>实时同步发布配置与服务预览。</summary>
    public PackageEditor()
    {
        InitializeComponent();
        ConnectionPanel.ConfigureEditors(editors =>
        {
            editors.AutoUpdateText = true;
        });
        // Snet 属性标题内容高 31 DIP，补齐到环境变量标题的 46 DIP，仅作用于启动选项。
        if (PublishPanel.FindName("propertyGrid") is FrameworkElement grid &&
            grid.Resources[typeof(System.Windows.Controls.GroupBox)] is Style original)
        {
            var style = new Style(original.TargetType, original);
            style.Setters.Add(new Setter(MaterialDesignThemes.Wpf.GroupBoxAssist.HeaderPaddingProperty, new Thickness(5, 7, 5, 8)));
            grid.Resources[original.TargetType] = style;
        }
        PublishPanel.ConfigureEditors(editors =>
        {
            editors.AutoUpdateText = true;
        });
    }
}
