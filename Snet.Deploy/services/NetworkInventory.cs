using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Snet.Deploy;

/// <summary>按接口名称合并 Linux 运行态与 Netplan 配置，缺少可信写入条件时仅允许查看。</summary>
internal static class NetworkInventory
{
    private static readonly JsonDocumentOptions options = new() { AllowDuplicateProperties = false, MaxDepth = 12 };

    /// <summary>读取内核地址，并在管理地址唯一且持久配置可验证时开放编辑。</summary>
    /// <param name="liveJson">无须提权的网卡采集脚本输出。</param>
    /// <param name="netplanJson">只读 Netplan 检查输出，无法获取时为空。</param>
    /// <returns>包含运行快照和持久地址的网卡清单。</returns>
    public static NetworkSnapshot Parse(string liveJson, string? netplanJson)
    {
        NetworkSnapshot live;
        try
        {
            using var document = JsonDocument.Parse(liveJson, options);
            var root = document.RootElement;
            var adapters = root.GetProperty("adapters").EnumerateArray().Select(ReadAdapter).ToArray();
            if (adapters.Length == 0 || adapters.DistinctBy(item => item.Name).Count() != adapters.Length)
                throw new FormatException();
            string bootId = root.TryGetProperty("bootId", out var boot) && Guid.TryParseExact(boot.GetString(), "D", out var id) &&
                id != Guid.Empty ? id.ToString("D") : "";
            string ssh = "";
            if (root.TryGetProperty("sshAddress", out var address) && address.ValueKind == JsonValueKind.String &&
                IPAddress.TryParse(address.GetString(), out var ip))
            {
                if (ip.IsIPv4MappedToIPv6)
                    ip = ip.MapToIPv4();
                string host = ip.ToString().Split('%')[0];
                if (adapters.Count(item => item.Addresses.Any(cidr => cidr.StartsWith(host + "/", StringComparison.Ordinal))) == 1)
                    ssh = host;
            }
            live = new("", ssh, adapters, bootId);
        }
        catch (Exception error) when (InvalidSample(error))
        {
            // 不把命令输出、配置内容或外部异常回显到日志。
            throw new InvalidDataException(Translate("网卡运行信息不完整，请重新读取。", "Incomplete network data. Refresh to retry."));
        }
        if (string.IsNullOrWhiteSpace(netplanJson))
            return ReadOnly(live, "permission");
        try
        {
            using var document = JsonDocument.Parse(netplanJson, options);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var issue))
                return ReadOnly(live, issue.GetString() switch
                {
                    "permission" or "timeout" or "missing_yaml" or "missing_netplan" or "invalid_config" or "busy" => issue.GetString()!,
                    _ => "read_failed"
                });
            string revision = root.GetProperty("revision").GetString() ?? "";
            var definitions = root.GetProperty("interfaces");
            if (revision.Length != 64 || !revision.All(char.IsAsciiHexDigitLower) || definitions.ValueKind != JsonValueKind.Object)
                return ReadOnly(live, "invalid_config");
            var merged = live.Adapters.Select(item => Merge(item, definitions, live.SshAddress != "")).ToArray();
            return live with { Revision = revision, Adapters = merged };
        }
        catch (Exception error) when (InvalidSample(error))
        {
            return ReadOnly(live, "invalid_config");
        }
    }

    /// <summary>识别字段缺失、类型不符和地址格式异常，不掩盖进程或资源错误。</summary>
    /// <param name="error">读取或解析数据时的异常。</param>
    /// <returns>可作为无效采集数据处理时为真。</returns>
    private static bool InvalidSample(Exception error) =>
        error is JsonException or InvalidOperationException or FormatException or KeyNotFoundException;

    /// <summary>持久配置不可用时保留所有运行信息，不信任脚本返回的任意文本。</summary>
    /// <param name="live">尚未合并配置的运行快照。</param>
    /// <param name="reason">经过筛选的原因代码。</param>
    /// <returns>只读网卡清单。</returns>
    private static NetworkSnapshot ReadOnly(NetworkSnapshot live, string reason) =>
        live with { Adapters = live.Adapters.Select(item => item with { Reason = reason }).ToArray() };

    /// <summary>解析单个接口的实际地址和链路状态，运行态数据本身不授予编辑权限。</summary>
    /// <param name="adapter">网卡脚本的一条记录。</param>
    /// <returns>尚未合并配置的只读网卡。</returns>
    private static NetworkAdapterInfo ReadAdapter(JsonElement adapter)
    {
        string name = adapter.GetProperty("name").GetString() ?? "";
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw new FormatException();
        return new(name, adapter.GetProperty("kind").GetString() ?? "other", adapter.GetProperty("connected").GetBoolean(),
            adapter.GetProperty("mac").GetString() ?? "", Math.Max(0, adapter.GetProperty("speedMbps").GetInt32()),
            adapter.GetProperty("dhcp4").Deserialize<bool?>(), adapter.GetProperty("gateway").GetString() ?? "",
            ReadAddresses(adapter.GetProperty("dns"), false), ReadAddresses(adapter.GetProperty("addresses"), true), [], false, "unmanaged");
    }

    /// <summary>验证地址族和前缀长度，统一缩写后按首次出现顺序去重。</summary>
    /// <param name="values">接口 DNS 或地址清单。</param>
    /// <param name="cidr">是否需要子网前缀。</param>
    /// <returns>规范化的地址列表。</returns>
    private static string[] ReadAddresses(JsonElement values, bool cidr)
    {
        return values.EnumerateArray().Select(value =>
        {
            string address = value.GetString() ?? "";
            int slash = address.IndexOf('/');
            if (cidr != (slash >= 0) || !IPAddress.TryParse(cidr ? address[..slash] : address, out var ip))
                throw new FormatException();
            if (!cidr)
                return ip.ToString();
            if (!int.TryParse(address.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int prefix) ||
                prefix > (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128))
                throw new FormatException();
            return $"{ip}/{prefix}";
        }).Distinct().ToArray();
    }

    /// <summary>保留实时地址，单列配置中暂时未生效的静态地址。运行网关优先，DHCP 开关以配置为准。</summary>
    /// <param name="item">内核报告的运行信息。</param>
    /// <param name="definitions">按真实接口名索引的持久配置。</param>
    /// <param name="sshKnown">是否已识别唯一的 SSH 所在接口。</param>
    /// <returns>带配置来源及可编辑状态的网卡。</returns>
    private static NetworkAdapterInfo Merge(NetworkAdapterInfo item, JsonElement definitions, bool sshKnown)
    {
        if (!definitions.TryGetProperty(item.Name, out var config))
            return item;
        bool editable = config.GetProperty("editable").GetBoolean() && item.Kind != "loopback" && sshKnown;
        string reason = config.GetProperty("reason").GetString() switch
        {
            "virtual" or "ambiguous" or "managed" or "pending" => config.GetProperty("reason").GetString()!,
            _ => "unmanaged"
        };
        return item with
        {
            Dhcp4 = config.GetProperty("dhcp4").Deserialize<bool?>() ?? item.Dhcp4,
            Gateway = item.Gateway.Length > 0 ? item.Gateway : config.GetProperty("gateway").GetString() ?? "",
            Dns = item.Dns.Union(ReadAddresses(config.GetProperty("dns"), false)).ToArray(),
            ConfiguredAddresses = ReadAddresses(config.GetProperty("addresses"), true),
            ProtectedAddresses = config.TryGetProperty("protectedAddresses", out var managed) ? ReadAddresses(managed, true) : [],
            Editable = editable,
            Reason = editable ? "" : !sshKnown ? "ssh" : reason
        };
    }

    /// <summary>按当前界面语言说明只读原因，未知的远端文本不直接展示。</summary>
    /// <param name="reason">快照中的受限原因代码。</param>
    /// <returns>给用户显示的简短提示。</returns>
    public static string DescribeReason(string reason) => reason switch
    {
        "" => "",
        "ssh" => Translate("无法唯一识别当前 SSH 地址，仅可查看。", "Cannot identify the SSH address. View only."),
        "permission" => Translate("无法读取 Netplan，请检查 sudo 权限。", "Cannot read Netplan. Check sudo access."),
        "timeout" => Translate("读取 Netplan 超时，仅显示运行信息。请刷新重试。", "Netplan read timed out. Showing live data only. Refresh to retry."),
        "missing_yaml" => Translate("缺少 Python YAML 支持，仅可查看。", "Python YAML support is missing. View only."),
        "missing_netplan" => Translate("未找到 Netplan，仅可查看。", "Netplan was not found. View only."),
        "invalid_config" => Translate("网卡配置无法安全解析，仅可查看。", "Cannot safely parse the network configuration. View only."),
        "busy" or "pending" => Translate("网络配置正在变更，请稍后刷新。", "A network change is pending. Refresh later."),
        "virtual" => Translate("虚拟或从属网卡仅可查看。", "Virtual or subordinate interfaces are read-only."),
        "ambiguous" => Translate("无法唯一匹配网卡配置，仅可查看。", "No unique interface configuration. View only."),
        "managed" => Translate("此网卡由外部管理或使用复杂配置，仅可查看。", "Externally managed or complex configuration. View only."),
        "unmanaged" => Translate("此网卡没有可编辑的 Netplan 配置。", "No editable Netplan configuration for this interface."),
        _ => Translate("读取持久配置失败，仅显示运行信息。", "Configuration unavailable. Showing live data only.")
    };
}
