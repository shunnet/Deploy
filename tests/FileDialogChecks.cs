using Snet.Deploy;

/// <summary>离线验证文件页弹窗的输入边界、冲突选择与属性快照，不打开系统选择器或写入剪贴板。</summary>
internal static class FileDialogChecks
{
    /// <summary>在当前语言下验证创建、重命名、逐项决策及复制内容。</summary>
    public static void Run()
    {
        const string parent = "/opt/snet/models";
        var name = new RemoteNameViewModel(parent, null);
        if (name.CanAccept || name.Error.Length != 0)
            throw new InvalidOperationException("New folder must start empty without a validation error");
        foreach (string invalid in new[] { "..", ".", " ", "../escape", "one/two", @"one\two", "a\nb", new string('测', 86) })
        {
            name.Name = invalid;
            if (name.CanAccept || name.Error.Length == 0)
                throw new InvalidOperationException("Invalid remote name accepted or not explained");
        }
        name.Name = "图像 样本";
        if (!name.CanAccept || name.Error.Length != 0 || name.Parent != parent)
            throw new InvalidOperationException("Valid folder name did not clear the previous error");
        var rename = new RemoteNameViewModel(parent, "model.json");
        if (rename.CanAccept || rename.Name != "model.json")
            throw new InvalidOperationException("Rename must preserve the original name without accepting it");
        rename.Name = "Model.json";
        if (!rename.CanAccept)
            throw new InvalidOperationException("Ubuntu permits renaming by case");

        var output = new RemoteNameViewModel(parent, "轨迹.01.tar.gz", true);
        if (!output.CanAccept || output.Name != "轨迹.01" || !output.Hint.Contains("轨迹.01.tar.gz") || output.Title == rename.Title)
            throw new InvalidOperationException("Archive output must suggest a new folder and identify the source");
        output.Name = "轨迹.01.tar.gz";
        if (output.CanAccept)
            throw new InvalidOperationException("Extraction must keep the original archive");
        output.Name = "../outside";
        if (output.CanAccept || output.Error == "")
            throw new InvalidOperationException("Extraction outside the archive folder");

        string path = parent + "/model.json";
        var conflict = new FileConflictViewModel(path);
        if (conflict.Path != path || !conflict.CanAccept || conflict.Choice != ConflictChoice.Skip || conflict.ApplyAll ||
            !conflict.Options.Select(option => option.Choice).SequenceEqual([ConflictChoice.Skip, ConflictChoice.KeepBoth, ConflictChoice.Overwrite]))
            throw new InvalidOperationException("Conflict defaults or order changed");
        conflict.Selected = conflict.Options[2];
        conflict.ApplyAll = true;
        if (conflict.Choice != ConflictChoice.Overwrite || !conflict.ApplyAll)
            throw new InvalidOperationException("Explicit overwrite was not retained");
        conflict.Selected = null;
        if (conflict.CanAccept || conflict.Choice != ConflictChoice.Cancel ||
            new FileConflictViewModel(path) is not { Choice: ConflictChoice.Skip, ApplyAll: false })
            throw new InvalidOperationException("A previous overwrite must never leak to an unselected or new dialog");

        var entry = new RemoteEntry("model.json", path, false, false, 237, new DateTime(2026, 3, 2, 19, 36, 42), "rw-r-----", "1000:200");
        var properties = new RemotePropertiesViewModel(entry);
        string[] lines = properties.Summary.Split(Environment.NewLine);
        if (lines.Length != 6 || properties.Name != entry.Name || properties.Rows.Count != lines.Length ||
            !lines.SequenceEqual(properties.Rows.Select(row => $"{row.Label}\t{row.Value}")) ||
            !new[] { path, "237", "2026-03-02 19:36:42", entry.Permissions, entry.Owner }.All(properties.Summary.Contains))
            throw new InvalidOperationException("Copied properties must match all displayed fields");
        var folder = new RemotePropertiesViewModel(entry with { IsDirectory = true });
        var link = new RemotePropertiesViewModel(entry with { IsLink = true });
        if (folder.Summary.Contains("237") || new[] { properties, folder, link }.Select(view => view.Rows[1].Value).Distinct().Count() != 3)
            throw new InvalidOperationException("File, folder and link metadata must be distinct");
        Console.WriteLine("OK remote name validation, conflict defaults and file properties");
    }
}
