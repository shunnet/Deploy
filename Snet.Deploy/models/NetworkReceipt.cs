using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Snet.Deploy;

/// <summary>上次变更的复核依据，按主机指纹和接口隔离，永不作为写入网络的输入。</summary>
/// <param name="BootId">变更时的系统启动标识。</param>
/// <param name="Expected">变更后应保留的固定 IPv4 地址集合。</param>
/// <param name="Removed">不应继续存在的原地址，新增时为空。</param>
internal sealed record NetworkReceipt(string BootId, string[] Expected, string Removed)
{
    /// <summary>使用本地散列文件名，避免将服务器提供的网卡名直接作为文件路径。</summary>
    /// <param name="root">客户端配置目录。</param>
    /// <param name="target">经过指纹验证的主机。</param>
    /// <param name="adapter">待复核的接口。</param>
    /// <returns>不参与导出和配置导入的本地复核路径。</returns>
    internal static string FilePath(string root, Target target, NetworkAdapterInfo adapter)
    {
        string key = $"{target.Pin}\n{target.Host}\n{target.Port}\n{adapter.Name}\n{adapter.Mac}";
        return Path.Combine(root, "network", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json");
    }

    /// <summary>提交后原子替换该接口的上次复核依据。</summary>
    /// <param name="path">由主机和网卡确定的本机路径。</param>
    /// <returns>写入和替换完成任务。</returns>
    internal async Task SaveAsync(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(this)).ConfigureAwait(false);
            File.Move(temp, path, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>仅比较明确的启动标识与服务器实际返回的配置，不主动触发重启。</summary>
    /// <param name="bootId">本次读取的启动标识。</param>
    /// <param name="adapter">本次读取的运行与持久地址。</param>
    /// <returns>已复核、待重启或不一致的本地化说明。</returns>
    public string Verify(string bootId, NetworkAdapterInfo adapter)
    {
        if (!adapter.Editable || Expected == null || Removed == null)
            return Translate("无法核实已保存的网络配置。", "Cannot verify the saved configuration.");
        if (!Expected.All(ip => adapter.ConfiguredAddresses.Contains(ip) && adapter.Addresses.Contains(ip)) ||
            Removed.Length > 0 && (adapter.ConfiguredAddresses.Contains(Removed) || adapter.Addresses.Contains(Removed)))
            return Translate("固定地址与上次变更不一致，请核对运行和保存状态。", "Addresses differ from the last change. Review live and saved addresses.");
        if (string.IsNullOrEmpty(bootId) || string.IsNullOrEmpty(BootId))
            return Translate("地址已核对，未取得启动标识，无法判断是否重启。", "Verified addresses. Boot ID unavailable.");
        return bootId == BootId
            ? Translate("运行地址与配置已核对，重启后再次打开设置可复核。", "Live and saved addresses verified. Reopen after reboot to check again.")
            : Translate("已在重启后复核运行地址与持久配置。", "Live and saved addresses verified after reboot.");
    }
}
