namespace Snet.Deploy;

/// <summary>一个部署包的持久阶段。正在应用也表示客户端未能确认远端结果。</summary>
internal enum ReleaseStep
{
    /// <summary>已预约，尚未构建。</summary>
    Queued,
    /// <summary>已确认发布产物，尚未开始写入远端。</summary>
    Prepared,
    /// <summary>上传或安装已开始，必须先对账再重试。</summary>
    Applying,
    /// <summary>预检或构建失败，尚未更改服务。</summary>
    Failed,
    /// <summary>远端已成功完成发布和验证。</summary>
    Completed
}
