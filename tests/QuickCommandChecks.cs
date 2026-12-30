using System.Text.Json;
using Snet.Deploy;

/// <summary>离线检查命令信任、单机变量、存储边界与终端草稿，始终不连接服务器。</summary>
internal static class QuickCommandChecks
{
    /// <summary>在个人临时目录和预览终端执行回归。</summary>
    /// <returns>命令库、目标隔离与保存检查任务。</returns>
    public static async Task RunAsync()
    {
        var defaults = QuickCommandStore.Defaults();
        defaults.Validate();
        var commands = defaults.Commands;
        Require(commands.Count >= 30 && commands.Select(c => c.Group).Distinct().Count() >= 7 &&
            commands.Any(c => c.RequiresVersion) && commands.Count(c => c.ServiceAction != "") == 3, "complete library");
        Require(commands.Where(c => c.RequiresAdmin || c.Command.Contains(" -f ")).All(c => !c.AllowBatch), "interactive jobs not batched");
        var read = commands.First(c => c.IsTrustedReadOnly);
        Require(!(read with { Command = "echo changed" }).IsTrustedReadOnly &&
            !(read with { RequiresAdmin = true }).IsTrustedReadOnly && !(read with { Id = Guid.NewGuid() }).IsTrustedReadOnly,
            "built-in trust is tied to original script, identity and privileges");
        var profile = PackageProfile.From(new Target { ListenUrl = "http://0.0.0.0:7000", Entry = "Monitor.dll" }, "Monitor");
        var host = new Target
        {
            Host = "preview.invalid", Name = "A'$(echo demo)", Project = "A B", PackageIds = [profile.Id],
            Secret = "test-passphrase", SudoPassword = "different-password", Pin = "test", SshVerified = true, Approved = true,
            DotnetPath = "/usr/share/dotnet/dotnet"
        };
        host.PackageOverrides = host.PackageOverrides.Add(profile.Id,
            new PackageOverride { Service = "edge", Folder = "/opt/edge", ListenPort = 7811 });
        var target = profile.Bind(host);
        var custom = new QuickCommand
        {
            Group = "Local", Name = "Test",
            Command = "echo " + string.Join(" ", QuickTemplate.Variables.Select(variable => "{{" + variable + "}}"))
        };
        string line = QuickTemplate.Expand(custom, target, profile.Name, "6.2.2");
        Require(line.Contains("'A'\\''$(echo demo)'") && line.Contains("'A B'") && line.Contains("'edge.service'") &&
            line.Contains("'/opt/edge/current'") && line.Contains("'7811'") && line.Contains("'6.2.2'") &&
            !line.Contains(host.Secret) && !line.Contains(host.SudoPassword), "literal single-pass variables with per-server overrides");
        Reject(() => QuickTemplate.Expand(custom, host, profile.Name, "1.0.0"));
        Reject(() => QuickTemplate.Expand(custom, target, profile.Name));
        Reject(() => QuickTemplate.Expand(custom, target with { ListenUrl = "" }, profile.Name, "1.0.0"));
        foreach (string template in new[] { "echo {{Secret}}", "echo {{Key}}", "echo {{SudoPassword}}",
            "echo {{ServerIP", "echo \"{{ServerName}}\"", "echo '{{ServerName}}'", "echo \\{{ServerName}}",
            "echo x\necho y", "echo \u001b[1m", "echo \u202e", new string('x', 4097) })
            Reject(() => QuickTemplate.Validate(template));
        foreach (var command in commands)
        {
            string prepared = QuickTemplate.TerminalLine(command, target, profile.Name, "1.0.0");
            Require(!prepared.Contains("{{") && prepared.StartsWith("sudo -- ") == command.RequiresAdmin, "valid built-in expansion");
            if (command.ServiceAction.Length != 0)
                Require(QuickTemplate.TerminalLine(command, target with { UserService = true }, profile.Name, "").StartsWith("systemctl --user "),
                    "user service scope");
        }
        var editor = new QuickEditorViewModel(custom, [], target, "Monitor") { Command = "echo " + host.Secret };
        Require(!editor.Accept() && editor.Result == null, "credentials rejected at save");
        editor.Command = "echo {{ServerName}}";
        editor.RequiresAdmin = true;
        editor.RequiresConfirmation = false;
        Require(editor.Accept() && editor.Result is { RequiresConfirmation: true }, "admin requires confirmation");
        Console.WriteLine("OK quick commands: trusted defaults, protected variables, effective overrides and admin confirmation");
        await CheckFilesAsync(defaults, custom);
        using var terminal = new TerminalViewModel(target, true, new DesktopDialogs(), () => { });
        await terminal.StartAsync();
        terminal.Input = "echo pending";
        Require(!terminal.StageQuickCommand(read, "pwd") && terminal.Input == "echo pending", "manual input preserved");
        terminal.Input = "";
        terminal.ApplyOutput("[sudo] password for deploy: ");
        Require(!terminal.StageQuickCommand(read, "pwd") && terminal.Input == "", "sudo entry protected");
        terminal.ApplyOutput("$ ");
        Require(terminal.StageQuickCommand(read, "pwd") && terminal.TryRebind(target with { ActivePackageId = Guid.NewGuid() }) &&
            terminal.Input == "", "discard staged template after package switch");
        Require(!terminal.StageQuickCommand(read, "echo " + host.Secret), "credentials not staged");
        Console.WriteLine("OK quick commands: terminal drafts, password prompt and package handoff");
    }

