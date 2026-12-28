using Renci.SshNet;
using Renci.SshNet.Common;

namespace Snet.Deploy;

/// <summary>对已核对的服务器顺序执行同一批队列项，按需建立一次 SFTP 会话，失联后不自动重连。</summary>
/// <param name="target">工作台选定的服务器。</param>
internal sealed class FileTransfer(Target target) : IDisposable, IAsyncDisposable
{
    private readonly Target server = target with { };
    private readonly object gate = new();
    private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? active;
    private Remote? remote;
    private SftpClient? client;
    private bool disposed;

    /// <summary>握手、认证失败或正在使用的通道断开后为真，普通文件错误和主动取消不影响连接判定。</summary>
    public bool ConnectionLost { get; private set; }

    /// <summary>上传本机文件或完整文件夹，保留顶层文件夹、相对层级与空目录。</summary>
    /// <param name="localPath">选择的本机绝对路径。</param>
    /// <param name="remoteDirectory">接收文件或顶层文件夹的 Ubuntu 目录。</param>
    /// <param name="options">进度、暂停、校验与同名处理约定。</param>
    /// <param name="token">中断连接、预检和传输的令牌。</param>
    /// <returns>已提交和跳过的文件数，以及文件夹传输摘要。</returns>
    public Task<TransferResult> UploadAsync(string localPath, string remoteDirectory, TransferOptions options, CancellationToken token) =>
        RunAsync(localPath, remoteDirectory, true, options, token);

    /// <summary>下载指定远端普通文件至用户选择的本机目录。</summary>
    /// <param name="remotePath">文件在 Ubuntu 上的绝对路径。</param>
    /// <param name="localDirectory">本机保存文件的现有目录。</param>
    /// <param name="options">进度、暂停、校验与同名处理约定。</param>
    /// <param name="token">中断连接、预检和传输的令牌。</param>
    /// <returns>下载或跳过的文件数，以及本机目标名称摘要。</returns>
    public Task<TransferResult> DownloadAsync(string remotePath, string localDirectory, TransferOptions options, CancellationToken token) =>
        RunAsync(remotePath, localDirectory, false, options, token);

    /// <summary>把本机枚举和同步的 SFTP 操作留在后台，同一会话只允许一个活动项。</summary>
    /// <param name="source">发送端文件或文件夹。</param>
    /// <param name="destination">接收端目录。</param>
    /// <param name="upload">为真时上传，否则下载。</param>
    /// <param name="options">仅作用于当前条目的传输约定。</param>
    /// <param name="token">上层队列传入的取消令牌。</param>
    /// <returns>当前条目的处理结果。</returns>
    private Task<TransferResult> RunAsync(string source, string destination, bool upload, TransferOptions options, CancellationToken token) =>
        Task.Run(async () =>
        {
            using var item = CancellationTokenSource.CreateLinkedTokenSource(token);
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (active != null)
                    throw new InvalidOperationException(Translate("请等待当前传输结束。", "Wait for the current transfer to finish."));
                active = item;
            }
            try
            {
                server.RequireVerifiedConnection();
                var path = upload ? TransferStore.LocalPath(source) : RemotePath.Normalize(source);
                var folder = upload ? RemotePath.Normalize(destination) : TransferStore.LocalPath(destination);
                if (upload)
                {
                    TransferStore.RejectLinks(path);
                    if (Path.GetFileName(path).Length == 0)
                        throw new InvalidDataException(Translate("请选择文件夹，不能上传整个驱动器。", "Select a folder, not an entire drive."));
                }
                // 恢复未开传的排队项也会开启 SHA256，不允许将已选的校验降级。
                if (options.Checkpoint is { } saved && (saved.Download == upload || saved.Verify && !options.Verify ||
                    saved.Source != path || saved.Destination != folder || saved.Folder != (upload && Directory.Exists(path))))
                    throw new InvalidDataException(Translate("续传来源、方向或目标已变化。", "The transfer source, direction or destination changed."));
                var store = new TransferStore(await ConnectAsync(item.Token), remote);
                var batch = upload ? new TransferBatch(new(), store, options) : new TransferBatch(store, new(), options);
                return await batch.RunAsync(path, folder, item.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && !item.IsCancellationRequested)
            {
                if (client is { IsConnected: false } || ex is SshConnectionException)
                    ConnectionLost = true;
                throw;
            }
            finally
            {
                bool close;
                lock (gate)
                {
                    active = null;
                    close = disposed;
                }
                if (close)
                    Close();
            }
        }, token);

    /// <summary>复用已连接的通道。仅首次连接失败时标记握手或认证错误，避免误判普通读写权限错误。</summary>
    /// <param name="token">连接阶段的取消令牌。</param>
    /// <returns>由本批传输对象拥有的 SFTP 通道。</returns>
    private async Task<SftpClient> ConnectAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ConnectionLost || client is { IsConnected: false })
            throw new IOException(Translate("SFTP 已断开，请重新测试 SSH。", "SFTP disconnected. Test SSH again."));
        if (client != null)
            return client;
        var session = new Remote(server);
        try
        {
            client = await session.OpenSftpAsync(token);
            remote = session;
            return client;
        }
        catch (Exception ex)
        {
            ConnectionLost = !token.IsCancellationRequested && ex is not (OperationCanceledException or
                UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException or SftpPermissionDeniedException);
            session.Dispose();
            throw;
        }
    }

    /// <summary>请求停止当前条目，允许它清理临时文件后再释放 SFTP 通道；无活动条目时直接释放。</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            if (active != null)
            {
                active.Cancel();
                return;
            }
        }
        Close();
    }

    /// <summary>在后台关闭 SSH.NET 同步资源，等待正在执行的条目完成清理。</summary>
    /// <returns>所有连接和凭据资源释放完成的任务。</returns>
    public async ValueTask DisposeAsync()
    {
        await Task.Run(Dispose).ConfigureAwait(false);
        await closed.Task.ConfigureAwait(false);
    }

    /// <summary>由最后退出的条目或空闲会话的释放者关闭唯一连接。</summary>
    private void Close()
    {
        try { remote?.Dispose(); }
        finally { closed.TrySetResult(); }
    }
}
