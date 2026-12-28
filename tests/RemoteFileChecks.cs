using System.Text;
using Snet.Deploy;

/// <summary>离线验证文件页的连接门槛、Ubuntu 路径约束及删除脚本参数，始终不发起 SSH 连接。</summary>
internal static class RemoteFileChecks
{
    /// <summary>检查普通路径、隐含跳转、关键目录保护、取消和递归删除开关。</summary>
    public static void Run()
    {
        var target = new Target { Host = "preview.invalid", User = "deploy", SshVerified = true, Approved = true, Pin = "test" };
        foreach (var invalid in new[] { target with { SshVerified = false }, target with { Approved = false },
            target with { Pin = "" }, target with { User = "root" } })
            Reject(() => { using var session = new RemoteFiles(invalid); }, "verification gate");

        using var files = new RemoteFiles(target);
        Require(!files.IsConnected, "opening the page does not imply an SFTP connection");
        var cancelled = files.OpenAsync(new CancellationToken(true));
        Require(cancelled.IsCanceled && !files.IsConnected, "cancel before connecting");
        var stopped = new CancellationToken(true);
        Require(files.ListAsync("/tmp", stopped).IsCanceled && files.HasEntriesAsync("/tmp", stopped).IsCanceled &&
            files.MeasureAsync(new TransferCheckpoint(), stopped).IsCanceled, "cancel before listing and recovery I/O");
        CheckListingOrder();
        CheckInstallers();
        files.Dispose();
        var closed = files.OpenAsync(CancellationToken.None);
        Require(closed.Exception?.InnerException is ObjectDisposedException, "disposed session stays closed");

        Require(RemotePath.Normalize("//home//部署 用户/资料/") == "/home/部署 用户/资料", "absolute path normalization");
        Require(RemotePath.Parent("/") == "/" && RemotePath.Parent("/home") == "/" &&
            RemotePath.Parent("/home/部署 用户/.config") == "/home/部署 用户", "root boundary");
        Require(RemotePath.Child("/", "tmp") == "/tmp" &&
            RemotePath.Child("/tmp/", ".配置 🍀") == "/tmp/.配置 🍀", "hidden Unicode folder");
        Require(RemotePath.ListedPath("/tmp/", "测试", "/tmp/测试") == "/tmp/测试", "directory listing");
        Reject(() => RemotePath.ListedPath("/tmp/", "test", "/tmp/link/test"), "redirected directory");
        Reject(() => RemotePath.ListedPath("/tmp/", "test", "/tmp-other/test"), "unrelated prefix");
        foreach (string name in new[] { "", " ", ".", "..", "/etc", @"..\other", "../file", "a/b", "a\0b", "a\nb", "\uD800", new string('测', 86) })
            Reject(() => RemotePath.Child("/home/deploy", name), "invalid child");
        foreach (string path in new[] { "", "~", "relative", "C:\\local", "/tmp/../etc", "/tmp/./d", "/tmp/\tname", "/" + string.Join('/', Enumerable.Repeat(new string('a', 255), 16)) })
        {
            Reject(() => RemotePath.Normalize(path), "unsafe path");
            Require(!RemotePath.CanModify(path), "invalid path write");
        }
        foreach (string path in new[] { "/", "//", "/opt", "/home/deploy/", "/etc/passwd", "/proc/self/fd", "/usr/bin/tool", "/boot/config", "/dev/null", "/var/log/test", "/var/www" })
        {
            Require(!RemotePath.CanModify(path), "system folder protection");
            Reject(() => RemoteFiles.DeleteCommand(path, true, true), "protected removal");
        }
        foreach (string path in new[] { "/home/部署 用户/文档", "/var/www/site", "/tmp/test", "/opt/project", "/srv/project", "/data/site", "/etc-other/test" })
            Require(RemotePath.CanModify(path), "custom writable path");

        using var folders = new RemoteFiles(target with { Folder = "/opt/snet/app", SudoPassword = "test-only-secret" });
        using var connection = new Remote(target);
        const string child = "/opt/snet/中文 空格 ' 资料";
        Require(folders.CanAssistCreation(child) && folders.CanAssistCreation("/opt/snet/app/data"), "deployment directory creation scope");
        foreach (var other in new[] { "/opt", "/opt/snet", "/opt/snet-other/new", "/opt/snet/other/new", "/home/deploy/private", "/etc/config", "/tmp/test", "/opt/snet/../other" })
            Reject(() => folders.CreateCommand(other, connection), "outside assisted directory scope");
        var create = Decode(folders.CreateCommand(child, connection));
        Require(create.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(child))) && !create.Contains(child) &&
            !create.Contains("test-only-secret") && create.Contains("os.O_NOFOLLOW") && create.Contains("os.mkdir(name,") &&
            create.Contains("os.fchown(created, uid, gid)") && !create.Contains("os.makedirs("), "exclusive creation and fixed ownership");
        Console.WriteLine("OK folder creation restricted to deployment locations, with literal paths and no command-line secrets");

        CheckArchives(folders);

        const string nameWithSyntax = "/tmp/含空格 ' $() ; * ? \"";
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(nameWithSyntax));
        string ordinary = Decode(RemoteFiles.DeleteCommand(nameWithSyntax, true, false));
        Require(ordinary.StartsWith($"encoded_path='{encoded}'\nexpected_type=folder\nrecursive=0\n", StringComparison.Ordinal) &&
            !ordinary.Contains(nameWithSyntax) && ordinary.Contains("os.O_NOFOLLOW") && ordinary.Contains("shutil.rmtree.avoids_symlink_attacks"),
            "literal path and nonrecursive default");
        Require(Decode(RemoteFiles.DeleteCommand("/tmp/test", true, true)).Contains("\nexpected_type=folder\nrecursive=1\n") &&
            Decode(RemoteFiles.DeleteCommand("/tmp/test", false, false)).Contains("\nexpected_type=file\nrecursive=0\n"), "explicit deletion flags");
        Console.WriteLine("OK remote files trust, cancellation, UTF-8 paths, protected locations and deletion flags");
    }

    /// <summary>大目录原地排序仍应先列出文件夹，并按与系统区域无关的名称顺序稳定显示。</summary>
    static void CheckListingOrder()
    {
        var item = new RemoteEntry("file", "/tmp/file", false, false, 12, DateTime.Today, "", "");
        var rows = new List<RemoteEntry>
        {
            item, item with { Name = "Z", IsDirectory = true }, item with { Name = "FILE" },
            item with { Name = "b" }, item with { Name = "a", IsDirectory = true }
        };
        rows.Sort(RemoteFiles.CompareEntries);
        Require(rows.Select(row => row.Name).SequenceEqual(["a", "Z", "b", "FILE", "file"]), "directory-first stable order");
        var entries = Enumerable.Range(0, 10_000).Select(index => item with { Name = $"sample-{index:D5}" }).ToArray();
        entries[5] = item with { Name = ".sample-hidden" };
        var listing = new RemoteListing("/tmp", entries, null);
        Require(listing.Filter("", default).Length == entries.Length - 1 &&
            listing.Filter("SAMPLE-010", default).SequenceEqual(entries[1000..1100]), "large directory search, hidden files and stable order");
        try
        {
            listing.Filter("", new CancellationToken(true));
            throw new InvalidOperationException("Cancelled search returned stale results");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("OK directory filtering, cancellation and stable order for 10000 entries");
    }

    /// <summary>确保解压菜单、建议目录和实际命令使用同一组格式及路径保护。</summary>
    /// <param name="files">仅供取消检查的离线服务器会话。</param>
    static void CheckArchives(RemoteFiles files)
    {
        foreach (string suffix in new[] { ".zip", ".RAR", ".7z", ".tar", ".TAR.gz", ".tgz", ".tar.bz2", ".tbz", ".tbz2",
            ".tar.xz", ".txz", ".tar.lzma", ".tar.zst", ".tzst", ".gz", ".bz2", ".xz", ".lzma", ".zst" })
            Require(RemoteArchive.FolderName("数据.01" + suffix) == "数据.01", "full archive extension " + suffix);
        var entry = new RemoteEntry("demo.zip", "/tmp/demo.zip", false, false, 100, DateTime.Today, "", "");
        Require(entry.IsArchive && !(entry with { IsLink = true }).IsArchive && !(entry with { IsDirectory = true }).IsArchive &&
            !(entry with { Name = "file.zip.bak" }).IsArchive && RemoteArchive.FolderName("..zip") == "archive", "archive menu visibility");
        const string source = "/tmp/上传 ' $() ; *.7z";
        const string target = "/tmp/新文件夹 ' $() ; *";
        var script = Decode(RemoteArchive.Command(source, target));
        Require(script.StartsWith($"encoded_path='{Convert.ToBase64String(Encoding.UTF8.GetBytes(source))}'\n" +
            $"encoded_destination='{Convert.ToBase64String(Encoding.UTF8.GetBytes(target))}'\n", StringComparison.Ordinal) &&
            !script.Contains(source) && !script.Contains(target) && !script.Contains("sudo"), "archive input stays data");
        foreach (string destination in new[] { source, "/tmp/../target", "/tmp/other/target", "/opt/target" })
            Reject(() => RemoteArchive.Command(source, destination), "invalid extraction destination");
        Reject(() => RemoteArchive.Command("/etc/test.zip", "/etc/test"), "protected extraction");
        Reject(() => RemoteArchive.Command("/tmp/input.txt", target), "unsupported archive type");
        Require(files.ExtractAsync(source, target, new CancellationToken(true)).IsCanceled, "cancel before extraction");
        RemoteArchive.CheckResult("SNET_EXTRACTED");
        foreach (string result in new[] { "", "SNET_EXISTS", "SNET_NO_LIBARCHIVE", "SNET_INVALID", "SNET_EXTRACTED extra" })
        {
            try { RemoteArchive.CheckResult(result); }
            catch (IOException) { continue; }
            throw new InvalidOperationException("Unexpected archive response accepted");
        }
        Console.WriteLine("OK archive formats, menu scope, safe literal arguments, cancellation and response validation");
    }

    /// <summary>在内存中解包命令以检查输入编码，绝不执行命令。</summary>
    /// <param name="command">由远端脚本包装器生成的命令。</param>
    /// <returns>内嵌脚本及其参数定义。</returns>
    static string Decode(string command)
    {
        int start = command.IndexOf("echo ", StringComparison.Ordinal) + 5;
        int end = command.IndexOf(" | base64", StringComparison.Ordinal);
        return Encoding.UTF8.GetString(Convert.FromBase64String(command[start..end]));
    }

    /// <summary>验证不合法请求在本地直接失败。</summary>
    /// <param name="action">不会连接外部系统的校验动作。</param>
    /// <param name="scenario">便于定位失败的场景名称。</param>
    static void Reject(Action action, string scenario)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { return; }
        throw new InvalidOperationException("Expected rejection: " + scenario);
    }

    /// <summary>验证安装包白名单、文件类型和命令边界，不访问服务器或启动安装器。</summary>
    static void CheckInstallers()
    {
        const string folder = "/opt/snet/上传 ' 资料";
        RemoteEntry FileEntry(string name) => new(name, folder + "/" + name, false, false, 512,
            DateTime.UnixEpoch.ToLocalTime(), "rw-r--r--", "1000:1000") { IsRegularFile = true };
        foreach (var (name, action, optionalAdmin) in new[]
        {
            ("MVviewer_Ver2.7.0.1_Linux_x86_Build20260709.run", "chmod u+x", true),
            ("driver.BUNDLE", "chmod u+x", true), ("setup.bin", "chmod u+x", true),
            ("install.sh", "bash --", true), ("sdk-setup.BASH", "bash --", true),
            ("local.deb", "sudo apt install", false), ("local.snap", "sudo snap install", false),
            ("local.flatpak", "flatpak install --user --bundle", false),
            ("local.flatpakref", "flatpak install --user --from", false),
            ("user.AppImage", "install -Dm755", false)
        })
        {
            var file = FileEntry(name);
            var plan = RemoteInstaller.Prepare(folder, file);
            Require(file.IsInstaller && !file.IsArchive && plan.Command.Contains(action) && plan.CanElevate == optionalAdmin &&
                file.IsAdminInstaller == optionalAdmin && !plan.UseAdmin &&
                RemoteInstaller.Prepare(folder, file, true).UseAdmin == optionalAdmin &&
                plan.Command.Contains("512:0") && plan.Command.Contains("[ -L") && !plan.Command.Contains("--dangerous") &&
                (!optionalAdmin || !plan.Command.Contains("sudo") && plan.AdminCommand!.Contains("sudo ")), "installer " + name);
        }
        var quoted = FileEntry("-' 中文 $() ; &.run");
        Require(RemoteInstaller.Prepare(folder, quoted).Command.Contains(@"pkg='./-'\'' 中文 $() ; &.run'"), "installer quoting");
        foreach (var item in new[] { quoted with { IsLink = true }, quoted with { IsDirectory = true },
            quoted with { IsRegularFile = false }, quoted with { Size = 0 }, FileEntry("app.run.part"), FileEntry("app.zip"),
            FileEntry("readme.txt"), FileEntry("weights.bin"), FileEntry("uninstall.sh"), FileEntry("backup.sh"), FileEntry(".run") })
        {
            Require(!item.IsInstaller, "non-installer menu");
            Reject(() => RemoteInstaller.Prepare(folder, item), "non-installer action");
        }
        Reject(() => RemoteInstaller.Prepare("/tmp", quoted), "stale directory");
        Reject(() => RemoteInstaller.Prepare(folder, FileEntry("other\nfile.run")), "control character");
        Reject(() => RemoteInstaller.Prepare(folder, FileEntry("other\u202efile.run")), "misleading name");
        Reject(() => RemoteInstaller.Prepare("/etc", quoted with { Path = "/etc/" + quoted.Name }), "protected installation folder");
    }

    /// <summary>检查场景结果，不记录凭据或具体路径。</summary>
    /// <param name="condition">场景是否通过。</param>
    /// <param name="scenario">便于定位失败的场景名称。</param>
    static void Require(bool condition, string scenario)
    {
        if (!condition)
            throw new InvalidOperationException("Remote files: " + scenario);
    }
}
