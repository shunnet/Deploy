namespace Snet.Deploy;

/// <summary>文件页一次读取的远程目录及其可用空间。</summary>
/// <param name="Path">规范化后的 Ubuntu 绝对目录。</param>
/// <param name="Entries">包含隐藏条目且排除当前和父目录占位符的列表。</param>
/// <param name="FreeBytes">当前用户可用的字节数，服务器未提供统计信息时为空。</param>
internal sealed record RemoteListing(string Path, RemoteEntry[] Entries, long? FreeBytes);
