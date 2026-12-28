namespace Snet.Deploy;

/// <summary>部署目录中的一个版本槽位。目录和版本号可独立缺失。</summary>
/// <param name="IsCurrent">是否为当前链接，另一条为上一次部署。</param>
/// <param name="Path">服务的相对发布目录，没有记录时为空。</param>
/// <param name="Version">版本文件中的原始标识，旧包可能没有标识。</param>
internal sealed record ReleaseRecord(bool IsCurrent, string Path, string Version)
{
    /// <summary>版本角色，与服务是否正在运行无关。</summary>
    public string Label => IsCurrent ? Translate("当前版本", "Current release") : Translate("上一版本", "Previous release");

    /// <summary>是否有实际的版本目录。</summary>
    public bool HasRelease => Path.Length > 0;

    /// <summary>区分没有目录和旧包没有版本号两种情况。</summary>
    public string Number => !HasRelease ? Translate("暂无记录", "No release")
        : Version.Length == 0 ? Translate("版本号未知", "Unknown version") : Version;

    /// <summary>当前版本或上一版本的可复制说明。</summary>
    public string Description => $"{Label}  ·  {Number}" + (HasRelease ? "\n" + Path : "");

    /// <summary>按版本脚本的固定四行协议读取两对路径和版本号。</summary>
    /// <param name="output">版本脚本的完整输出。</param>
    /// <returns>依次为当前版本和上一版本。</returns>
    public static ReleaseRecord[] Parse(string output)
    {
        var rows = output.ReplaceLineEndings("\n").Split('\n');
        if (rows.Length != 4)
            throw new InvalidDataException(Translate("版本记录格式异常", "Invalid release information"));
        string Read(int index) => rows[index] == "-" ? "" : rows[index];
        return [new(true, Read(0), Read(1)), new(false, Read(2), Read(3))];
    }
}
