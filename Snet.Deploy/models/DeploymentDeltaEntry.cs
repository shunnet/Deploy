namespace Snet.Deploy;

/// <summary>增量包还原清单中的一项，清单摘要通过独立命令传递。</summary>
/// <param name="Path">完整 ZIP 中的原始相对路径，目录以斜杠结尾。</param>
/// <param name="Bytes">还原时必须核对的未压缩大小。</param>
/// <param name="Hash">普通文件的 SHA-256，目录为空字符串。</param>
/// <param name="Reuse">从当前版本读取已验证的文件，其余普通文件取自增量包。</param>
internal sealed record DeploymentDeltaEntry(string Path, long Bytes, string Hash, bool Reuse);
