using System.Windows.Controls;

namespace Snet.Deploy;

/// <summary>部署预检与版本记录共用的结果视图。</summary>
public partial class DeploymentResults : UserControl
{
    /// <summary>加载工作台的结果模板，业务状态由主窗口视图模型提供。</summary>
    public DeploymentResults() => InitializeComponent();

    /// <summary>切换到新结果集时从第一条记录开始，保留同一份结果的阅读位置。</summary>
    /// <param name="sender">预检或版本页的滚动容器。</param>
    /// <param name="e">变更前后的记录集合。</param>
    void ResetResultsScroll(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is ScrollViewer viewer)
            viewer.ScrollToTop();
    }
}
