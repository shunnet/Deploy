namespace Snet.Deploy;

/// <summary>文件页一次读取的远程目录及其可用空间。</summary>
/// <param name="Path">规范化后的 Ubuntu 绝对目录。</param>
/// <param name="Entries">包含隐藏条目且排除当前和父目录占位符的列表。</param>
/// <param name="FreeBytes">当前用户可用的字节数，服务器未提供统计信息时为空。</param>
internal sealed record RemoteListing(string Path, RemoteEntry[] Entries, long? FreeBytes)
{
    /// <summary>按原顺序筛选目录快照，不访问界面属性，也不展开隐藏条目。</summary>
    /// <param name="query">已冻结的搜索词。</param>
    /// <param name="token">更改搜索或离开页面时取消。</param>
    /// <returns>可直接替换虚拟列表数据源的条目数组。</returns>
    public RemoteEntry[] Filter(string query, CancellationToken token)
    {
        var matches = new List<RemoteEntry>();
        foreach (var item in Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!item.Name.StartsWith('.') && item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                matches.Add(item);
        }
        return matches.ToArray();
    }
}
