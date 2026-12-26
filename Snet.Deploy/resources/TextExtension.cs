using System.Windows.Markup;

namespace Snet.Deploy;

/// <summary>从 Snet 当前语言选择视图文本，切换语言后由视图重新实例化模板。</summary>
public sealed class TextExtension(string chinese, string english) : MarkupExtension
{
    /// <summary>解析双语标签。</summary>
    public override object ProvideValue(IServiceProvider serviceProvider) => Translate(chinese, english);
}
