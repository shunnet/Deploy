namespace Snet.Deploy;

/// <summary>
/// 单张 NVIDIA 显卡的采样结果，显存单位为 GiB。
/// </summary>
/// <param name="Name">设备名称。</param>
/// <param name="Load">GPU 使用百分比，无法获取时为空。</param>
/// <param name="Used">已用显存 GiB。</param>
/// <param name="Total">总容量 GiB。</param>
/// <param name="Temp">摄氏温度或设备返回的不可用标记。</param>
public record Card(string Name, double? Load, double Used, double Total, string Temp);
