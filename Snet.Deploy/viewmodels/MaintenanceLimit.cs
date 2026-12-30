using System.Globalization;
using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>批次限制输入。无效草稿允许用户继续编辑，但不会回退到旧值执行。</summary>
internal sealed class MaintenanceLimit : BindNotify
{
    readonly int minimum;
    readonly int maximum;
    string text;

    /// <summary>创建整数输入和边界内的增减命令。</summary>
    /// <param name="name">显示名称。</param>
    /// <param name="icon">策略参数的图标。</param>
    /// <param name="value">初始策略值。</param>
    /// <param name="minimum">最小允许值。</param>
    /// <param name="maximum">最大允许值。</param>
    internal MaintenanceLimit(string name, PackIconKind icon, int value, int minimum, int maximum)
    {
        this.minimum = minimum;
        this.maximum = maximum;
        text = value.ToString(CultureInfo.InvariantCulture);
        Name = name;
        Icon = icon;
        LessCommand = new RelayCommand(() => Change(-1));
        MoreCommand = new RelayCommand(() => Change(1));
    }

    /// <summary>批次策略属性。</summary>
    public string Name { get; }

    /// <summary>并发数、批次间隔或超时时间的图标。</summary>
    public PackIconKind Icon { get; }

    /// <summary>显示属性与允许输入的范围。</summary>
    public string Hint => $"{Name} ({minimum}–{maximum})";

    /// <summary>数值草稿，可短暂处于空白或未完成状态。</summary>
    public string Text
    {
        get => text;
        set
        {
            text = value ?? "";
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged(nameof(Valid));
        }
    }

    /// <summary>整数是否位于合法范围。</summary>
    public bool Valid => int.TryParse(Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
        && value >= minimum && value <= maximum;

    /// <summary>读取时验证完整草稿，错误时阻止计划提交。</summary>
    public int Value
    {
        get => Valid ? int.Parse(Text, CultureInfo.InvariantCulture) :
            throw new InvalidDataException(Translate("请输入范围内的整数 · ", "Enter a whole number in range · ") + Hint);
        set => Text = value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>减一。</summary>
    public IRelayCommand LessCommand { get; }

    /// <summary>加一。</summary>
    public IRelayCommand MoreCommand { get; }

    /// <summary>按步长调整数值，触及边界时保持边界值。</summary>
    /// <param name="step">改变量。</param>
    void Change(int step) => Value = Valid ? Math.Clamp(Value + step, minimum, maximum) : minimum;
}
