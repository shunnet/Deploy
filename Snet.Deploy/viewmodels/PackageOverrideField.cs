using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>保存单项的共享值与服务器草稿，取消勾选时显示继承值。</summary>
internal sealed class PackageOverrideField<T> : BindNotify
{
    T inherited;
    T draft;

    /// <summary>按原始配置填入草稿，保留显式空字符串和关闭状态。</summary>
    /// <param name="label">当前语言的属性名称。</param>
    /// <param name="icon">与包编辑器一致的属性图标。</param>
    /// <param name="inherited">共享包提供的值。</param>
    /// <param name="custom">该字段是否采用专属设置。</param>
    /// <param name="value">首次进入页面时的编辑值。</param>
    internal PackageOverrideField(string label, PackIconKind icon, T inherited, bool custom, T value)
    {
        Label = label;
        Icon = icon;
        this.inherited = inherited;
        draft = value;
        IsCustom = custom;
        ToggleCommand = new RelayCommand(() => IsCustom = !IsCustom);
    }

    /// <summary>属性名称，也用于辅助功能读取。</summary>
    public string Label { get; }

    /// <summary>属性图标。</summary>
    public PackIconKind Icon { get; }

    /// <summary>从勾选图标或键盘切换该项继承状态。</summary>
    public IRelayCommand ToggleCommand { get; }

    /// <summary>提示下一步切换行为，辅助功能读出当前属性。</summary>
    public string ToggleHint => Label + " · " + (IsCustom ? Translate("恢复继承", "Inherit") : Translate("单独设置", "Customize"));

    /// <summary>仅在勾选时允许输入并将当前值写入服务器配置。</summary>
    public bool IsCustom
    {
        get => GetProperty(() => IsCustom);
        set
        {
            if (SetProperty(() => IsCustom, value))
            {
                OnPropertyChanged(nameof(Value));
                OnPropertyChanged(nameof(ToggleHint));
            }
        }
    }

    /// <summary>界面上实际显示的内容。未勾选时忽略输入控件的回写。</summary>
    public T Value
    {
        get => IsCustom ? draft : inherited;
        set
        {
            if (IsCustom && !EqualityComparer<T>.Default.Equals(draft, value))
            {
                draft = value;
                OnPropertyChanged(nameof(Value));
            }
        }
    }

    /// <summary>跟随监听端口更新默认健康地址，保留已启用的手动输入。</summary>
    /// <param name="value">根据当前首个监听端口计算的值。</param>
    internal void UpdateDefault(T value)
    {
        inherited = value;
        if (!IsCustom)
        {
            draft = value;
            OnPropertyChanged(nameof(Value));
        }
    }

    /// <summary>撤销当前属性的专属设置和编辑草稿。</summary>
    internal void Reset()
    {
        IsCustom = false;
        draft = inherited;
    }
}
