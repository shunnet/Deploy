namespace Snet.Deploy;

/// <summary>管理编辑器的异步保存、失败提示和安全关闭，避免重复提交。</summary>
internal abstract class EditorViewModel : BindNotify
{
    /// <summary>建立仅在允许提交时可执行的保存命令。</summary>
    protected EditorViewModel()
    {
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave);
    }

    /// <summary>保存期间保护当前快照，禁用输入、重复提交与关闭。</summary>
    public bool IsSaving
    {
        get => GetProperty(() => IsSaving);
        private set => SetProperty(() => IsSaving, value);
    }

    /// <summary>保存可用条件，子类可额外限制互斥操作。</summary>
    protected virtual bool CanSave => !IsSaving;

    /// <summary>当前表单错误。保存失败时继续显示原有编辑内容。</summary>
    public string Error
    {
        get => GetProperty(() => Error) ?? "";
        protected set => SetProperty(() => Error, value);
    }

    /// <summary>验证表单并等待持久化完成。</summary>
    public IAsyncRelayCommand SaveCommand { get; }

    /// <summary>保存成功且已解除关闭限制时通知窗口。</summary>
    public event Action? Saved;

    /// <summary>子类校验当前草稿并持久化副本。</summary>
    /// <returns>异步写入任务。</returns>
    protected abstract Task CommitAsync();

    /// <summary>阻止重入，异步异常保留在当前表单。</summary>
    /// <returns>包含验证、保存和界面恢复的任务。</returns>
    async Task SaveAsync()
    {
        if (!CanSave)
            return;
        IsSaving = true;
        Error = "";
        try { await CommitAsync(); }
        catch (Exception exception)
        {
            Error = exception.Message;
            return;
        }
        finally { IsSaving = false; }
        Saved?.Invoke();
    }
}
