namespace Snet.Deploy;

/// <summary>一次服务器树操作的完整变更计划。生成计划时不修改任何设备或工作区，供保存成功后统一应用。</summary>
/// <param name="Changes">以服务器实例为键的项目及分组新位置。设备的空分组路径表示未分组。</param>
/// <param name="Directory">变更后的完整显式目录，包含空组。</param>
/// <param name="Collapsed">随项目及子树迁移的折叠节点，保留其他项目的折叠状态。</param>
internal sealed record ServerTreeChange(Dictionary<Target, ServerGroupPath> Changes, ServerGroupPath[] Directory, ServerGroupPath[] Collapsed)
{
    /// <summary>删除项目时为其服务器单独分配归属，避免与已有部署范围或空目录合并。</summary>
    /// <param name="items">工作区内全部服务器。</param>
    /// <param name="directory">完整显式分组目录。</param>
    /// <returns>当前语言下尚未占用的项目名称，可在确认删除前展示。</returns>
    internal static string DetachedProject(IReadOnlyList<Target> items, IReadOnlyCollection<ServerGroupPath> directory)
    {
        var names = items.Select(item => item.Project).Concat(directory.Select(group => group.Project)).ToHashSet(StringComparer.Ordinal);
        string title = Translate("未指定项目", "Unassigned");
        string candidate = title;
        for (int suffix = 2; names.Contains(candidate); suffix++)
            candidate = $"{title} ({suffix})";
        return candidate;
    }

    /// <summary>在完整清单上校验并计算变更，搜索、分页和折叠隐藏的设备与目录同样参与校验。</summary>
    /// <param name="items">全部设备，必须传入原实例。</param>
    /// <param name="directory">包含空组的显式目录。</param>
    /// <param name="collapsed">已折叠的树节点。</param>
    /// <param name="source">源节点或新组的父节点。空路径为项目，单个斜杠为虚拟未分组。</param>
    /// <param name="destination">新项目名或项目内完整目标路径，空引用表示删除。</param>
    /// <param name="create">只新建分组时为真。</param>
    /// <returns>通过名称冲突、层级和目录容量校验的变更快照。</returns>
    internal static ServerTreeChange Plan(IReadOnlyList<Target> items, IReadOnlyCollection<ServerGroupPath> directory,
        IReadOnlyCollection<ServerGroupPath> collapsed, ServerGroupPath source, string? destination, bool create)
    {
        var paths = ProjectPaths(items, directory, source.Project);
        if (string.IsNullOrWhiteSpace(source.Project) || !paths.Contains(source.Path))
            throw new InvalidDataException(Translate("项目或分组已不存在，请重新选择。", "The project or group no longer exists. Select it again."));

        if (!create && source.Path == "")
            return RenameProject(items, directory, collapsed, source.Project, destination ?? DetachedProject(items, directory));

        string? path = destination == null ? null : ServerGroups.Normalize(destination);
        var changes = new Dictionary<Target, ServerGroupPath>(ReferenceEqualityComparer.Instance);
        if (!create && path == source.Path)
            return new(changes, [.. directory], [.. collapsed]);
        ValidateGroup(paths, source.Path, path, create);

        var groups = directory.ToHashSet();
        if (!create)
        {
            foreach (var group in directory.Where(group => group.Project == source.Project && ServerGroups.Contains(group.Path, source.Path)))
            {
                groups.Remove(group);
                if (path != null)
                    groups.Add(group with { Path = ServerGroups.Rebase(group.Path, source.Path, path) });
            }
            foreach (var item in items.Where(item => item.Project == source.Project))
            {
                if (source.Path == "/" ? item.GroupPath == "" : ServerGroups.Contains(item.GroupPath, source.Path))
                    changes.Add(item, source with { Path = source.Path == "/" ? path! : ServerGroups.Rebase(item.GroupPath, source.Path, path) });
            }
            string parent = ParentPath(source.Path);
            if (parent != "")
                groups.Add(source with { Path = parent });
        }
        if (path != null)
            groups.Add(source with { Path = path });
        return new(changes, ServerGroups.ValidateDirectory(groups), MoveCollapsed(collapsed, paths, source, path, create));
    }

