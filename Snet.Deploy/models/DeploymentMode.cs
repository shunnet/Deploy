namespace Snet.Deploy;

/// <summary>只决定发布包的传输方式，各模式共用原有服务切换与回滚流程。</summary>
public enum DeploymentMode
{
    /// <summary>比较内容，仅在增量包确实更小时使用增量。</summary>
    Auto,

    /// <summary>不比较服务器文件，直接上传完整 ZIP。</summary>
    Full,

    /// <summary>仅传输新增和变化的内容，复用前重新校验服务端文件。</summary>
    Incremental
}
