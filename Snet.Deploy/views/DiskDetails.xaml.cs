namespace Snet.Deploy;

/// <summary>当前磁盘或分区的只读详情和显式挂载入口，复用所在文件工作区的命令。</summary>
public partial class DiskDetails : System.Windows.Controls.UserControl
{
    /// <summary>加载与主工作台一致的主题和语言资源。</summary>
    public DiskDetails() => InitializeComponent();

    /// <summary>换盘后从型号开始显示。更新同一设备时保留用户的滚动位置。</summary>
    /// <param name="sender">设备标题。</param>
    /// <param name="e">切换前后的设备行。</param>
    void ChangeDevice(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is DiskNode node && !node.SameDevice(e.OldValue as DiskNode))
            DetailsScroll.ScrollToTop();
    }
}
