using System.Windows.Markup;

namespace Snet.Deploy;

/// <summary>从 Snet 当前语言选择视图文本，切换语言后由视图重新实例化模板。</summary>
/// <param name="chinese">中文界面文案。</param>
/// <param name="english">英文界面文案。</param>
public sealed class TextExtension(string chinese, string english) : MarkupExtension
{
    /// <summary>解析双语标签。</summary>
    /// <param name="serviceProvider">XAML 标记扩展的服务提供者。</param>
    /// <returns>当前界面语言对应的文本。</returns>
    public override object ProvideValue(IServiceProvider serviceProvider) => Translate(chinese, english);
}
