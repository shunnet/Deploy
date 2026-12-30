namespace Snet.Deploy;

/// <summary>运维任务标识，持久化方案中保持原有编号。</summary>
internal enum MaintenanceTask
{
    SystemInfo, Dotnet, Gpu, Disk, Resources, Versions, ServiceStatus, Start, Stop, Restart, Diagnostics, Logs, QuickCommand
}
