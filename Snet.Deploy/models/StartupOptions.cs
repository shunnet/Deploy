namespace Snet.Deploy;

/// <summary>由 Snet 注入容器提供的启动参数。</summary>
/// <param name="Preview">是否使用离线模拟数据。</param>
/// <param name="Smoke">是否在演示模式中验证交互。</param>
/// <param name="Arguments">进程入口参数。</param>
public sealed record StartupOptions(bool Preview, bool Smoke, string[] Arguments);