    /// <summary>隔离验证 JSON 读写、导入时撤销信任和取消后保留旧文件。</summary>
    /// <param name="defaults">程序内置命令。</param>
    /// <param name="custom">受测自定义定义。</param>
    /// <returns>临时目录完成清理的任务。</returns>
    private static async Task CheckFilesAsync(QuickCommandStore defaults, QuickCommand custom)
    {
        var directory = Directory.CreateTempSubdirectory("snet-quick-");
        string path = Path.Combine(directory.FullName, "commands.json");
        try
        {
            await CheckViewAsync(path, defaults, custom);
            var saved = defaults.Merge([custom]) with
            {
                Recent = [custom.Id], Pinned = true, Width = 270, Filter = "recent", Collapsed = [custom.Group]
            };
            await saved.WriteAsync(path, default);
            var loaded = QuickCommandStore.Load(path);
            Require(loaded.Pinned && loaded.Width == 270 && loaded.Commands.Last() == custom &&
                loaded.Recent.SequenceEqual([custom.Id]), "fixed command storage");
            var imported = QuickCommandStore.Import(path);
            Require(imported.All(item => !item.AllowBatch && !item.IsTrustedReadOnly && item.RequiresConfirmation) &&
                loaded.Merge(imported).Commands.Count == loaded.Commands.Count, "external entries lose privileges and duplicate import is idempotent");
            Require(loaded.Restore().Commands.Contains(custom), "restoring defaults preserves custom commands");
            try { await defaults.WriteAsync(path, new CancellationToken(true)); throw new InvalidOperationException("Cancellation ignored"); }
            catch (OperationCanceledException) { }
            Require(QuickCommandStore.Load(path).Pinned, "cancel preserves original library");
            await saved.ExportAsync(path, default);
            using var exported = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            Require(exported.RootElement.EnumerateObject().Select(property => property.Name).ToHashSet().SetEquals(["Schema", "Commands"]) &&
                QuickCommandStore.Load(path) is { Pinned: false, Recent.Count: 0, Filter: "all", Collapsed.Count: 0 },
                "export excludes preferences and usage");
            File.WriteAllText(path, """{"Commands":[{"Command":"echo {{Secret}}","Name":"a","Group":"b"}]}""");
            Reject(() => QuickCommandStore.Import(path));
            File.WriteAllText(path, """{"Schema":10}""");
            Reject(() => QuickCommandStore.Load(path));
            Console.WriteLine("OK quick commands: atomic JSON, import review, restore, duplicate handling and cancelled save");
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    /// <summary>模拟切换语言后的首次打开，验证内置组跟随命令，用户自定义组保持原名。</summary>
    /// <param name="path">隔离的命令库文件。</param>
    /// <param name="defaults">当前语言的内置项。</param>
    /// <param name="custom">名称不随界面语言变化的命令。</param>
    /// <returns>旧版迁移、筛选偏好、分组定位和格式验证任务。</returns>
    private static async Task CheckViewAsync(string path, QuickCommandStore defaults, QuickCommand custom)
    {
        await File.WriteAllTextAsync(path, """{"Schema":1,"Commands":[],"Pinned":true,"Width":255}""");
        Require(QuickCommandStore.Load(path) is { Filter: "all", Collapsed.Count: 0, Pinned: true, Width: 255 },
            "legacy commands start with expanded folders");
        var first = defaults.Commands.First();
        string previousGroup = first.Group == "系统管理" ? "System" : "系统管理";
        foreach (string filter in new[] { "all", "favorites", "recent" })
        {
            var otherLanguage = new QuickCommandStore
            {
                Commands = [first with { Group = previousGroup, Favorite = true }, custom],
                Filter = filter, Collapsed = [previousGroup, custom.Group]
            };
            await otherLanguage.WriteAsync(path, default);
            var restored = QuickCommandStore.Load(path);
            Require(restored.Filter == filter && restored.Collapsed.SequenceEqual([first.Group, custom.Group]) &&
                restored.Commands.First() == first with { Favorite = true } && restored.Commands.Last() == custom,
                "restore quick command view " + filter);
        }
        Reject(() => (defaults with { Filter = "unknown" }).Validate());
        Reject(() => (defaults with { Collapsed = ["invalid\ngroup"] }).Validate());
        Reject(() => (defaults with { Collapsed = Enumerable.Repeat("group", 513).ToArray() }).Validate());
        Console.WriteLine("OK quick command view preferences, translated groups and legacy library");
    }

    /// <summary>验证畸形输入被完整拒绝。</summary>
    /// <param name="action">预期失败的操作。</param>
    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Quick command accepted an invalid template or file");
    }

    /// <summary>只上报失败场景，不打印命令或凭据。</summary>
    /// <param name="condition">通过条件。</param>
    /// <param name="scenario">受测行为。</param>
    private static void Require(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException("Quick commands: " + scenario);
    }
}
