namespace Snet.Deploy;

/// <summary>项目与分组路径共同标识一个节点，项目名不作为路径拼接。</summary>
/// <param name="Project">部署项目名称。</param>
/// <param name="Path">相对分组路径，为空时表示项目根节点。</param>
public sealed record ServerGroupPath(string Project, string Path);
