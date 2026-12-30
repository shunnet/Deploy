using System.Text.Json;

namespace Snet.Deploy;

/// <summary>仅保存当前设备的服务器列表视图偏好，不与服务器配置或交换文件混用。</summary>
/// <param name="Tree">使用树形列表。</param>
/// <param name="Collapsed">已折叠的项目和分组。</param>
internal sealed record ServerViewPreferences(bool Tree, ServerGroupPath[] Collapsed)
{
    /// <summary>异步读取列表偏好。首次启动沿用原有分页布局。</summary>
    /// <param name="file">配置路径。</param>
    /// <param name="token">关闭窗口时取消读取。</param>
    /// <returns>已校验的展开状态。</returns>
    internal static async Task<ServerViewPreferences> LoadAsync(string file, CancellationToken token)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        if (!File.Exists(file))
            return new(false, []);
        await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, true);
        if (input.Length > 8 * 1024 * 1024)
            throw new InvalidDataException(Translate("列表视图偏好文件过大。", "Server view settings file is too large."));
        var view = await JsonSerializer.DeserializeAsync<ServerViewPreferences>(input, cancellationToken: token).ConfigureAwait(false);
        if (view?.Collapsed is not { Length: <= 30000 } ||
            view.Collapsed.Any(entry => entry?.Path == null || string.IsNullOrWhiteSpace(entry.Project)))
            throw new InvalidDataException(Translate("无效的列表视图偏好。", "Invalid server view settings."));
        return view;
    }

    /// <summary>同目录临时写入后原子替换，避免关闭时中断产生半个 JSON 文件。</summary>
    /// <param name="file">列表偏好文件路径。</param>
    /// <param name="token">提交前可取消。</param>
    /// <returns>文件写入任务。</returns>
    internal async Task SaveAsync(string file, CancellationToken token)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                await JsonSerializer.SerializeAsync(output, this, cancellationToken: token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, file, true);
        }
        finally { File.Delete(temporary); }
    }
}
