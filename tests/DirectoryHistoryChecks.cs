using System.Text.Json;
using System.Text.Json.Nodes;
using Snet.Deploy;

/// <summary>在独立测试目录验证文件页上传历史，不访问用户配置或远端服务器。</summary>
internal static class DirectoryHistoryChecks
{
    /// <summary>检查旧格式迁移、目标规范化、主机隔离、容量淘汰和无效记录过滤。</summary>
    /// <param name="root">测试程序提供的本机临时根目录。</param>
    /// <returns>目录偏好及并发读写检查全部完成的任务。</returns>
    internal static async Task RunAsync(string root)
    {
        var target = new Target { User = "history-user", Host = "history.invalid", Pin = "fixture-pin", Secret = "fixture-secret" };
        string folder = Directory.CreateDirectory(Path.Combine(root, "file-history")).FullName;
        string file = Path.Combine(folder, Path.GetFileName(DirectoryHistory.StorePath(target)));
        string source = Path.Combine(root, "PrivateFolder", "测试", "private-model.bin");
        File.WriteAllText(file, """{"Stars":["//opt//app/","/opt/app","/opt/../bad"],"Recent":["/home/user","relative"]}""");
        var history = await DirectoryHistory.LoadAsync(file);
        Require(history.SidebarMode == "disks" && history.Stars.SequenceEqual(["/opt/app"]) && history.Recent.SequenceEqual(["/home/user"]) &&
            history.FindUpload(source) == null, "read legacy preferences");
        await CheckSidebarAsync(file, history);

        history.RecordUpload(source, "/opt//one/");
        string alias = Path.Combine(root, "privatefolder", "nested", "..", "测试", "PRIVATE-MODEL.BIN");
        Require(history.FindUpload(alias) == "/opt/one", "canonical local and remote paths");
        history.RecordUpload(alias, "/opt/Two/资料/");
        history.RecordUpload(Path.Combine(root, "other", "private-model.bin"), "/opt/other");
        history.RecordUpload(Path.GetDirectoryName(source)! + Path.DirectorySeparatorChar, "/opt/folders");
        await history.SaveAsync(file);
        history = await DirectoryHistory.LoadAsync(file);
        Require(history.FindUpload(source) == "/opt/Two/资料" &&
            history.FindUpload(Path.GetDirectoryName(source)!) == "/opt/folders" &&
            history.SidebarMode == "tree" && history.Stars.SequenceEqual(["/opt/app"]) && history.Recent.SequenceEqual(["/home/user"]),
            "persist last destination independently for files and folders");

        string saved = File.ReadAllText(file);
        foreach (var text in new[] { "PrivateFolder", "private-model.bin", target.Host, target.User, target.Pin, target.Secret })
            Require(!saved.Contains(text, StringComparison.OrdinalIgnoreCase), "avoid storing local names and credentials");
        using var document = JsonDocument.Parse(saved);
        var mappings = document.RootElement.GetProperty("Uploads").EnumerateObject().ToArray();
        Require(mappings.Length == 3 && mappings.All(map => map.Name.Length == 64 && map.Name.All(char.IsAsciiHexDigit)),
            "one SHA256 key per local path");
        foreach (var other in new[] { target with { Host = "another.invalid" }, target with { Port = 2222 },
            target with { User = "another" }, target with { Pin = "changed" } })
        {
            var otherFile = Path.Combine(folder, Path.GetFileName(DirectoryHistory.StorePath(other)));
            var isolated = await DirectoryHistory.LoadAsync(otherFile);
            Require(otherFile != file && isolated.SidebarMode == "disks" && isolated.FindUpload(source) == null, "isolate SSH identities");
        }

        foreach (var invalid in new[] { "", "relative", @"C:relative", @"C:\", @"\\host\share\file", source + ":stream", source + "\0", source + "*" })
        {
            Require(history.FindUpload(invalid) == null, "look up invalid source");
            Reject(() => history.RecordUpload(invalid, "/opt/app"));
        }
        foreach (var invalid in new[] { "", "relative", "/bad/../path", "/bad\\path", "/bad\npath" })
            Reject(() => history.RecordUpload(source, invalid));
        Require(history.FindUpload(source) == "/opt/Two/资料", "invalid input retained the previous destination");

        var edited = JsonNode.Parse(saved)!;
        var uploads = edited["Uploads"]!.AsObject();
        uploads["invalid"] = "/opt/missing";
        uploads[mappings.Single(pair => pair.Value.GetString() == "/opt/other").Name] = "/opt/../bad";
        File.WriteAllText(file, edited.ToJsonString());
        history = await DirectoryHistory.LoadAsync(file);
        await history.SaveAsync(file);
        Require(history.FindUpload(Path.Combine(root, "other", "private-model.bin")) == null &&
            history.FindUpload(source) == "/opt/Two/资料" && !File.ReadAllText(file).Contains("/opt/missing"),
            "skip damaged entries without losing healthy entries");

        for (int i = 0; i < 500; i++)
            history.RecordUpload(Path.Combine(root, $"sample-{i}"), $"/opt/{i}");
        history.RecordUpload(Path.Combine(root, "sample-0"), "/opt/updated");
        await history.SaveAsync(file);
        history = await DirectoryHistory.LoadAsync(file);
        history.RecordUpload(Path.Combine(root, "sample-500"), "/opt/new");
        await history.SaveAsync(file);
        history = await DirectoryHistory.LoadAsync(file);
        using var limited = JsonDocument.Parse(File.ReadAllText(file));
        Require(limited.RootElement.GetProperty("Uploads").EnumerateObject().Count() == 500 &&
            history.FindUpload(Path.Combine(root, "sample-0")) == "/opt/updated" &&
            history.FindUpload(Path.Combine(root, "sample-1")) == null &&
            history.FindUpload(Path.Combine(root, "sample-500")) == "/opt/new" &&
            !Directory.EnumerateFiles(folder, "*.tmp").Any(), "evict the oldest upload and clean up the temporary file");
        await CheckQueuedAccessAsync(file, source);
        Console.WriteLine("OK upload destination history, migration, privacy, isolation, eviction and ordered snapshots");
    }

    /// <summary>四种侧栏模式应能准确恢复，无效或缺失模式不影响其它有效偏好。</summary>
    /// <param name="file">当前测试身份的偏好文件。</param>
    /// <param name="history">含旧格式目录记录的内存副本。</param>
    /// <returns>所有模式的独立读写与回退检查任务。</returns>
    static async Task CheckSidebarAsync(string file, DirectoryHistory history)
    {
        foreach (string mode in new[] { "stars", "recent", "disks", "tree" })
        {
            history.SidebarMode = mode;
            await history.SaveAsync(file);
            Require((await DirectoryHistory.LoadAsync(file)).SidebarMode == mode, "restore sidebar " + mode);
        }
        var data = JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();
        foreach (string? mode in new string?[] { null, "", "TREE", "refresh", "/opt/app", "mount" })
        {
            data["SidebarMode"] = mode;
            await File.WriteAllTextAsync(file, data.ToJsonString());
            var restored = await DirectoryHistory.LoadAsync(file);
            Require(!DirectoryHistory.IsSidebarMode(mode) && restored.SidebarMode == "disks" &&
                restored.Stars.SequenceEqual(history.Stars) && restored.Recent.SequenceEqual(history.Recent), "invalid sidebar fallback");
        }
        Console.WriteLine("OK per-server disk sidebar preferences, legacy defaults and invalid mode fallback");
    }

    /// <summary>模拟切换文件页、并行上传结束时的偏好更新，确认各次读取对应提交时的快照。</summary>
    /// <param name="file">临时目录内两个工作台共用的偏好文件。</param>
    /// <param name="source">记录上传目标用的本机路径。</param>
    /// <returns>全部排队的偏好读写结束并验证后的任务。</returns>
    static async Task CheckQueuedAccessAsync(string file, string source)
    {
        var first = await DirectoryHistory.LoadAsync(file);
        var second = new DirectoryHistory();
        var writes = new List<Task>();
        var reads = new List<Task<DirectoryHistory>>();
        string[] modes = ["tree", "recent", "disks", "stars"];
        for (int index = 0; index < 16; index++)
        {
            var history = index % 2 == 0 ? first : second;
            history.SidebarMode = modes[index % modes.Length];
            string path = "/srv/test-" + index;
            history.Recent.Clear();
            history.Recent.Add(path);
            history.Stars.Clear();
            history.Stars.Add(path);
            history.RecordUpload(source, path);
            writes.Add(history.SaveAsync(file));
            reads.Add(DirectoryHistory.LoadAsync(file));
        }
        await Task.WhenAll(writes);
        var snapshots = await Task.WhenAll(reads);
        for (int index = 0; index < snapshots.Length; index++)
        {
            var saved = snapshots[index];
            string expected = "/srv/test-" + index;
            Require(saved.SidebarMode == modes[index % modes.Length] && saved.Recent.SequenceEqual([expected]) && saved.Stars.SequenceEqual([expected]) &&
                saved.FindUpload(source) == expected, "serialized snapshot " + index);
        }
        await File.WriteAllTextAsync(file, "{");
        var broken = DirectoryHistory.LoadAsync(file);
        var recovery = second.SaveAsync(file);
        try { await broken; }
        catch (JsonException) { }
        await recovery;
        Require(broken.IsFaulted && (await DirectoryHistory.LoadAsync(file)).FindUpload(source) == "/srv/test-15",
            "failed history read does not block later writes");
    }

    /// <summary>断言非法路径在进入上传历史之前被拒绝。</summary>
    /// <param name="action">试图记录无效来源或目标的操作。</param>
    static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid upload history path accepted");
    }

    /// <summary>验证上传记录场景，异常消息中不输出实际路径。</summary>
    /// <param name="condition">场景是否通过。</param>
    /// <param name="scenario">场景名称。</param>
    static void Require(bool condition, string scenario)
    {
        if (!condition)
            throw new InvalidOperationException("Upload history: " + scenario);
    }
}
