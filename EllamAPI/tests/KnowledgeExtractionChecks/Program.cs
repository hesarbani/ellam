using EllamAPI;
using System.Text;
using System.Net;

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
}
static async Task Reject(Func<Task> action)
{
    try { await action(); } catch (KnowledgeExtractionException) { return; }
    throw new Exception("Invalid response accepted.");
}

var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aBGkAAAAASUVORK5CYII=");
Check(KnowledgeFileTextExtractor.ValidPng(image), "PNG");
Check(!KnowledgeFileTextExtractor.ValidPng(image[..^1]), "Truncation");
var large = image.ToArray();
large[16] = 3;
Check(!KnowledgeFileTextExtractor.ValidPng(large), "Pixel limit");
var scanner = new ConfigurationManager();
await KnowledgeFileTextExtractor.ScanAsync(image,scanner,default);
scanner["KnowledgeExtraction:RequireScan"] = "true";
await Reject(() => KnowledgeFileTextExtractor.ScanAsync(image,scanner,default));
scanner["KnowledgeExtraction:ClamScanPath"] = "relative.exe";
await Reject(() => KnowledgeFileTextExtractor.ScanAsync(image,scanner,default));
foreach (var (provider, address, path, body) in new[] {
    ("OpenAICompatible","http://127.0.0.1:8501/v1","http://127.0.0.1:8501/v1/chat/completions","""{"choices":[{"finish_reason":"stop","message":{"content":"تصویر"}}]}"""),
    ("Ollama","http://127.0.0.1:8501","http://127.0.0.1:8501/api/chat","""{"done":true,"message":{"content":"تصویر"}}"""),
    ("OpenAI",null,"https://api.openai.com/v1/responses","""{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"تصویر"}]}]}""")
})
{
    var config = new AiConnectionSettings(provider,"test",null,address);
    using var handler = new Mock(path, body);
    Check(await KnowledgeImageAnalyzer.AnalyzeAsync(image, config, handler, default) == "تصویر", provider);
    foreach (var invalid in new[] { "{}", "[]", "not-json", """{"choices":[]}""", new string('x',66000) })
    {
        using var bad = new Mock(path,invalid);
        await Reject(() => KnowledgeImageAnalyzer.AnalyzeAsync(image,config,bad,default));
    }
}
Console.WriteLine("PNG limits, vision routing and invalid response checks passed (offline).");

if (args.Length != 3) return;
// Arguments: Poppler bin directory, Tesseract executable, fixture/tessdata directory.
// Supply 1200x330 sample.png and sample.jpg bearing the Persian word for product.
var settings = new ConfigurationManager();
settings["KnowledgeExtraction:PdfToTextPath"] = Path.Combine(args[0],"pdftotext.exe");
settings["KnowledgeExtraction:PdfInfoPath"] = Path.Combine(args[0],"pdfinfo.exe");
settings["KnowledgeExtraction:PdfToPpmPath"] = Path.Combine(args[0],"pdftoppm.exe");
settings["KnowledgeExtraction:TesseractPath"] = args[1];
settings["KnowledgeExtraction:TessdataPath"] = args[2];
var jpg = File.ReadAllBytes(Path.Combine(args[2],"sample.jpg"));
var pdf = new MemoryStream();
void Add(string s) => pdf.Write(Encoding.ASCII.GetBytes(s));
var offsets = new List<long>();
void Obj(string s) { offsets.Add(pdf.Position); Add($"{offsets.Count} 0 obj\n{s}\nendobj\n"); }
void Stream(string command) => Obj($"<< /Length {command.Length} >>\nstream\n{command}\nendstream");
Add("%PDF-1.4\n");
Obj("<< /Type /Catalog /Pages 2 0 R >>");
Obj("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>");
Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 1200 330] /Resources << /Font << /F 5 0 R >> >> /Contents 6 0 R >>");
Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 1200 330] /Resources << /XObject << /Im 8 0 R >> >> /Contents 7 0 R >>");
Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
Stream("BT /F 30 Tf 90 200 Td (Ellam text) Tj ET");
Stream("q 1200 0 0 330 0 0 cm /Im Do Q");
offsets.Add(pdf.Position);
Add($"8 0 obj\n<< /Type /XObject /Subtype /Image /Width 1200 /Height 330 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpg.Length} >>\nstream\n");
pdf.Write(jpg);
Add("\nendstream\nendobj\n");
var xref = pdf.Position;
Add("xref\n0 9\n0000000000 65535 f \n");
foreach(var offset in offsets) Add($"{offset:D10} 00000 n \n");
Add($"trailer\n<< /Size 9 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
await Reject(() => KnowledgeFileTextExtractor.ExtractAsync("invalid.png", image, settings, default, "../eng"));
var mixed = await KnowledgeFileTextExtractor.ExtractAsync("mixed.pdf",pdf.ToArray(),settings,default,"fas");
var pageImage = await KnowledgeFileTextExtractor.RenderForVision(pdf.ToArray(),2,settings,default);
Check(KnowledgeFileTextExtractor.ValidPng(pageImage), "PDF page image for vision");
await Reject(() => KnowledgeFileTextExtractor.RenderForVision(pdf.ToArray(),0,settings,default));
await Reject(() => KnowledgeFileTextExtractor.RenderForVision(pdf.ToArray(),3,settings,default));
Console.WriteLine(mixed.Text);
Check(mixed.Text.Contains("Ellam text") && mixed.Text.Contains("محصول") && mixed.Text.Contains("فروش"), "Mixed PDF OCR");
var png = await KnowledgeFileTextExtractor.ExtractAsync("sample.png", File.ReadAllBytes(Path.Combine(args[2],"sample.png")),settings,default,"fas");
Check(png.Text.Contains("محصول") && png.Text.Contains("فروش"), "PNG OCR");
Console.WriteLine("Mixed PDF and Persian PNG OCR checks passed.");

sealed class Mock(string uri, string body) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if(request.RequestUri?.AbsoluteUri != uri) throw new Exception("Unexpected destination");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}

namespace EllamAPI
{
    public sealed record AiConnectionSettings(string Provider,string Model,string? ApiKey,string? LocalAddress);
    public sealed class AiSettingsStore
    {
        public Task<AiConnectionSettings?> GetForAnalysisAsync(CancellationToken ct) => throw new NotSupportedException();
    }
}
