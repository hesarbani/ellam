using System.IO.Compression;
using System.Security.Claims;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public static class KnowledgeFileEndpoints
{
    public sealed record DraftInput(string? Title, string? Content);
    private const long MaxFileSize = 10 * 1024 * 1024;
    public static void MapKnowledgeFileEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/products/{productId:guid}/files").RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.AddEndpointFilter(async (context, next) => {
            try { return await next(context); }
            catch (KnowledgeExtractionException exception) { return Results.UnprocessableEntity(new { error = exception.Message }); }
        });
        group.MapGet("/", async (Guid productId, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) => {
            var current = page ?? 1; var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest();
            if (!await db.Products.AsNoTracking().AnyAsync(x => x.Id == productId, ct)) return Results.NotFound();
            var query = db.Set<KnowledgeFile>().AsNoTracking().Where(x => x.ProductId == productId);
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.UploadedAt).ThenBy(x => x.Id).Skip((current - 1) * size).Take(size).Select(x => new { x.Id, x.FileName, x.ContentType, x.Size, x.UploadedAt }).ToListAsync(ct);
            return Results.Ok(new { items, total, page = current, pageSize = size });
        });
        group.MapPost("/", async (Guid productId, HttpRequest request, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) => {
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            if (!request.HasFormContentType) return Results.BadRequest(new { error = "فایل معتبر ارسال کنید." });
            if (!await db.Products.AsNoTracking().AnyAsync(x => x.Id == productId, ct)) return Results.NotFound();
            var form = await request.ReadFormAsync(ct);
            if (form.Files.Count != 1 || form.Files[0].Length is <= 0 or > MaxFileSize) return Results.BadRequest(new { error = "یک فایل با حجم حداکثر ۱۰ مگابایت انتخاب کنید." });
            var file = form.Files[0];
            var fileName = Path.GetFileName(file.FileName.Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 255 || fileName.Any(char.IsControl)) return Results.BadRequest(new { error = "نام فایل معتبر نیست." });
            var extension = Path.GetExtension(fileName).ToLowerInvariant();
            using var buffer = new MemoryStream(); await file.CopyToAsync(buffer, ct);
            if (buffer.Length != file.Length || buffer.Length > MaxFileSize) return Results.BadRequest();
            var content = buffer.ToArray();
            await KnowledgeFileTextExtractor.ScanAsync(content, request.HttpContext.RequestServices.GetRequiredService<IConfiguration>(), ct);
            if (!IsSupported(extension, content, out var contentType)) return Results.BadRequest(new { error = "نوع یا ساختار فایل معتبر نیست؛ PDF، PNG، DOCX و XLSX پشتیبانی می‌شوند." });
            var item = new KnowledgeFile { ProductId = productId, FileName = fileName, ContentType = contentType, Content = content, Size = content.Length, UploadedBy = actor };
            db.Add(item);
            try { await db.SaveChangesAsync(ct); return Results.Ok(new { item.Id, item.FileName, item.ContentType, item.Size, item.UploadedAt }); }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql && sql.Number == 547) { return Results.Conflict(); }
        });
        group.MapGet("/{id:guid}", async (Guid productId, Guid id, HttpContext context, EllamDbContext db, CancellationToken ct) => {
            var item = await db.Set<KnowledgeFile>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ProductId == productId, ct);
            if (item is null) return Results.NotFound();
            context.Response.Headers.XContentTypeOptions = "nosniff";
            await KnowledgeFileTextExtractor.ScanAsync(item.Content, context.RequestServices.GetRequiredService<IConfiguration>(), ct);
            context.Response.Headers.CacheControl = "no-store";
            return Results.File(item.Content, "application/octet-stream", item.FileName);
        });
        group.MapPost("/{id:guid}/extract", async (Guid productId, Guid id, EllamDbContext db, IConfiguration configuration, string? language, bool? includeImages, CancellationToken ct) => {
            var item = await db.Set<KnowledgeFile>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ProductId == productId, ct);
            if (item is null) return Results.NotFound();
            await KnowledgeFileTextExtractor.ScanAsync(item.Content, configuration, ct);
            try { var result = await KnowledgeFileTextExtractor.ExtractAsync(item.FileName, item.Content, configuration, ct, language ?? "fas+eng", includeImages ?? false); return Results.Ok(new { result.Text, result.Notice, item.FileName }); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (KnowledgeExtractionException ex) { return Results.UnprocessableEntity(new { error = ex.Message }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Results.Problem("خواندن فایل یا ابزار استخراج ممکن نیست.", statusCode: 503); }
        });
        group.MapPost("/{id:guid}/describe", async (Guid productId, Guid id, int? page, EllamDbContext db, AiSettingsStore store, HttpRequest request, IConfiguration configuration, CancellationToken ct) => {
            var confirmation = page.HasValue ? $"{id:D}/{page}" : id.ToString("D");
            if (request.Headers["X-Ellam-Image-Confirmation"] != confirmation) return Results.BadRequest(new { error = "ارسال تصویر به تأیید صریح نیاز دارد." });
            var item = await db.Set<KnowledgeFile>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ProductId == productId, ct);
            if (item is null) return Results.NotFound();
            if (item.ContentType != (page.HasValue ? "application/pdf" : "image/png"))
                return Results.BadRequest(new { error = "یکی از صفحات PDF یا یک تصویر PNG را انتخاب کنید." });
            await KnowledgeFileTextExtractor.ScanAsync(item.Content, configuration, ct);
            try {
                var image = page.HasValue
                    ? await KnowledgeFileTextExtractor.RenderForVision(item.Content, page.Value, configuration, ct)
                    : item.Content;
                var description = await KnowledgeImageAnalyzer.Analyze(image, store, ct);
                var text = page.HasValue ? $"[تحلیل تصویری صفحه {page}]\n{description}" : description;
                return Results.Ok(new { text, notice = "این متن پیشنهاد مدل است و ممکن است اشتباه باشد. نمودارها و عددها را پیش از ثبت با منبع تطبیق دهید." });
            }
            catch (KnowledgeExtractionException ex) { return Results.UnprocessableEntity(new { error = ex.Message }); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { return Results.Problem("اتصال به مدل تصویری ممکن نشد؛ تنظیمات و پشتیبانی مدل از تصویر را بررسی کنید.", statusCode: 503); }
        });
        group.MapPost("/{id:guid}/draft", async (Guid productId, Guid id, DraftInput input, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) => {
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Trim().Length > 200 || string.IsNullOrWhiteSpace(input.Content) || input.Content.Trim().Length > 50000) return Results.BadRequest(new { error = "عنوان و متن معتبر لازم است؛ متن حداکثر ۵۰۰۰۰ نویسه است." });
            var source = await db.Set<KnowledgeFile>().AsNoTracking().Where(x => x.Id == id && x.ProductId == productId).Select(x => new { x.Id, x.FileName }).SingleOrDefaultAsync(ct);
            if (source is null) return Results.NotFound();
            var document = new KnowledgeDocument { ProductId = productId, Title = input.Title.Trim(), Content = input.Content.Trim(), UpdatedBy = actor, SourceFileId = source.Id, SourceFileName = source.FileName };
            db.Add(document); db.Add(new KnowledgeDocumentVersion { DocumentId = document.Id, Revision = document.Revision, Title = document.Title, Content = document.Content, Status = document.Status, ActorId = actor, SourceFileId = source.Id, SourceFileName = source.FileName });
            try { await db.SaveChangesAsync(ct); return Results.Ok(new { document.Id, document.Title, document.Status, document.Revision }); }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql && sql.Number == 547) { return Results.Conflict(); }
        });
        group.MapDelete("/{id:guid}", async (Guid productId, Guid id, EllamDbContext db, CancellationToken ct) => await db.Set<KnowledgeFile>().Where(x => x.Id == id && x.ProductId == productId).ExecuteDeleteAsync(ct) == 1 ? Results.NoContent() : Results.NotFound());
    }

    private static bool IsSupported(string extension, byte[] content, out string contentType)
    {
        contentType = "application/octet-stream";
        if (extension == ".pdf" && content.AsSpan().StartsWith("%PDF-"u8)) { contentType = "application/pdf"; return true; }
        if (extension == ".png" && KnowledgeFileTextExtractor.ValidPng(content)) { contentType = "image/png"; return true; }
        if (extension is not (".docx" or ".xlsx")) return false;
        try {
            using var stream = new MemoryStream(content, writable: false); using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            if (archive.Entries.Count is < 1 or > 2000 || archive.Entries.Sum(entry => entry.Length) > 100L * 1024 * 1024) return false;
            if (archive.Entries.Any(entry => entry.FullName.Contains("vbaProject", StringComparison.OrdinalIgnoreCase))) return false;
            var root = extension == ".docx" ? "word/document.xml" : "xl/workbook.xml";
            if (archive.GetEntry("[Content_Types].xml") is null || archive.GetEntry(root) is null) return false;
            contentType = extension == ".docx" ? "application/vnd.openxmlformats-officedocument.wordprocessingml.document" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
            return true;
        } catch (Exception ex) when (ex is InvalidDataException or IOException or OverflowException) { return false; }
    }
}
