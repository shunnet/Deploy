namespace Snet.Deploy;

/// <summary>处理一次同名文件冲突，新窗口总是默认跳过且不沿用批量选择。</summary>
internal sealed class FileConflictViewModel : BindNotify
{
    /// <summary>根据目标文件生成选择列表，上传和下载均以目标文件为参照。</summary>
    /// <param name="path">发现同名文件的目标路径。</param>
    public FileConflictViewModel(string path)
    {
        Path = path;
        Options =
        [
            new(ConflictChoice.Skip, Translate("跳过此文件", "Skip this file"),
                Translate("保留已有文件，继续传输其他文件。", "Keep the existing file and continue the transfer.")),
            new(ConflictChoice.KeepBoth, Translate("保留两个文件", "Keep both files"),
                Translate("自动为传入的文件添加序号。", "Add a number to the incoming file name.")),
            new(ConflictChoice.Overwrite, Translate("覆盖已有文件", "Overwrite the existing file"),
                Translate("用传入的文件替换目标文件。", "Replace the existing file with the incoming file."))
        ];
        Selected = Options[0];
    }

    /// <summary>即将写入的目标文件路径。</summary>
    public string Path { get; }

    /// <summary>可确认的三种冲突处理方式，取消由弹窗提供。</summary>
    public IReadOnlyList<FileConflictOption> Options { get; }

    /// <summary>当前选项，允许键盘或鼠标清除选择。</summary>
    public FileConflictOption? Selected
    {
        get => GetProperty(() => Selected);
        set
        {
            SetProperty(() => Selected, value);
            OnPropertyChanged(nameof(Choice));
            OnPropertyChanged(nameof(CanAccept));
        }
    }

    /// <summary>清除选择时按取消处理，避免沿用之前的覆盖选项。</summary>
    public ConflictChoice Choice => Selected?.Choice ?? ConflictChoice.Cancel;

    /// <summary>存在有效选择时允许确认。</summary>
    public bool CanAccept => Choice != ConflictChoice.Cancel;

    /// <summary>是否将当前选择用于本批次剩余的同名文件。</summary>
    public bool ApplyAll
    {
        get => GetProperty(() => ApplyAll);
        set => SetProperty(() => ApplyAll, value);
    }
}