    /// <summary>列出项目内的实际节点和隐式上级，确保没有直属服务器的父组也能识别并参与重名检查。</summary>
    /// <param name="items">完整设备清单。</param>
    /// <param name="directory">显式目录。</param>
    /// <param name="project">项目名，按原始大小写匹配。</param>
    /// <returns>按界面约定使用空路径和单斜杠标记根与未分组的节点集合。</returns>
    static HashSet<string> ProjectPaths(IReadOnlyList<Target> items, IReadOnlyCollection<ServerGroupPath> directory, string project)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var members = items.Where(item => item.Project == project).Select(item => item.GroupPath == "" ? "/" : item.GroupPath);
        foreach (string path in members.Concat(directory.Where(group => group.Project == project).Select(group => group.Path)))
        {
            string node = path;
            while (paths.Add(node) && node != "")
                node = ParentPath(node);
        }
        return paths;
    }

    /// <summary>根据节点路径获取上级，未分组和一级分组的上级均为项目根。</summary>
    /// <param name="path">当前节点的树路径。</param>
    /// <returns>上级路径，项目根为空字符串。</returns>
    static string ParentPath(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    /// <summary>整项目迁移全部设备、空组、折叠状态，拒绝合并不同的部署范围。</summary>
    /// <param name="items">所有设备的原实例。</param>
    /// <param name="directory">全部项目的显式目录。</param>
    /// <param name="collapsed">当前折叠节点。</param>
    /// <param name="project">原始项目名。</param>
    /// <param name="destination">输入的新名称或删除后分配的唯一名称。</param>
    /// <returns>保留各设备原分组路径的变更计划。</returns>
    static ServerTreeChange RenameProject(IReadOnlyList<Target> items, IReadOnlyCollection<ServerGroupPath> directory,
        IReadOnlyCollection<ServerGroupPath> collapsed, string project, string destination)
    {
        string name = destination.Trim();
        if (name is "" or "." or ".." || name.Contains('/') || name.Contains('\\') || destination.Any(char.IsControl))
            throw new InvalidDataException(Translate("请输入有效项目名，不能包含路径分隔符或控制字符。",
                "Enter a valid project name without path separators or control characters."));
        var changes = new Dictionary<Target, ServerGroupPath>(ReferenceEqualityComparer.Instance);
        if (name == project)
            return new(changes, [.. directory], [.. collapsed]);
        if (items.Any(item => item.Project == name) || directory.Any(group => group.Project == name))
            throw new InvalidDataException(Translate("此项目已存在，请使用其他名称。", "This project already exists. Choose another name."));
        foreach (var item in items.Where(item => item.Project == project))
            changes.Add(item, new(name, item.GroupPath));
        var groups = directory.Select(group => group.Project == project ? group with { Project = name } : group);
        var folded = collapsed.Where(group => group.Project != name)
            .Select(group => group.Project == project ? group with { Project = name } : group);
        return new(changes, ServerGroups.ValidateDirectory(groups), [.. folded]);
    }

    /// <summary>检查目标位置是否可用，区分未分组命名、新建子组和整组移动。</summary>
    /// <param name="paths">项目内所有实际存在的节点路径。</param>
    /// <param name="source">源节点的界面路径。</param>
    /// <param name="path">已规范化的目标路径，删除时为空引用。</param>
    /// <param name="create">是否只创建新组。</param>
    static void ValidateGroup(HashSet<string> paths, string source, string? path, bool create)
    {
        if (source == "/" && (create || path == null || path.Contains('/')))
            throw new InvalidDataException(Translate("请为未分组设备输入一个一级分组名称。", "Enter one top-level group name for ungrouped servers."));
        if (path == "" || create && path == null)
            throw new InvalidDataException(Translate("分组名称不能为空。", "Enter a group name."));
        if (path == null)
            return;
        if (ServerGroups.Contains(path, "未分组") || ServerGroups.Contains(path, "Ungrouped"))
            throw new InvalidDataException(Translate("未分组是系统保留名称，请使用其他名称。", "Ungrouped is reserved. Choose another name."));
        if (create && source != "" && !ServerGroups.Contains(path, source))
            throw new InvalidDataException(Translate("请在选中的分组下创建子组。", "Create the subgroup under the selected group."));
        if (!create && ServerGroups.Contains(path, source))
            throw new InvalidDataException(Translate("不能移到自身下级。", "A group cannot move into its own subtree."));
        if (paths.Contains(path))
            throw new InvalidDataException(Translate("同一项目内已存在此分组。", "This group already exists in the project."));
    }

    /// <summary>迁移仍存在的折叠节点，移除已删除子树的状态。新增或移动后展开通往目标的上级节点。</summary>
    /// <param name="collapsed">变更前的折叠节点。</param>
    /// <param name="paths">源项目内有效的节点，排除已消失的旧偏好记录。</param>
    /// <param name="source">源节点或所属父节点。</param>
    /// <param name="destination">变更后的完整组路径，删除时为空引用。</param>
    /// <param name="create">是否创建新组。</param>
    /// <returns>可直接写入列表偏好的折叠节点。</returns>
    static ServerGroupPath[] MoveCollapsed(IReadOnlyCollection<ServerGroupPath> collapsed, HashSet<string> paths,
        ServerGroupPath source, string? destination, bool create)
    {
        string? reveal = destination != null && (create || ParentPath(destination) != ParentPath(source.Path)) ? destination : null;
        var result = new List<ServerGroupPath>(collapsed.Count);
        foreach (var key in collapsed)
        {
            if (key.Project != source.Project)
                result.Add(key);
            else if (!paths.Contains(key.Path))
                continue;
            else if (!create && ServerGroups.Contains(key.Path, source.Path))
            {
                if (destination != null)
                    result.Add(key with { Path = ServerGroups.Rebase(key.Path, source.Path, destination) });
            }
            else if (reveal == null || key.Path != "" && !ServerGroups.Contains(reveal, key.Path))
                result.Add(key);
        }
        return [.. result];
    }
}
