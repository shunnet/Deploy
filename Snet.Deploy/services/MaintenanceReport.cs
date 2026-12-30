using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Snet.Deploy;

/// <summary>仅导出审核过的摘要字段和脱敏输出，绝不序列化目标、命令、配置或凭据对象。</summary>
internal static class MaintenanceReport
{
    const string spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static readonly Regex sensitive = new(
        @"(?im)^.*(?:password|passwd|pwd|authorization|bearer |api[-_]?key|private key|secret|token|cookie|密码|口令|密钥|://[^/\s]+:[^/\s]+@).*$",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
    static readonly Regex keys = new(@"(?s)-----BEGIN [^-]*PRIVATE KEY-----.*?(?:-----END [^-]*PRIVATE KEY-----|\z)",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    /// <summary>移除已知凭据、敏感日志行和不可打印字符，保留换行与制表。</summary>
    /// <param name="target">仅用于替换当前 SSH 口令和本地密钥路径。</param>
    /// <param name="text">原始输出。</param>
    /// <param name="limit">返回的字符数上限。</param>
    /// <returns>可在界面及本地报告显示的诊断。</returns>
    internal static string Redact(Target target, string text, int limit)
    {
        foreach (var value in new[] { target.Secret, target.SudoPassword, target.Key })
            if (value.Length > 0)
                text = text.Replace(value, "***", StringComparison.Ordinal);
        text = sensitive.Replace(keys.Replace(text, "***"), "***");
        var result = new StringBuilder(Math.Min(text.Length, limit));
        foreach (var rune in text.EnumerateRunes())
        {
            if (result.Length + rune.Utf16SequenceLength > limit)
            {
                result.Append("\n…");
                break;
            }
            if (rune.Value > char.MaxValue || XmlConvert.IsXmlChar((char)rune.Value))
                result.Append(rune);
        }
        return result.ToString();
    }

    /// <summary>在用户选定位置原子生成报告，取消和失败不破坏旧文件。</summary>
    /// <param name="path">目标 ZIP 或 Excel 文件。</param>
    /// <param name="results">已完成的工作项快照。</param>
    /// <param name="token">导出取消令牌。</param>
    /// <returns>文件已替换或临时文件已回收的任务。</returns>
    internal static Task ExportAsync(string path, IReadOnlyList<MaintenanceResult> results, CancellationToken token) =>
        Task.Run(() =>
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".zip" or ".xlsx") || results.Count == 0)
                throw new InvalidDataException(Translate("请选择 ZIP 或 XLSX 文件。", "Choose a ZIP or XLSX file."));
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (extension == ".xlsx")
                        Workbook(stream, results, token);
                    else
                    {
                        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
                        using (var summary = zip.CreateEntry("summary.xlsx", CompressionLevel.NoCompression).Open())
                            Workbook(summary, results, token);
                        for (int i = 0; i < results.Count; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            var result = results[i];
                            var host = result.Step.Target;
                            var detail = Redact(host, $"{host.Name} · {host.Host}:{host.Port}\n{result.Step.PackageName} · " +
                                $"{MaintenanceEngine.Label(result.Step.Task)} · {result.Status}\n\n{result.Output}", 200000);
                            Write(zip, $"servers/{host.SessionId:N}/{i + 1:D4}-{result.Step.Task}.txt", detail);
                        }
                    }
                }
                token.ThrowIfCancellationRequested();
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
        }, token);

    /// <summary>写入 UTF-8 文本到固定名称的压缩项。</summary>
    /// <param name="archive">正在构建的压缩包。</param>
    /// <param name="name">内部路径，不使用远端文件名。</param>
    /// <param name="text">文本内容。</param>
    static void Write(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name, CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    /// <summary>按流写入单表工作簿，所有外部字符串均为纯文本，禁用公式和外部链接。</summary>
    /// <param name="stream">输出文件或压缩项。</param>
    /// <param name="results">按完成顺序排列的任务结果。</param>
    /// <param name="token">中断导出。</param>
    static void Workbook(Stream stream, IReadOnlyList<MaintenanceResult> results, CancellationToken token)
    {
        using var book = new ZipArchive(stream, ZipArchiveMode.Create, true);
        Write(book, "[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
            <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
            <Default Extension="xml" ContentType="application/xml"/>
            <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
            <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);
        Write(book, "_rels/.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
            <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        Write(book, "xl/workbook.xml", """
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
            <sheets><sheet name="Snet.Deploy" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """);
        Write(book, "xl/_rels/workbook.xml.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
            <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """);
        using var sheet = book.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest).Open();
        using var xml = XmlWriter.Create(sheet, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        xml.WriteStartElement("worksheet", spreadsheet);
        xml.WriteRaw("""<sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews>""");
        xml.WriteRaw("""<cols><col min="1" max="1" width="9" customWidth="1"/><col min="2" max="7" width="24" customWidth="1"/><col min="8" max="8" width="14" customWidth="1"/><col min="9" max="9" width="80" customWidth="1"/></cols>""");
        xml.WriteStartElement("sheetData", spreadsheet);
        void Row(params string[] cells)
        {
            xml.WriteStartElement("row", spreadsheet);
            foreach (string value in cells)
            {
                xml.WriteStartElement("c", spreadsheet);
                xml.WriteAttributeString("t", "inlineStr");
                xml.WriteStartElement("is", spreadsheet);
                xml.WriteElementString("t", spreadsheet, value);
                xml.WriteEndElement();
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        Row("#", Translate("项目", "Project"), Translate("服务器", "Server"), "SSH", Translate("部署包", "Package"),
            Translate("任务", "Task"), Translate("状态", "Status"), Translate("耗时 (秒)", "Seconds"), Translate("输出摘要", "Output"));
        for (int i = 0; i < results.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var result = results[i];
            var step = result.Step;
            var host = step.Target;
            Row((i + 1).ToString(), Redact(host, host.Project, 256), Redact(host, host.Name, 256), $"{host.Host}:{host.Port}",
                Redact(host, step.PackageName, 256), MaintenanceEngine.Label(step.Task), result.Status,
                result.Duration.TotalSeconds.ToString("F2"), Redact(host, result.Output, 32000));
        }
        xml.WriteEndElement();
        xml.WriteRaw($"<autoFilter ref=\"A1:I{results.Count + 1}\"/>");
        xml.WriteEndElement();
    }
}
