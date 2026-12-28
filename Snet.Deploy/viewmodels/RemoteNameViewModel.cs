namespace Snet.Deploy;

/// <summary>共享新建、解压和重命名的输入验证，始终限制在当前父目录中。</summary>
internal sealed class RemoteNameViewModel : BindNotify
{
    readonly string? original;
    readonly bool extract;

    /// <summary>记录父目录和原名称，仅在本次弹窗内编辑。</summary>
    /// <param name="parent">已打开的远端目录。</param>
    /// <param name="original">原条目名或压缩包名，空表示新建子目录。</param>
    /// <param name="extract">解压时根据压缩包名称推荐新目录名。</param>
    public RemoteNameViewModel(string parent, string? original, bool extract = false)
    {
        Parent = parent;
        this.original = original;
        this.extract = extract;
        Name = extract ? RemoteArchive.FolderName(original ?? "") ?? "" : original ?? "";
    }

    /// <summary>接收新名称的远端父目录。</summary>
    public string Parent { get; }

    /// <summary>本次操作对应的窗口标题与确认按钮提示。</summary>
    public string Title => extract ? Translate("解压到新文件夹", "Extract to new folder") :
        string.IsNullOrEmpty(original) ? Translate("新建文件夹", "New folder") : Translate("重命名", "Rename");

    /// <summary>显示操作对象和新目录约束，避免将解压误认为重命名。</summary>
    public string Hint => extract
        ? Translate($"保留 {original}，不覆盖同名文件或文件夹。", $"Keep {original}. Existing files and folders will not be replaced.")
        : Translate("只填写名称，不能包含路径。", "Enter a name without a path.");

    /// <summary>保留名称中合法的空格，校验时与传输逻辑使用相同的远端路径规则。</summary>
    public string Name
    {
        get => GetProperty(() => Name) ?? "";
        set
        {
            SetProperty(() => Name, value ?? "");
            Error = Validate(Name);
            OnPropertyChanged(nameof(CanAccept));
        }
    }

    /// <summary>名称无效时显示的本地化说明。</summary>
    public string Error
    {
        get => GetProperty(() => Error) ?? "";
        private set => SetProperty(() => Error, value);
    }

    /// <summary>只有合法且实际改变的名称可以提交。</summary>
    public bool CanAccept => !string.IsNullOrWhiteSpace(Name) && Name != original && Error.Length == 0;

    /// <summary>在输入阶段拦截路径穿越、分隔符与其他非法名称。</summary>
    /// <param name="name">用户当前输入的条目名称。</param>
    /// <returns>验证失败的原因，初始空输入或合法名称返回空文本。</returns>
    string Validate(string name)
    {
        if (name.Length == 0)
            return "";
        try
        {
            RemotePath.Child(Parent, name);
            return "";
        }
        catch (InvalidDataException error)
        {
            return error.Message;
        }
    }
}
