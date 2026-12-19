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


    private static readonly SemaphoreSlim Workers = new(2);

    // Optional ClamAV clamscan executable. A configured scanner must finish with
    // exit code zero; neither detections nor scanner failures may pass through.
    internal static async Task ScanAsync(byte[] content, IConfiguration configuration, CancellationToken ct)
    {
        var scanner = configuration["KnowledgeExtraction:ClamScanPath"];
        if (string.IsNullOrWhiteSpace(scanner) && !configuration.GetValue<bool>("KnowledgeExtraction:RequireScan")) return;
        if (string.IsNullOrWhiteSpace(scanner) || !Path.IsPathFullyQualified(scanner) || !File.Exists(scanner))
            throw new KnowledgeExtractionException("مسیر ابزار بررسی سلامت فایل روی سرور تنظیم نشده است.");
        if (!await Workers.WaitAsync(TimeSpan.FromSeconds(2), ct))
            throw new KnowledgeExtractionException("ابزار بررسی فایل مشغول است. کمی بعد دوباره تلاش کنید.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        try { await RunBinary(scanner, ["--no-summary", "--alert-exceeds-max=yes", "-"], content, 8192, limit.Token); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is KnowledgeExtractionException or IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            throw new KnowledgeExtractionException("بررسی سلامت فایل موفق نبود. فایل و وضعیت ابزار ضدبدافزار را بررسی کنید.");
        }
        finally { Workers.Release(); }
    }

    internal static bool ValidPng(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 57 || !bytes.StartsWith(new byte[]{137,80,78,71,13,10,26,10}) ||
            !bytes.Slice(12,4).SequenceEqual("IHDR"u8)) return false;
        int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes[16..]);
        int height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes[20..]);
        if (width is <= 0 or > 12000 || height is <= 0 or > 12000 || (long)width * height > 24000000) return false;
        bool pixels = false;
        for (int i = 8; i <= bytes.Length - 12;)
        {
            int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes[i..]);
            if (length < 0 || length > bytes.Length-i-12) return false;
            var kind = bytes.Slice(i+4,4);
            if (kind.SequenceEqual("IHDR"u8) && (i != 8 || length != 13)) return false;
            if (kind.SequenceEqual("IDAT"u8) && length > 0) pixels = true;
            if (kind.SequenceEqual("IEND"u8)) return pixels && length == 0 && i+12 == bytes.Length;
            i += 12 + length;
        }
        return false;
    }

    public static async Task<ExtractedKnowledge> ExtractAsync(string fileName, byte[] content, IConfiguration configuration, CancellationToken ct, string language = "fas+eng", bool includeImages = false)
    {
        if (language is not ("fas" or "eng" or "fas+eng")) throw new KnowledgeExtractionException("زبان OCR معتبر نیست.");
        if (!await Workers.WaitAsync(TimeSpan.FromSeconds(2), ct))
            throw new KnowledgeExtractionException("پردازش فایل‌های دیگر در جریان است. کمی بعد دوباره تلاش کنید.");
        try
        {
            var extension = Path.GetExtension(fileName).ToLowerInvariant();
            if (extension == ".pdf") return await ExtractPdfPages(content, configuration, ct, language, includeImages);
            if (extension != ".png") return Extract(fileName, content);
            if (!ValidPng(content)) throw new KnowledgeExtractionException("ساختار یا ابعاد تصویر معتبر نیست.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var text = await Recognize(content, configuration, language, timeout.Token);
            if (text.Length == 0) throw new KnowledgeExtractionException("متنی در تصویر پیدا نشد.");
            return new(text, "متن با OCR استخراج شد. نتیجه را پیش از تأیید بررسی کنید.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new KnowledgeExtractionException("استخراج در زمان مجاز کامل نشد.");
        }
        finally { Workers.Release(); }
    }

    public static async Task<byte[]> RenderForVision(byte[] pdf, int page, IConfiguration configuration, CancellationToken ct)
    {
        if (page is < 1 or > 100 || !pdf.AsSpan().StartsWith("%PDF-"u8))
            throw new KnowledgeExtractionException("فایل یا شماره صفحه معتبر نیست.");
        if (!await Workers.WaitAsync(TimeSpan.FromSeconds(2), ct))
            throw new KnowledgeExtractionException("پردازش فایل دیگری در جریان است.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var renderer = Tool(configuration, "KnowledgeExtraction:PdfToPpmPath");
            var number = page.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var image = await RunBinary(renderer, ["-f", number, "-l", number, "-singlefile", "-scale-to", "1600", "-png", "-"],
                pdf, 5 * 1024 * 1024, timeout.Token);
            if (!ValidPng(image)) throw new KnowledgeExtractionException("تصویر صفحه ایجاد نشد. شمارهٔ صفحه را بررسی کنید.");
            return image;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new KnowledgeExtractionException("زمان تبدیل صفحه به تصویر پایان یافت.");
        }
        finally { Workers.Release(); }
    }

    private static async Task<string> Recognize(byte[] image, IConfiguration configuration, string language, CancellationToken ct)
    {
        var ocr = Tool(configuration, "KnowledgeExtraction:TesseractPath");
        var data = configuration["KnowledgeExtraction:TessdataPath"];
        string[] args = ["stdin", "stdout", "-l", language];
        if (!string.IsNullOrWhiteSpace(data))
        {
            if (!Path.IsPathFullyQualified(data) || language.Split('+').Any(code => !File.Exists(Path.Combine(data, code + ".traineddata"))))
                throw new KnowledgeExtractionException("داده‌های زبان انتخابی Tesseract در مسیر تعیین‌شده پیدا نشدند.");
            args = [..args,"--tessdata-dir",data];
        }
        var result = Encoding.UTF8.GetString(await RunBinary(ocr, args, image, 4*MaxText, ct)).Trim();
        if (result.Length > MaxText) throw new KnowledgeExtractionException("متن OCR بیش از ۵۰۰۰۰ نویسه است.");
        return result;
    }

    private static async Task<ExtractedKnowledge> ExtractPdfPages(byte[] pdf, IConfiguration configuration, CancellationToken ct, string language, bool includeImages)
    {
        var info = configuration["KnowledgeExtraction:PdfInfoPath"];
        var render = configuration["KnowledgeExtraction:PdfToPpmPath"];
        var ocr = configuration["KnowledgeExtraction:TesseractPath"];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            if (string.IsNullOrWhiteSpace(info) || !Path.IsPathFullyQualified(info) || !File.Exists(info))
            {
                if (includeImages) throw new KnowledgeExtractionException("برای OCR همهٔ صفحات، مسیر pdfinfo را تنظیم کنید.");
                var text = Encoding.UTF8.GetString(await RunBinary(Tool(configuration, "KnowledgeExtraction:PdfToTextPath"),
                    ["-layout", "-enc", "UTF-8", "-", "-"], pdf, 4 * MaxText, timeout.Token)).Trim();
                if (text.Length == 0) throw new KnowledgeExtractionException("برای OCR فایل اسکن‌شده مسیر pdfinfo را تنظیم کنید.");
                if (text.Length > MaxText) throw new KnowledgeExtractionException("متن PDF بیش از ۵۰۰۰۰ نویسه است.");
                return new(text, "متن PDF استخراج شد. برای شناسایی صفحات اسکن‌شده مسیر pdfinfo را تنظیم کنید.");
            }
            var metadata = Encoding.UTF8.GetString(await RunBinary(info, ["-"], pdf, 65536, timeout.Token));
            var match = System.Text.RegularExpressions.Regex.Match(metadata, @"(?m)^Pages:\s*(\d+)\s*$");
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var pages) || pages is < 1 or > 100)
                throw new KnowledgeExtractionException("PDF باید بین ۱ تا ۱۰۰ صفحه داشته باشد.");

            if (includeImages && pages > 20) throw new KnowledgeExtractionException("برای OCR همهٔ صفحات، فایل را به قسمت‌های حداکثر ۲۰ صفحه‌ای تقسیم کنید.");
            var result = new StringBuilder();
            var ocrPages = 0;
            var pagesWithoutOcr = 0;
            for (var page = 1; page <= pages; page++)
            {
                var args = new[] { "-layout", "-enc", "UTF-8", "-f", page.ToString(System.Globalization.CultureInfo.InvariantCulture), "-l", page.ToString(System.Globalization.CultureInfo.InvariantCulture), "-", "-" };
                var pageText = Encoding.UTF8.GetString(await RunBinary(Tool(configuration, "KnowledgeExtraction:PdfToTextPath"), args, pdf, 4 * MaxText, timeout.Token)).Trim();
                if (!string.IsNullOrWhiteSpace(pageText))
                {
                    Append(result, $"[صفحه {page}]");
                    Append(result, pageText);
                    if (!includeImages) continue;
                }

                if (string.IsNullOrWhiteSpace(render) || !Path.IsPathFullyQualified(render) || !File.Exists(render) || string.IsNullOrWhiteSpace(ocr) || !Path.IsPathFullyQualified(ocr) || !File.Exists(ocr))
                {
                    pagesWithoutOcr++;
                    continue;
                }
                if (++ocrPages > 20) throw new KnowledgeExtractionException("حداکثر ۲۰ صفحه تصویری در هر PDF قابل OCR است.");
                var image = await RunBinary(render, ["-f", page.ToString(System.Globalization.CultureInfo.InvariantCulture), "-l", page.ToString(System.Globalization.CultureInfo.InvariantCulture), "-singlefile", "-scale-to", "2500", "-png", "-"], pdf, 20 * 1024 * 1024, timeout.Token);
                var scannedText = await Recognize(image, configuration, language, timeout.Token);
                if (scannedText.Length == 0) pagesWithoutOcr++;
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
            if (includeImages) notice += " متن OCR هر صفحه را با متن اصلی تطبیق دهید و بخش‌های تکراری را حذف کنید.";
            if (pagesWithoutOcr > 0) notice += $" از {pagesWithoutOcr} صفحه متنی به دست نیامد. کامل بودن این صفحه‌ها را بررسی کنید.";
            return new(result.ToString(), notice);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new KnowledgeExtractionException("پردازش PDF در زمان مجاز کامل نشد.");
        }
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
        start.WorkingDirectory = Path.GetDirectoryName(executable)!;
        // Never forward application credentials to a document processor.
        start.Environment.Clear();
        foreach (string key in new[] { "SystemRoot", "WINDIR", "TEMP", "TMP", "TMPDIR", "LANG", "TESSDATA_PREFIX" })
            if (Environment.GetEnvironmentVariable(key) is { } value) start.Environment[key] = value;
        start.Environment["OMP_THREAD_LIMIT"] = "2";
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try {
            if (!process.Start()) throw new KnowledgeExtractionException("اجرای ابزار استخراج ممکن نشد.");
            using var cancellation = ct.Register(() => {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });
            var writer = Task.Run(async () => {
                try { await process.StandardInput.BaseStream.WriteAsync(input, ct); }
                finally { process.StandardInput.Close(); }
            }, ct);
            var stderr = Drain(process.StandardError, ct);
            using var output = new MemoryStream();
            var reader = Task.Run(async () => { var buffer = new byte[8192]; int count; while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, ct)) > 0) { if (output.Length + count > maxBytes) { process.Kill(entireProcessTree: true); throw new KnowledgeExtractionException("خروجی ابزار بیش از حد مجاز است."); } await output.WriteAsync(buffer.AsMemory(0, count), ct); } }, ct);
            await Task.WhenAll(writer, stderr, reader, process.WaitForExitAsync(ct));
            if (process.ExitCode != 0) throw new KnowledgeExtractionException("پردازش فایل با ابزار OCR انجام نشد.");
            return output.ToArray();
        } catch (System.ComponentModel.Win32Exception) { throw new KnowledgeExtractionException("اجرای ابزار استخراج ممکن نشد."); }
        finally { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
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
        if (value.Length > MaxText - builder.Length - Environment.NewLine.Length) throw new KnowledgeExtractionException("متن استخراج‌شده بیش از ۵۰۰۰۰ نویسه است؛ فایل را به بخش‌های کوچک‌تر تقسیم کنید.");
        builder.AppendLine(value);
    }
}
