namespace Snet.Deploy;

/// <summary>服务器项目内的逻辑分组与标签规则。路径仅作分类，永远不参与文件访问。</summary>
internal static class ServerGroups
{
    /// <summary>把界面输入转成规范的相对分组路径，限制树的深度和节点名称长度。</summary>
    /// <param name="value">用户输入的分组路径。</param>
    /// <returns>去除每层首尾空格后的分组路径。</returns>
    public static string Normalize(string value)
    {
        if (value is not { Length: <= 512 } || value.Any(char.IsControl))
            throw new InvalidDataException(Translate("分组路径无效", "Invalid group path"));
        if (string.IsNullOrWhiteSpace(value))
            return "";
        var parts = value.Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length > 8 || parts.Any(name => name is "" or "." or ".." || name.Length > 60 || name.Contains('\\')))
            throw new InvalidDataException(Translate("分组用 / 分隔，最多 8 层，每层 1–60 字符。", "Use / between up to 8 groups, 1–60 characters each."));
        return string.Join('/', parts);
    }

    /// <summary>解析中英文逗号分隔的用户标签，重复值保留首次出现的大小写和顺序。</summary>
    /// <param name="text">标签编辑框的值。</param>
    /// <returns>去空、去重后的自定义标签。</returns>
    public static string[] ParseTags(string text)
    {
        if (text.Length > 2048)
            throw new InvalidDataException(Translate("标签文本过长", "Tag list is too long"));
        var tags = text.Split([',', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        ValidateTags(tags);
        return tags;
    }

    /// <summary>阻止清单中的空值、重复标签、不可见控制符破坏编辑和搜索。</summary>
    /// <param name="tags">来自本机或交换文件的标签。</param>
    static void ValidateTags(string[] tags)
    {
        if (tags is not { Length: <= 24 } ||
            tags.Any(tag => tag is not { Length: > 0 and <= 40 } || tag.Trim() != tag || tag.Any(char.IsControl)
                || tag.Contains(',') || tag.Contains('，')) ||
            tags.Distinct(StringComparer.OrdinalIgnoreCase).Count() != tags.Length)
            throw new InvalidDataException(Translate("每台服务器最多 24 个不同标签，每个限 40 字符。", "Use up to 24 distinct tags, 40 characters each."));
    }

    /// <summary>主机绑定或读取外部清单时检查分组元数据。</summary>
    /// <param name="server">待校验服务器。</param>
    public static void Validate(Target server)
    {
        if (Normalize(server.GroupPath) != server.GroupPath)
            throw new InvalidDataException(Translate("分组名称两侧不能有空格。", "Group names must be trimmed."));
        ValidateTags(server.Tags);
    }

    /// <summary>去重并校验显式组目录，保证导入和后续保存遵循相同上限。</summary>
    /// <param name="groups">待保存的完整目录。</param>
    /// <returns>已验证的独立组目录。</returns>
    public static ServerGroupPath[] ValidateDirectory(IEnumerable<ServerGroupPath>? groups)
    {
        var entries = groups?.Distinct().Take(2001).ToArray();
        if (entries is not { Length: <= 2000 } || entries.Any(group => group == null || string.IsNullOrWhiteSpace(group.Project)
            || string.IsNullOrEmpty(group.Path) || Normalize(group.Path) != group.Path))
            throw new InvalidDataException(Translate("分组清单无效或超过 2000 组。", "Invalid group list or more than 2,000 groups."));
        return entries;
    }

    /// <summary>返回手工和本次连接已知的硬件标签。搜索不会主动访问服务器。</summary>
    /// <param name="server">已加载的目标。</param>
    /// <returns>可供提示和批量筛选的标签。</returns>
    public static IEnumerable<string> Labels(Target server)
    {
        foreach (var label in server.Tags)
            yield return label;
        if (server.Snapshot is { } snapshot)
        {
            yield return snapshot.SystemName;
            yield return snapshot.Architecture;
            yield return snapshot.Processor;
            if (snapshot.Reading.Total > 0)
                yield return $"RAM {snapshot.Reading.Total:0.#} GiB";
        }
        var cards = server.History.LastOrDefault()?.Gpus;
        if (cards is not { Count: > 0 })
            cards = server.Snapshot?.Reading.Gpus;
        if (cards is { Count: > 0 })
        {
            yield return "GPU";
            foreach (var card in cards)
                yield return card.Name;
        }
    }

    /// <summary>按名称、地址、项目、分组、硬件或自定义标签搜索。以 # 开头时仅匹配完整标签。</summary>
    /// <param name="server">候选主机。</param>
    /// <param name="query">用户输入的检索内容。</param>
    /// <returns>匹配任一可见字段时为真。</returns>
    public static bool Matches(Target server, string query)
    {
        string term = query.Trim();
        if (term.StartsWith('#'))
            return Labels(server).Contains(term[1..].Trim(), StringComparer.OrdinalIgnoreCase);
        return term.Length == 0 || server.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            server.Host.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            server.Project.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            server.GroupPath.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            Labels(server).Any(label => label.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>基于分段边界匹配节点与所有后代，防止误命中同前缀的兄弟组。</summary>
    /// <param name="path">服务器或节点路径。</param>
    /// <param name="ancestor">原分组路径。</param>
    /// <returns>路径位于目标子树内时为真。</returns>
    public static bool Contains(string path, string ancestor) =>
        path == ancestor || path.StartsWith(ancestor + "/", StringComparison.Ordinal);

    /// <summary>整组重命名或搬移时保留后代层次。删除分组时服务器直接回到被删节点的上级。</summary>
    /// <param name="path">待变更路径。</param>
    /// <param name="from">原分组。</param>
    /// <param name="to">新分组，空引用表示删除。</param>
    /// <returns>新路径。层级过深则阻止整批写入。</returns>
    public static string Rebase(string path, string from, string? to)
    {
        if (!Contains(path, from))
            return path;
        if (to == null)
            return from.LastIndexOf('/') is var offset && offset >= 0 ? from[..offset] : "";
        return Normalize(to + path[from.Length..]);
    }
}
