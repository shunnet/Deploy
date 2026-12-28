namespace Snet.Deploy;

/// <summary>文件同名时对当前冲突的处理选择。</summary>
internal enum ConflictChoice
{
    /// <summary>保留目标文件并跳过当前源文件。</summary>
    Skip,

    /// <summary>为新文件分配未占用的带编号名称。</summary>
    KeepBoth,

    /// <summary>确认后在传输成功时原子替换当前文件。</summary>
    Overwrite,

    /// <summary>取消本次传输。</summary>
    Cancel
}
