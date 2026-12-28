using System.Text.Json;
using System.Text.Json.Nodes;
using Snet.Deploy;

/// <summary>在独立测试目录验证文件页上传历史，不访问用户配置或远端服务器。</summary>
internal static class DirectoryHistoryChecks
{
    /// <summary>检查旧格式迁移、目标规范化、主机隔离、容量淘汰和无效记录过滤。</summary>
    /// <param name="root">测试程序提供的本机临时根目录。</param>
    internal static void Run(string root)
    {
        var target = new Target { User = "history-user", Host = "history.invalid", Pin = "fixture-pin", Secret = "fixture-secret" };
        string folder = Directory.CreateDirectory(Path.Combine(root, "file-history")).FullName;
        string file = Path.Combine(folder, Path.GetFileName(DirectoryHistory.StorePath(target)));
        string source = Path.Combine(root, "PrivateFolder", "测试", "private-model.bin");
        File.WriteAllText(file, """{"Stars":["//opt//app/","/opt/app","/opt/../bad"],"Recent":["/home/user","relative"]}""");
        var history = DirectoryHistory.Load(file);
        Require(history.Stars.SequenceEqual(["/opt/app"]) && history.Recent.SequenceEqual(["/home/user"]) &&
            history.FindUpload(source) == null, "read legacy preferences");

        history.RecordUpload(source, "/opt//one/");
        string alias = Path.Combine(root, "privatefolder", "nested", "..", "测试", "PRIVATE-MODEL.BIN");
        Require(history.FindUpload(alias) == "/opt/one", "canonical local and remote paths");
        history.RecordUpload(alias, "/opt/Two/资料/");
        history.RecordUpload(Path.Combine(root, "other", "private-model.bin"), "/opt/other");
        history.RecordUpload(Path.GetDirectoryName(source)! + Path.DirectorySeparatorChar, "/opt/folders");
        history.Save(file);
        history = DirectoryHistory.Load(file);
        Require(history.FindUpload(source) == "/opt/Two/资料" &&
            history.FindUpload(Path.GetDirectoryName(source)!) == "/opt/folders" &&
            history.Stars.SequenceEqual(["/opt/app"]) && history.Recent.SequenceEqual(["/home/user"]),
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
            Require(otherFile != file && DirectoryHistory.Load(otherFile).FindUpload(source) == null, "isolate SSH identities");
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
        history = DirectoryHistory.Load(file);
        history.Save(file);
        Require(history.FindUpload(Path.Combine(root, "other", "private-model.bin")) == null &&
            history.FindUpload(source) == "/opt/Two/资料" && !File.ReadAllText(file).Contains("/opt/missing"),
            "skip damaged entries without losing healthy entries");

        for (int i = 0; i < 500; i++)
            history.RecordUpload(Path.Combine(root, $"sample-{i}"), $"/opt/{i}");
        history.RecordUpload(Path.Combine(root, "sample-0"), "/opt/updated");
        history.Save(file);
        history = DirectoryHistory.Load(file);
        history.RecordUpload(Path.Combine(root, "sample-500"), "/opt/new");
        history.Save(file);
        history = DirectoryHistory.Load(file);
        using var limited = JsonDocument.Parse(File.ReadAllText(file));
        Require(limited.RootElement.GetProperty("Uploads").EnumerateObject().Count() == 500 &&
            history.FindUpload(Path.Combine(root, "sample-0")) == "/opt/updated" &&
            history.FindUpload(Path.Combine(root, "sample-1")) == null &&
            history.FindUpload(Path.Combine(root, "sample-500")) == "/opt/new" &&
            !Directory.EnumerateFiles(folder, "*.tmp").Any(), "evict the oldest upload and clean up the temporary file");
        Console.WriteLine("OK upload destination history, migration, privacy, isolation and eviction");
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
