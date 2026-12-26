using System.Windows.Media;

namespace Snet.Deploy;

/// <summary>单个资源指标的曲线和最近读数。</summary>
/// <param name="name">图表标题。</param>
/// <param name="read">从采样中读取使用率的函数。</param>
/// <param name="describe">为当前值生成辅助说明的可选函数。</param>
internal sealed class MetricViewModel(string name, Func<Sample, double?> read, Func<Sample, string>? describe = null) : BindNotify
{
    /// <summary>只暴露指标类型，由当前模板决定曲线笔刷。</summary>
    public string Kind => name == "CPU" ? "CPU" : name.StartsWith("RAM") ? "RAM" : name.StartsWith("VRAM") ? "VRAM" : "GPU";

    /// <summary>区分处理器、内存、显卡和显存的图标。</summary>
    public string Icon => Kind switch { "CPU" => "Chip", "GPU" => "ExpansionCard", _ => "Memory" };

    /// <summary>指标名称和容量。</summary>
    public string Name => name;

    /// <summary>本次读数及可选补充说明。</summary>
    public string Value
    {
        get => GetProperty(() => Value) ?? "";
        private set => SetProperty(() => Value, value);
    }

    /// <summary>只读曲线点集。</summary>
    public PointCollection Points
    {
        get => GetProperty(() => Points) ?? new PointCollection();
        private set => SetProperty(() => Points, value);
    }

    /// <summary>当前可见历史起点，尚无趋势时明确提示等待采样。</summary>
    public string StartLabel
    {
        get => GetProperty(() => StartLabel) ?? "";
        private set => SetProperty(() => StartLabel, value);
    }

    /// <summary>最近一次采样时间。</summary>
    public string EndLabel
    {
        get => GetProperty(() => EndLabel) ?? "";
        private set => SetProperty(() => EndLabel, value);
    }

    /// <summary>按采样时刻归一化横坐标，保留百分比和未知读数，供视图按实际尺寸绘制。</summary>
    /// <param name="history">按采样时刻排序的有限历史记录。</param>
    public void Update(List<Sample> history)
    {
        var sample = history[^1];
        Value = (describe?.Invoke(sample) ?? "") + (read(sample) is double number ? $"  {number:F1}%" : "  —");
        var first = history[0].At;
        StartLabel = history.Count == 1 ? Translate("等待下一次采样", "Waiting for next sample") : first.ToString("HH:mm:ss");
        EndLabel = sample.At.ToString("HH:mm:ss");
        var duration = (sample.At - first).TotalSeconds;
        var points = new PointCollection(history.Count);
        for (int i = 0; i < history.Count; i++)
        {
            var item = history[i];
            double x = duration > 0 ? (item.At - first).TotalSeconds / duration :
                history.Count == 1 ? 1 : (double)i / (history.Count - 1);
            points.Add(new Point(Math.Clamp(x, 0, 1), read(item) ?? double.NaN));
        }
        points.Freeze();
        Points = points;
    }
}
