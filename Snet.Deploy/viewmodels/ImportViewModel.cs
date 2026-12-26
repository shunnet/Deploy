using System.Collections.ObjectModel;

namespace Snet.Deploy;

/// <summary>导入自检不执行上传或项目构建，关闭窗口时取消检查。</summary>
internal sealed class ImportViewModel(List<Target> records, List<Target> knownServers, List<PackageProfile>? profiles = null, List<PackageProfile>? existing = null) : BindNotify, IDisposable
{
    readonly CancellationTokenSource session = new();

    /// <summary>逐条追加自检结论。</summary>
    public ObservableCollection<ImportRowViewModel> Rows { get; } = [];

    /// <summary>全部检查完成才可提交。</summary>
    public bool Completed
    {
        get => GetProperty(() => Completed);
        private set => SetProperty(() => Completed, value);
    }

    /// <summary>检查配置冲突、来源、主机指纹与权限。</summary>
    public async Task CheckAsync()
    {
        var token = session.Token;
        var seen = knownServers.ToList();
        foreach (var record in records)
        {
            if (token.IsCancellationRequested)
                return;
            try
            {
                record.Validate();
                if (profiles != null)
                    PackageCatalog.Materialize([.. seen, record], [.. existing ?? [], .. profiles]);
                else if (seen.Any(record.Overlaps))
                    throw new InvalidDataException(Translate("服务或目录冲突", "Service or path conflict"));
                var report = new List<string>();
                bool passed = true;
                var known = knownServers.FirstOrDefault(x => x.Approved && x.SameHost(record) && x.User == record.User && x.Pin != "");
                var targets = profiles == null ? [record] : PackageCatalog.Resolve(record, profiles).Select(p => p.Bind(record)).ToArray();
                foreach (var target in targets)
                {
                    token.ThrowIfCancellationRequested();
                    report.Add(target.Unit);
                    try
                    {
                        await Task.Run(target.CheckSource, token);
                        report.Add(Translate("本地检查通过", "Local check passed"));
                    }
                    catch (Exception error) { passed = false; report.Add(error.Message); }
                    if (known == null)
                        continue;
                    try
                    {
                        using var remote = new Remote(target with
                        {
                            Pin = known.Pin, Key = known.Key, Secret = known.Secret, SudoPassword = known.SudoPassword
                        });
                        var missing = (await remote.DetectAsync(token)).Missing(target.Net, false);
                        if (missing != "")
                            throw new InvalidDataException(Translate("请测试连接并安装 ", "Test connection to install ") + missing);
                        report.Add(await remote.ApplyAsync("check", Guid.NewGuid().ToString("N"), token));
                    }
                    catch (Exception error) { passed = false; report.Add(error.Message); }
                }
                if (known == null)
                {
                    passed = false;
                    using var remote = new Remote(record);
                    try { report.Add(Translate("待核对 SHA256:", "Verify SHA256:") + await remote.ProbeAsync(token)); }
                    catch (Exception error) { report.Add(error.Message); }
                }
                token.ThrowIfCancellationRequested();
                seen.Add(record);
                record.Report = string.Join("   ·   ", report);
                Rows.Add(new ImportRowViewModel(record, record.Report, true, passed));
            }
            catch (Exception) when (token.IsCancellationRequested) { return; }
            catch (Exception error) { Rows.Add(new ImportRowViewModel(record, error.Message, false, false)); }
        }
        Completed = Rows.Any(row => row.Allowed);
    }

    /// <summary>取消当前连接并停止后续自检。</summary>
    public void Dispose()
    {
        session.Cancel();
        session.Dispose();
    }
}
