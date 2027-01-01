using System.Globalization;
using System.Runtime.CompilerServices;
using Snet.Core.handler;
using Snet.Model.data;

namespace Snet.Deploy;

/// <summary>与 DAQ 共用 Snet 语言服务，工作台和后台操作从同一资源字典取词。</summary>
public partial class App
{
    /// <summary>使用调用程序集定位本应用的语言资源，避免频繁检查磁盘上的程序集路径。</summary>
    internal static LanguageModel LanguageOperate { get; } = new("Snet.Deploy", "Language", "");

    /// <summary>当前 Snet 界面语言是否为英文，供语言按钮及内置命令目录使用。</summary>
    internal static bool English => LanguageHandler.GetLanguage() == Snet.Model.@enum.LanguageType.en;

    /// <summary>按当前语言查找资源。缺少词条时保留键名，便于定位问题。</summary>
    /// <param name="key">工作台资源键。</param>
    /// <returns>本地化文本。</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static string Translate(string key) => key.GetLanguageValue(LanguageOperate) ?? key;

    /// <summary>按译文占位符组合动态内容，不将服务器返回值解释为格式字符串。</summary>
    /// <param name="key">带编号占位符的资源键。</param>
    /// <param name="values">按占位符编号排列的参数。</param>
    /// <returns>当前区域格式的本地化文本。</returns>
    internal static string Format(string key, params ReadOnlySpan<object?> values) =>
        string.Format(CultureInfo.CurrentCulture, Translate(key), values);
}
