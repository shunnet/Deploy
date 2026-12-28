using System.Text;
using Snet.Deploy;

/// <summary>在独立目录中验证受保护断点的重启恢复、原子保存、身份绑定和损坏隔离。</summary>
internal static class TransferJournalChecks
{
    /// <summary>所有样本均为本地模拟数据，不读取用户配置或建立远端连接。</summary>
    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory("snet-transfer-journal-");
        try
        {
            var server = new Target { Host = "transfer.invalid", User = "test-user", Pin = "test-pin", Secret = "fixture-only" };
            var journal = new TransferJournal(server, root.FullName);
            var warnings = new List<string>();
            Require(journal.Load(warnings.Add).Count == 0 && !root.EnumerateFileSystemInfos().Any(), "no files on first read");

            var stamp = new TransferStamp(4L << 30, DateTime.UtcNow);
            var upload = new TransferCheckpoint
            {
                Source = Path.Combine(root.FullName, "private-upload"),
                Destination = "/tmp/目标",
                Folder = true,
                Planned = true,
                Verify = true,
                Progress = new(65536, stamp.Length, "样本.bin")
            };
            var source = Path.Combine(upload.Source, "样本.bin");
            upload.Files[source] = new("/tmp/目标/private-upload/样本 (1).bin", stamp, null) { TemporaryId = Guid.NewGuid() };
            var next = new TransferCheckpoint
            {
                BatchId = upload.BatchId, Order = 1, Source = Path.Combine(root.FullName, "next.txt"), Destination = upload.Destination
            };
            var download = new TransferCheckpoint { Source = "/tmp/资料.txt", Destination = root.FullName, Download = true };
            journal.Save(next);
            journal.Save(upload);
            journal.Save(download);
            var directory = Path.Combine(root.FullName, "files", "transfers",
                Path.GetFileNameWithoutExtension(DirectoryHistory.StorePath(server)));
            var file = Path.Combine(directory, $"{upload.Id:N}.bin");
            var encrypted = File.ReadAllBytes(file);
            foreach (var text in new[] { "private-upload", root.Name, server.Secret, server.Pin, server.User, server.Host })
                Require(encrypted.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) < 0, "record content is encrypted");

            var restarted = new TransferJournal(server with { Secret = "new-fixture" }, root.FullName);
            var restored = restarted.Load(warnings.Add);
            var snapshot = restored.Single(item => item.Id == upload.Id);
            Require(warnings.Count == 0 && restored.Count == 3 &&
                restored.Where(item => item.BatchId == upload.BatchId).Select(item => item.Id).SequenceEqual([upload.Id, next.Id]) &&
                restored.Single(item => item.Download).Id == download.Id, "restart restores queue order and direction");
            Require(snapshot.Source == upload.Source && snapshot.Destination == upload.Destination && snapshot.Planned &&
                snapshot.Folder && snapshot.Verify && snapshot.Progress == upload.Progress &&
                snapshot.Files[source] == upload.Files[source], "resume metadata round trip");
            snapshot.Progress = new(3L << 30, stamp.Length, "样本.bin");
            snapshot.Files[source].TemporaryId = null;
            snapshot.Files[source].Committed = stamp;
            restarted.Save(snapshot);
            var updated = journal.Load(warnings.Add).Single(item => item.Id == upload.Id);
            Require(updated.Progress == snapshot.Progress && updated.Files[source] == snapshot.Files[source], "atomic replacement and 64-bit offsets");
            CheckFailedSave(journal, file, snapshot);

            foreach (var other in new[] { server with { Host = "other.invalid" }, server with { Port = 2222 },
                server with { User = "other-user" }, server with { Pin = "changed-pin" } })
                Require(new TransferJournal(other, root.FullName).Load(warnings.Add).Count == 0, "SSH identity isolation");
            var alternate = server with { Pin = "changed-pin" };
            var copyDirectory = Directory.CreateDirectory(Path.Combine(root.FullName, "files", "transfers",
                Path.GetFileNameWithoutExtension(DirectoryHistory.StorePath(alternate))));
            File.Copy(file, Path.Combine(copyDirectory.FullName, Path.GetFileName(file)));
            Require(new TransferJournal(alternate, root.FullName).Load(warnings.Add).Count == 0 && warnings.Count == 1,
                "copied checkpoint rejected by a different host binding");
            warnings.Clear();
            File.Copy(file, Path.Combine(directory, $"{Guid.NewGuid():N}.bin"));
            File.WriteAllBytes(Path.Combine(directory, $"{next.Id:N}.bin"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(directory, $"{Guid.NewGuid():N}.bin"), []);
            var remaining = restarted.Load(warnings.Add);
            Require(warnings.Count == 3 && remaining.Count == 2 && remaining.Any(item => item.Id == upload.Id) &&
                remaining.Any(item => item.Id == download.Id), "renamed, empty and corrupt files isolated");
            journal.Remove(upload.Id);
            journal.Remove(upload.Id);
            Require(!File.Exists(file) && restarted.Load(warnings.Add).Single().Id == download.Id, "individual removal is idempotent");
            Console.WriteLine("OK transfer journal restart, metadata, encryption, identity isolation, atomic replacement and invalid records");
        }
        finally { root.Delete(true); }
    }

    /// <summary>模拟记录无效和 Windows 文件占用，确保已有断点及临时文件的生命周期正确。</summary>
    /// <param name="journal">临时目录中的记录存储。</param>
    /// <param name="file">保存成功的记录路径。</param>
    /// <param name="snapshot">将再次尝试写入的任务。</param>
    static void CheckFailedSave(TransferJournal journal, string file, TransferCheckpoint snapshot)
    {
        var bytes = File.ReadAllBytes(file);
        snapshot.Progress = new(11, 10, "invalid");
        try
        {
            journal.Save(snapshot);
            throw new InvalidOperationException("Transfer journal accepted an invalid offset");
        }
        catch (InvalidDataException) { }
        snapshot.Progress = null;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try
            {
                journal.Save(snapshot);
                throw new InvalidOperationException("Transfer journal replaced a locked record");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Require(bytes.SequenceEqual(File.ReadAllBytes(file)) && !Directory.EnumerateFiles(Path.GetDirectoryName(file)!, "*.tmp").Any(),
            "failed save preserves previous checkpoint and removes temporary file");
    }

    /// <summary>按场景提示测试失败，避免记录本地路径。</summary>
    /// <param name="condition">当前场景是否通过。</param>
    /// <param name="scenario">当前验证场景。</param>
    static void Require(bool condition, string scenario)
    {
        if (!condition)
            throw new InvalidOperationException("Transfer journal: " + scenario);
    }
}
