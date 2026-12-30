using System.Windows.Controls;

namespace Snet.Deploy;

/// <summary>网卡清单、运行状态与单个固定地址的内联编辑视图。</summary>
public partial class NetworkPanel : UserControl
{
    /// <summary>加载工作台统一主题和网卡视图。</summary>
    public NetworkPanel()
    {
        InitializeComponent();
        AddressForm.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
                Dispatcher.InvokeAsync(() =>
                {
                    if (!AddressForm.IsVisible || !MenuFocus.CanRestore(StaticIp))
                        return;
                    StaticIp.Focus();
                    StaticIp.SelectAll();
                    AddressForm.BringIntoView();
                }, System.Windows.Threading.DispatcherPriority.Loaded);
        };
    }

    /// <summary>窄窗口将硬件地址换到下一行，避免网卡名称、连接状态和 MAC 重叠。</summary>
    /// <param name="sender">网卡详情标题。</param>
    /// <param name="e">可用布局宽度。</param>
    void ArrangeHeading(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 410;
        Grid.SetRow(MacAddress, compact ? 1 : 0);
        MacAddress.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        MacAddress.Margin = compact ? new Thickness(0, 0, 0, 8) : default;
    }

    /// <summary>窄窗口为完整 IPv4 地址留出宽度，操作按钮自动换行。</summary>
    /// <param name="sender">内联编辑表单。</param>
    /// <param name="e">可用的表单宽度。</param>
    void ArrangeForm(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 320;
        Grid.SetRow(AddressActions, compact ? 2 : 1);
        Grid.SetColumn(AddressActions, compact ? 0 : 2);
        Grid.SetColumnSpan(AddressActions, compact ? 2 : 1);
        PrefixInput.Margin = compact ? default : new Thickness(0, 0, 8, 0);
        AddressActions.Margin = compact ? new Thickness(0, 6, 0, 0) : default;
    }

    /// <summary>选中另一网卡时先展示其名称和地址来源。</summary>
    /// <param name="sender">网卡列表。</param>
    /// <param name="e">所选接口变化事件。</param>
    void ResetDetailsScroll(object sender, SelectionChangedEventArgs e) => DetailsScroller?.ScrollToTop();
}
