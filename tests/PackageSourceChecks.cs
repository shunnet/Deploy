using System.IO.Compression;
using Snet.Deploy;

/// <summary>用临时项目和 ZIP 验证工作台的后台检查、文件恢复和共享来源重新定位。</summary>
internal static class PackageSourceChecks
{
    /// <summary>不构建项目、不接触真实服务器，验证来源状态与服务器授权相互独立。</summary>
    /// <param name="root">测试进程拥有的临时目录。</param>
    /// <param name="check">记录通过的断言。</param>
    /// <param name="reject">校验错误时必须拒绝保存的断言。</param>
    public static void Run(string root, Action<bool, string> check, Action<Action, string> reject)
    {
        string path = Path.Combine(root, "Probe.csproj");
        var package = PackageProfile.From(new Target
        {
            Source = path, Entry = "Probe.dll", Net = 11, EnvironmentLines = "MODE=test",
            Arguments = "--verbose", HealthUrl = "http://127.0.0.1:7801/health", ListenUrl = "http://0.0.0.0:7801"
        }, "Probe");
        var probe = new PackageSourceProbe(package);
        var token = CancellationToken.None;
        check(probe.Inspect(token) is { Problem.Length: > 0, Version: "" } && probe.Inspect(token) == null,
            "Missing source reports once without changing the profile");
        File.WriteAllText(path, "<Example/>");
        check(probe.Inspect(token) is { Problem.Length: > 0 } && probe.Inspect(token) == null,
            "Wrong XML root fails and an unchanged invalid file is not parsed again");
        File.WriteAllText(path, "<Project><PropertyGroup><Version>7.8.9</Version></PropertyGroup></Project>");
        check(probe.Inspect(token) is { Problem: "", Version: "7.8.9" } && probe.Inspect(token) == null,
            "Restoring a project clears the warning and refreshes the version");
        File.Delete(path);
        check(probe.Inspect(token) is { Problem.Length: > 0, Version: "" },
            "Losing a previously valid source clears the stale version hint");
        try
        {
            probe.Inspect(new CancellationToken(true));
            throw new InvalidOperationException("Cancelled source check continued");
        }
        catch (OperationCanceledException) { check(true, "Cancellation stops source monitoring"); }

        var fixedPackage = package with { Settings = package.Settings with { ReleaseVersion = "1.2.3" } };
        var fixedProbe = new PackageSourceProbe(fixedPackage);
        string archive = Path.Combine(root, "relocated.zip");
        File.WriteAllText(archive, "damaged");
        reject(() => fixedProbe.Relocate(archive, token), "Invalid replacement ZIP is rejected");
        File.Delete(archive);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            zip.CreateEntry("Probe.dll");
            using var stream = new StreamWriter(zip.CreateEntry("Probe.runtimeconfig.json").Open());
            stream.Write("""{"runtimeOptions":{"tfm":"net11.0"}}""");
        }
        var updated = fixedProbe.Relocate(archive, token);
        check(updated.Id == fixedPackage.Id && updated.Name == fixedPackage.Name &&
            updated.Settings == (fixedPackage.Settings with { Source = archive }) && fixedPackage.Settings.Source == path,
            "Relocation changes only Source and preserves fixed version, environment, startup and service settings");
        var other = PackageProfile.From(new Target { Source = "other.csproj", Entry = "Example.dll" }, "Other");
        var first = fixedPackage.Bind(new Target { PackageIds = [other.Id, package.Id], Approved = true, Pin = "test-pin" });
        var second = other.Bind(new Target { PackageIds = [package.Id, other.Id] });
        var rebound = MainWindowModel.RebindPackages([first, second], [fixedPackage, other], [updated, other]);
        check(rebound[0].Source == archive && rebound[0].ActivePackageId == package.Id && rebound[0].Approved &&
            rebound[0].Pin == first.Pin && rebound[0].PackageIds.SequenceEqual(first.PackageIds) &&
            rebound[1].ActivePackageId == other.Id && !rebound[1].Approved && rebound[1].PackageIds.SequenceEqual(second.PackageIds),
            "Shared repair keeps independent active services, assignment order and trust");
        var zipProbe = new PackageSourceProbe(updated);
        check(zipProbe.Inspect(token) is { Problem: "", Version: "" } && updated.Version == "1.2.3",
            "A fixed version still gets a source check without overwriting its label");
        using (File.Open(archive, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            reject(() => fixedProbe.Relocate(archive, token), "Locked replacement cannot overwrite settings");
        check(fixedProbe.Relocate(archive, token).Id == fixedPackage.Id, "A released file lock can be retried");
    }
}
