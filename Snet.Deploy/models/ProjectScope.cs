namespace Snet.Deploy;

/// <summary>项目筛选项，空键只用于全部项目，避免与真实项目同名。</summary>
/// <param name="Key">未翻译的项目名，空字符串表示全部项目。</param>
/// <param name="Label">下拉列表的本地化显示名称。</param>
internal sealed record ProjectScope(string Key, string Label)
{
    /// <summary>生成可区分同名保留项的筛选列表。</summary>
    /// <param name="targets">全部已登记的服务器。</param>
    /// <returns>全部项目选项以及每个真实项目各一个选项。</returns>
    internal static ProjectScope[] Create(IEnumerable<Target> targets) =>
        targets.Select(t => t.Project).Distinct(StringComparer.Ordinal)
            .Select(name => new ProjectScope(name, name is "全部项目" or "All projects" ? Translate("项目 · ", "Project · ") + name : name))
            .Prepend(new ProjectScope("", Translate("全部项目", "All projects"))).ToArray();

    /// <summary>支持按文本显示的选择控件。</summary>
    /// <returns>项目显示名称。</returns>
    public override string ToString() => Label;
}
