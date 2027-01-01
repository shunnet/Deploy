using Snet.Windows.Controls.property;
using Snet.Windows.Controls.property.wpf;
using Snet.Windows.Controls.property.wpf.Operators;

namespace Snet.Deploy;

/// <summary>将 Snet 属性面板的字段名及说明映射到工作台的语言资源，保留属性名和编辑器绑定。</summary>
internal sealed class PropertyLocalizer : ILocalizableOperator
{
    static readonly PropertyLocalizer instance = new();

    /// <summary>在创建编辑器前接入面板的本地化接口，语言切换由 Snet 属性控件自行处理。</summary>
    /// <param name="panel">已初始化的 Snet 属性面板。</param>
    internal static void Attach(PropertyControl panel)
    {
        if (panel.FindName("propertyGrid") is PropertyGrid grid)
            grid.LocalizableOperator = instance;
    }

    /// <summary>按当前语言解析字段名，控件自带的分组标题和选项卡不参与翻译。</summary>
    /// <param name="key">字段的 Description 或 DisplayName 资源键。</param>
    /// <param name="declaringType">声明字段的设置类型。</param>
    /// <returns>当前语言的字段名或控件原始文本。</returns>
    public string GetLocalizedString(string key, Type declaringType) =>
        key?.StartsWith("Property", StringComparison.Ordinal) == true ? App.Translate(key) : key ?? string.Empty;

    /// <summary>与属性名共用资源，避免提示文本显示内部键。</summary>
    /// <param name="key">字段的 Description 资源键。</param>
    /// <param name="declaringType">声明字段的设置类型。</param>
    /// <returns>当前语言的字段说明。</returns>
    public string GetLocalizedDescription(string key, Type declaringType) => GetLocalizedString(key, declaringType);
}
