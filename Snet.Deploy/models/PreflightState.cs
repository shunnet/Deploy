namespace Snet.Deploy;

/// <summary>区分客户端的预检提示与原始诊断，避免切换语言时解释用户或远端返回的字符串。</summary>
internal enum PreflightState
{
    /// <summary>尚未执行预检。</summary>
    Pending,
    /// <summary>已开始预检，尚未取得结果。</summary>
    Checking,
    /// <summary>用户请求取消预检。</summary>
    Cancelled,
    /// <summary>保留原始的导入结果、错误或逐包报告。</summary>
    Reported
}
