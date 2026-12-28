namespace Snet.Deploy;

/// <summary>一次网络设置读取的完整结果，不保存 SSH 客户端地址或登录凭据。</summary>
/// <param name="Revision">持久配置的版本标识，读取失败时为空。</param>
/// <param name="SshAddress">服务器接收当前 SSH 连接的本地地址，不包含端口或前缀。</param>
/// <param name="Adapters">运行中的全部接口，包括未连接、无地址及虚拟接口。</param>
/// <param name="BootId">本次系统启动的唯一标识，缺失时不推断发生过重启。</param>
internal sealed record NetworkSnapshot(string Revision, string SshAddress, NetworkAdapterInfo[] Adapters, string BootId = "");
