using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using MaterialDesignThemes.Wpf;
using Snet.Windows.Controls.property.wpf;

namespace Snet.Deploy;

/// <summary>根据 Snet 属性面板绑定的字段选择图标，语言切换不影响字段识别。</summary>
public sealed class PropertyIconConverter : IValueConverter
{
    /// <summary>从标签的显示名绑定读取属性元数据，保留原有编辑器和数据上下文。</summary>
    /// <param name="value">由属性面板生成的字段标签。</param>
    /// <param name="targetType">图标控件的目标类型。</param>
    /// <param name="parameter">保留的转换参数。</param>
    /// <param name="culture">界面区域设置。</param>
    /// <returns>对应字段的 MaterialDesign 图标，未知字段使用通用设置图标。</returns>
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not Label label || BindingOperations.GetBinding(label, ContentControl.ContentProperty)?.Source is not PropertyItem item)
            return PackIconKind.Tune;

        return item.PropertyName switch
        {
            nameof(PackageSettings.Name) when item.Descriptor.ComponentType == typeof(PackageSettings) => PackIconKind.PackageVariantClosed,
            nameof(PackageSettings.Source) => PackIconKind.FolderOpenOutline,
            nameof(PackageSettings.Folder) => PackIconKind.FolderOutline,
            nameof(PackageSettings.Service) => PackIconKind.CogOutline,
            nameof(PackageSettings.StartIp) => PackIconKind.IpNetworkOutline,
            nameof(PackageSettings.StartPort) or nameof(ConnectionSettings.PortText) => PackIconKind.Ethernet,
            nameof(ConnectionSettings.Name) => PackIconKind.Server,
            nameof(ConnectionSettings.Project) => PackIconKind.FolderMultipleOutline,
            nameof(ConnectionSettings.GroupPath) => PackIconKind.FileTree,
            nameof(ConnectionSettings.Tags) => PackIconKind.TagMultipleOutline,
            nameof(ConnectionSettings.Host) => PackIconKind.LanConnect,
            nameof(ConnectionSettings.User) => PackIconKind.AccountOutline,
            nameof(ConnectionSettings.UsePrivateKey) => PackIconKind.KeyOutline,
            nameof(ConnectionSettings.Key) => PackIconKind.FileKeyOutline,
            nameof(ConnectionSettings.Secret) or nameof(ConnectionSettings.Passphrase) => PackIconKind.LockOutline,
            nameof(ConnectionSettings.SudoPassword) => PackIconKind.ShieldLockOutline,
            nameof(PublishSettings.UserService) => PackIconKind.AccountCogOutline,
            nameof(PublishSettings.Enable) => PackIconKind.Power,
            nameof(PublishSettings.RestartOnFailure) => PackIconKind.RestartAlert,
            nameof(PublishSettings.AlwaysRestart) => PackIconKind.Restart,
            nameof(PublishSettings.PreserveProduction) => PackIconKind.ShieldCheckOutline,
            nameof(PublishSettings.Arguments) => PackIconKind.Console,
            _ => PackIconKind.Tune
        };
    }

    /// <summary>图标只用于显示，禁止向属性标签回写。</summary>
    /// <param name="value">当前图标。</param>
    /// <param name="targetType">来源类型。</param>
    /// <param name="parameter">保留的转换参数。</param>
    /// <param name="culture">界面区域设置。</param>
    /// <returns>忽略反向更新的标记。</returns>
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
