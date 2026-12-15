using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Diagnostics;

namespace EllamAPI;

public sealed class KnowledgeExtractionException(string message) : Exception(message);
public sealed record ExtractedKnowledge(string Text, string Notice);

public static class KnowledgeFileTextExtractor
{
    private const int MaxText = 50000;
    private const long MaxXmlBytes = 8 * 1024 * 1024;

    public static async Task<ExtractedKnowledge> ExtractAsync(string fileName, byte[] content, IConfiguration configuration, CancellationToken ct)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is not (".pdf" or ".png")) return Extract(fileName, content);
        var executable = configuration[extension == ".pdf" ? "KnowledgeExtraction:PdfToTextPath" : "KnowledgeExtraction:TesseractPath"];
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new KnowledgeExtractionException(extension == ".pdf" ? "برای استخراج PDF ابتدا مسیر ابزار pdftotext روی سرور تنظیم شود؛ PDF اسکن‌شده به OCR نیاز دارد." : "برای خواندن تصویر ابتدا مسیر Tesseract و زبان فارسی روی سرور تنظیم شود.");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        if (extension == ".pdf") { info.ArgumentList.Add("-layout"); info.ArgumentList.Add("-"); info.ArgumentList.Add("-"); }
        else { info.ArgumentList.Add("stdin"); info.ArgumentList.Add("stdout"); info.ArgumentList.Add("-l"); info.ArgumentList.Add("fas+eng"); var data = configuration["KnowledgeExtraction:TessdataPath"]; if (!string.IsNullOrWhiteSpace(data) && Path.IsPathFullyQualified(data)) { info.ArgumentList.Add("--tessdata-dir"); info.ArgumentList.Add(data); } }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(90));
        using var process = new Process { StartInfo = info };
        try {
            if (!process.Start()) throw new KnowledgeExtractionException("اجرای ابزار استخراج ممکن نشد.");
            var write = Task.Run(async () => { await process.StandardInput.BaseStream.WriteAsync(content, timeout.Token); process.StandardInput.Close(); }, timeout.Token);
            var read = ReadBounded(process.StandardOutput, timeout.Token);
            var errors = Drain(process.StandardError, timeout.Token);
            await Task.WhenAll(write, read, errors, process.WaitForExitAsync(timeout.Token));
            if (process.ExitCode != 0) throw new KnowledgeExtractionException("ابزار استخراج نتوانست فایل را بخواند؛ نصب و زبان‌ها را بررسی کنید.");
            var text = (await read).Trim();
            if (extension == ".pdf") return await ExtractPdfPages(content, text, configuration, ct);
            if (text.Length == 0) throw new KnowledgeExtractionException("متنی در تصویر پیدا نشد.");
            return new(text, extension == ".pdf" ? "متن PDF استخراج شد؛ ترتیب صفحه‌ها و بخش‌های تصویری را بررسی کنید." : "متن با OCR استخراج شد؛ نتیجه ممکن است خطا داشته باشد و باید بررسی شود.");
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new KnowledgeExtractionException("استخراج در زمان مجاز کامل نشد."); }
        catch (System.ComponentModel.Win32Exception) { throw new KnowledgeExtractionException("اجرای ابزار استخراج ممکن نشد."); }
        finally { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
    }
    private static async Task<ExtractedKnowledge> ExtractPdfPages(byte[] pdf, string wholeDocumentText, IConfiguration configuration, CancellationToken ct)
    {
        var info = configuration["KnowledgeExtraction:PdfInfoPath"];
        var render = configuration["KnowledgeExtraction:PdfToPpmPath"];
        var ocr = configuration["KnowledgeExtraction:TesseractPath"];
        // Keep ordinary text extraction usable on servers that have only pdftotext configured.
        if (string.IsNullOrWhiteSpace(info) || !Path.IsPathFullyQualified(info) || !File.Exists(info))
            return wholeDocumentText.Length == 0 ? await ExtractScannedPdf(pdf, configuration, ct) : new(wholeDocumentText, "متن PDF استخراج شد؛ صفحات اسکن‌شده یا تصویری ممکن است در متن نباشند.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            var metadata = Encoding.UTF8.GetString(await RunBinary(info, ["-"], pdf, 65536, timeout.Token));
            var match = System.Text.RegularExpressions.Regex.Match(metadata, @"(?m)^Pages:\s*(\d+)\s*$");
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var pages) || pages is < 1 or > 100)
                throw new KnowledgeExtractionException("PDF باید بین ۱ تا ۱۰۰ صفحه داشته باشد.");

            var result = new StringBuilder();
            var ocrPages = 0;
            var pagesWithoutOcr = 0;
            for (var page = 1; page <= pages; page++)
            {
                var args = new[] { "-layout", "-f", page.ToString(System.Globalization.CultureInfo.InvariantCulture), "-l", page.ToString(System.Globalization.CultureInfo.InvariantCulture), "-", "-" };
                var pageText = Encoding.UTF8.GetString(await RunBinary(Tool(configuration, "KnowledgeExtraction:PdfToTextPath"), args, pdf, 4 * MaxText, timeout.Token)).Trim();
                if (!string.IsNullOrWhiteSpace(pageText))
                {
                    Append(result, $"[صفحه {page}]");
                    Append(result, pageText);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(render) || !Path.IsPathFullyQualified(render) || !File.Exists(render) || string.IsNullOrWhiteSpace(ocr) || !Path.IsPathFullyQualified(ocr) || !File.Exists(ocr))
                {
                    pagesWithoutOcr++;
                    continue;
                }
                if (++ocrPages > 20) throw new KnowledgeExtractionException("حداکثر ۲۰ صفحه تصویری در هر PDF قابل OCR است.");
                var image = await RunBinary(render, ["-f", page.ToString(System.Globalization.CultureInfo.InvariantCulture), "-l", page.ToString(System.Globalization.CultureInfo.InvariantCulture), "-r", "150", "-png", "-"], pdf, 20 * 1024 * 1024, timeout.Token);
                var data = configuration["KnowledgeExtraction:TessdataPath"];
                var ocrArgs = !string.IsNullOrWhiteSpace(data) && Path.IsPathFullyQualified(data)
                    ? new[] { "stdin", "stdout", "-l", "fas+eng", "--tessdata-dir", data }
                    : new[] { "stdin", "stdout", "-l", "fas+eng" };
                var scannedText = Encoding.UTF8.GetString(await RunBinary(ocr, ocrArgs, image, 4 * MaxText, timeout.Token)).Trim();
                if (!string.IsNullOrWhiteSpace(scannedText))
                {
                    Append(result, $"[صفحه {page}، OCR]");
                    Append(result, scannedText);
                }
            }
            if (result.Length == 0) throw new KnowledgeExtractionException("متنی در صفحات PDF پیدا نشد یا ابزارهای لازم برای OCR تنظیم نشده‌اند.");
            var notice = ocrPages > 0
                ? "متن PDF و OCR صفحات تصویری استخراج شد؛ متن OCR ممکن است خطا داشته باشد و باید پیش از تأیید بررسی شود."
                : "متن صفحه‌به‌صفحه PDF استخراج شد؛ متن را پیش از تأیید بررسی کنید.";
            if (pagesWithoutOcr > 0) notice += $" OCR برای {pagesWithoutOcr} صفحهٔ بدون متن در دسترس نبود؛ کامل بودن این صفحه‌ها را بررسی کنید.";
            return new(result.ToString(), notice);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new KnowledgeExtractionException("پردازش PDF در زمان مجاز کامل نشد.");
        }
    }
    private static async Task<ExtractedKnowledge> ExtractScannedPdf(byte[] pdf, IConfiguration configuration, CancellationToken ct)
    {
        var info = Tool(configuration, "KnowledgeExtraction:PdfInfoPath");
        var render = Tool(configuration, "KnowledgeExtraction:PdfToPpmPath");
        var ocr = Tool(configuration, "KnowledgeExtraction:TesseractPath");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try {
            var metadata = Encoding.UTF8.GetString(await RunBinary(info, ["-"], pdf, 65536, timeout.Token));
            var match = System.Text.RegularExpressions.Regex.Match(metadata, @"(?m)^Pages:\s*(\d+)\s*$");
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var pages) || pages is < 1 or > 20) throw new KnowledgeExtractionException("PDF اسکن‌شده باید حداکثر ۲۰ صفحه داشته باشد.");
            var result = new StringBuilder();
            for (var page = 1; page <= pages; page++) {
                var image = await RunBinary(render, ["-f", page.ToString(System.Globalization.CultureInfo.InvariantCulture), "-l", page.ToString(System.Globalization.CultureInfo.InvariantCulture), "-r", "150", "-png", "-"], pdf, 20 * 1024 * 1024, timeout.Token);
                var data = configuration["KnowledgeExtraction:TessdataPath"];
                var args = !string.IsNullOrWhiteSpace(data) && Path.IsPathFullyQualified(data) ? new[] { "stdin", "stdout", "-l", "fas+eng", "--tessdata-dir", data } : new[] { "stdin", "stdout", "-l", "fas+eng" };
                var text = Encoding.UTF8.GetString(await RunBinary(ocr, args, image, 4 * MaxText, timeout.Token)).Trim();
                if (!string.IsNullOrWhiteSpace(text)) { Append(result, $"[صفحه {page}]"); Append(result, text); }
            }
            if (result.Length == 0) throw new KnowledgeExtractionException("متنی در صفحات اسکن‌شده پیدا نشد.");
            return new(result.ToString(), "متن صفحات اسکن‌شده با OCR استخراج شد؛ پیش از تأیید، خطاهای تشخیص و ترتیب متن را بررسی کنید.");
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new KnowledgeExtractionException("پردازش PDF اسکن‌شده در زمان مجاز کامل نشد."); }
    }
    private static string Tool(IConfiguration configuration, string key)
    {
        var path = configuration[key];
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path)) throw new KnowledgeExtractionException("ابزارهای PDF و OCR روی سرور کامل تنظیم نشده‌اند.");
        return path;
    }
    private static async Task<byte[]> RunBinary(string executable, string[] arguments, byte[] input, int maxBytes, CancellationToken ct)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try {
            if (!process.Start()) throw new KnowledgeExtractionException("اجرای ابزار استخراج ممکن نشد.");
            var writer = Task.Run(async () => { await process.StandardInput.BaseStream.WriteAsync(input, ct); process.StandardInput.Close(); }, ct);
            var stderr = Drain(process.StandardError, ct);
            using var output = new MemoryStream();
            var reader = Task.Run(async () => { var buffer = new byte[8192]; int count; while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, ct)) > 0) { if (output.Length + count > maxBytes) throw new KnowledgeExtractionException("خروجی ابزار بیش از حد مجاز است."); await output.WriteAsync(buffer.AsMemory(0, count), ct); } }, ct);
            await Task.WhenAll(writer, stderr, reader, process.WaitForExitAsync(ct));
            if (process.ExitCode != 0) throw new KnowledgeExtractionException("پردازش فایل با ابزار OCR انجام نشد.");
            return output.ToArray();
        } catch (System.ComponentModel.Win32Exception) { throw new KnowledgeExtractionException("اجرای ابزار استخراج ممکن نشد."); }
        finally { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
    }
    private static async Task<string> ReadBounded(StreamReader reader, CancellationToken ct)
    {
        var result = new StringBuilder(); var buffer = new char[2048]; int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0) { if (result.Length + read > MaxText) throw new KnowledgeExtractionException("متن استخراج‌شده بیش از ۵۰۰۰۰ نویسه است؛ فایل را به بخش‌های کوچک‌تر تقسیم کنید."); result.Append(buffer, 0, read); }
        return result.ToString();
    }
    private static async Task Drain(StreamReader reader, CancellationToken ct) { var buffer = new char[1024]; while (await reader.ReadAsync(buffer.AsMemory(), ct) > 0) { } }

    public static ExtractedKnowledge Extract(string fileName, byte[] content)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension == ".pdf") throw new KnowledgeExtractionException("استخراج PDF هنوز پیکربندی نشده است؛ برای PDF اسکن‌شده به OCR نیاز است.");
        if (extension == ".png") throw new KnowledgeExtractionException("خواندن متن تصویر به OCR نیاز دارد و هنوز پیکربندی نشده است.");
        if (extension is not (".docx" or ".xlsx")) throw new KnowledgeExtractionException("این قالب پشتیبانی نمی‌شود.");
        try {
            using var stream = new MemoryStream(content, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            if (archive.Entries.Count > 2000 || archive.Entries.Sum(x => x.Length) > 100L * 1024 * 1024) throw new KnowledgeExtractionException("محتوای فایل بیش از حد مجاز است.");
            var builder = new StringBuilder();
            if (extension == ".docx") {
                var document = ReadXml(archive, "word/document.xml");
                XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                foreach (var paragraph in document.Descendants(w + "p")) {
                    var text = string.Concat(paragraph.Descendants(w + "t").Select(x => x.Value));
                    if (!string.IsNullOrWhiteSpace(text)) Append(builder, text.Trim());
                }
            } else {
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var stringsEntry = archive.GetEntry("xl/sharedStrings.xml");
                var shared = stringsEntry is null ? Array.Empty<string>() : ReadXml(archive, "xl/sharedStrings.xml").Descendants(ns + "si").Select(si => string.Concat(si.Descendants(ns + "t").Select(x => x.Value))).ToArray();
                var sheets = archive.Entries.Where(x => x.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) && x.FullName.EndsWith(".xml", StringComparison.Ordinal) && !x.FullName["xl/worksheets/".Length..].Contains('/')).OrderBy(x => x.FullName, StringComparer.Ordinal).Take(101).ToArray();
                if (sheets.Length > 100) throw new KnowledgeExtractionException("تعداد برگه‌ها بیش از حد مجاز است.");
                foreach (var sheet in sheets) {
                    var doc = ReadXml(archive, sheet.FullName); Append(builder, $"[برگه {Path.GetFileNameWithoutExtension(sheet.FullName)}]");
                    foreach (var row in doc.Descendants(ns + "row")) {
                        var cells = new List<string>();
                        foreach (var cell in row.Elements(ns + "c")) {
                            var type = (string?)cell.Attribute("t"); var raw = cell.Element(ns + "v")?.Value ?? "";
                            var value = type == "inlineStr" ? string.Concat(cell.Descendants(ns + "t").Select(x => x.Value)) : raw;
                            if (type == "s") { if (!int.TryParse(raw, out var index) || index < 0 || index >= shared.Length) throw new KnowledgeExtractionException("ارجاع متن برگه معتبر نیست."); value = shared[index]; }
                            if (!string.IsNullOrWhiteSpace(value)) cells.Add($"{(string?)cell.Attribute("r") ?? "?"}: {value.Trim()}");
                        }
                        if (cells.Count > 0) Append(builder, string.Join(" | ", cells));
                    }
                }
            }
            if (builder.Length == 0) throw new KnowledgeExtractionException("متن قابل استخراج پیدا نشد؛ فایل تصویری یا خالی را بررسی کنید.");
            return new(builder.ToString(), extension == ".xlsx" ? "مقادیر خام سلول‌ها استخراج شده‌اند؛ فرمول‌ها، تاریخ‌ها، قالب‌بندی و تصاویر باید دستی بررسی شوند." : "متن بدنه استخراج شد؛ تصاویر، سرصفحه و پاورقی ممکن است نیاز به بررسی جداگانه داشته باشند.");
        } catch (KnowledgeExtractionException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or XmlException or ArgumentException or OverflowException) { throw new KnowledgeExtractionException("ساختار فایل برای استخراج معتبر نیست."); }
    }

    private static XDocument ReadXml(ZipArchive archive, string path)
    {
        var entry = archive.GetEntry(path) ?? throw new KnowledgeExtractionException("بخش موردنیاز فایل پیدا نشد.");
        if (entry.Length > MaxXmlBytes) throw new KnowledgeExtractionException("بخش XML فایل بیش از حد مجاز است.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxXmlBytes });
        return XDocument.Load(reader, LoadOptions.None);
    }
    private static void Append(StringBuilder builder, string value)
    {
        if (value.Length > MaxText - builder.Length - 1) throw new KnowledgeExtractionException("متن استخراج‌شده بیش از ۵۰۰۰۰ نویسه است؛ فایل را به بخش‌های کوچک‌تر تقسیم کنید.");
        builder.AppendLine(value);
    }
}
