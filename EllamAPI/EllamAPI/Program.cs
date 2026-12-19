using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Application;
using Infrastrcuture;
using EllamAPI;
using EllamAPI.BackgroundJobs;
using Domain;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
// The default Windows Event Log provider can throw when the process token cannot
// write to the .NET Runtime source, masking the original request exception and
// resetting the Kestrel connection. Keep application diagnostics on stdout.
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => {
    options.IncludeScopes = false;
    options.UseUtcTimestamp = true;
    options.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
});
// Diagnostics generated below the app can contain SQL, query strings or credentials.
foreach (var category in new[] { "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore.Hosting.Diagnostics",
    "Microsoft.AspNetCore.Diagnostics", "Microsoft.AspNetCore.Authentication", "Microsoft.AspNetCore.Server.Kestrel",
    "Microsoft.IdentityModel", "System.Net.Http.HttpClient" })
    builder.Logging.AddFilter(category, LogLevel.None);
builder.Services.AddSingleton<InfrastructureMonitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<InfrastructureMonitor>());
// Uploads have their own bounded limit; other requests retain the smaller JSON limit.
const long maxRequestBodyBytes = 1024 * 1024;
const long maxUploadBodyBytes = 11 * 1024 * 1024;
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = maxUploadBodyBytes);
builder.Services.Configure<IISServerOptions>(options => options.MaxRequestBodySize = maxUploadBodyBytes);
var connection = builder.Configuration.GetConnectionString("Ellam") ?? throw new InvalidOperationException("ConnectionStrings:Ellam is required.");
if (!builder.Environment.IsDevelopment())
{
    var proxyAddresses = builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
    if (proxyAddresses.Length == 0 || proxyAddresses.Any(value => !System.Net.IPAddress.TryParse(value, out _)))
        throw new InvalidOperationException("Production requires ForwardedHeaders:KnownProxies with the exact IP address(es) of the TLS-terminating reverse proxy.");
    builder.Services.Configure<ForwardedHeadersOptions>(options => {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var value in proxyAddresses.Distinct(StringComparer.OrdinalIgnoreCase))
            options.KnownProxies.Add(System.Net.IPAddress.Parse(value));
        options.ForwardLimit = 1;
        options.RequireHeaderSymmetry = true;
    });
    // TLS terminates at the explicitly trusted proxy; direct clear-text requests
    // still fail below, and headers from non-trusted peers are ignored.
    builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);
    var sqlConnection = new SqlConnectionStringBuilder(connection);
    if (!sqlConnection.Encrypt || sqlConnection.TrustServerCertificate)
        throw new InvalidOperationException("Production SQL connections must use Encrypt=True and TrustServerCertificate=False.");
    var aiSecretsDirectory = builder.Configuration["AiSettings:Directory"];
    if (string.IsNullOrWhiteSpace(aiSecretsDirectory) || !Path.IsPathFullyQualified(aiSecretsDirectory))
        throw new InvalidOperationException("Production requires AiSettings:Directory to be an absolute, access-controlled persistent path for DPAPI-encrypted provider secrets.");
}
var jwtKey = builder.Configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key must be supplied securely via user secrets or environment variables.");
if (Encoding.UTF8.GetByteCount(jwtKey) < 32) throw new InvalidOperationException("Jwt:Key must be at least 32 bytes.");
var frontendOrigin = builder.Configuration["Frontend:Origin"];
if (string.IsNullOrWhiteSpace(frontendOrigin) && builder.Environment.IsDevelopment()) frontendOrigin = "http://localhost:3000";
if (string.IsNullOrWhiteSpace(frontendOrigin) || !Uri.TryCreate(frontendOrigin, UriKind.Absolute, out var originUri) ||
    (originUri.Scheme != Uri.UriSchemeHttps && (!builder.Environment.IsDevelopment() || originUri.Scheme != Uri.UriSchemeHttp)) ||
    !string.IsNullOrEmpty(originUri.UserInfo) || originUri.AbsolutePath != "/" || !string.IsNullOrEmpty(originUri.Query) || !string.IsNullOrEmpty(originUri.Fragment) ||
    !string.Equals(frontendOrigin.TrimEnd('/'), originUri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Frontend:Origin must be an exact HTTPS origin outside Development.");
frontendOrigin = originUri.GetLeftPart(UriPartial.Authority);
var issuer = builder.Configuration["Jwt:Issuer"] ?? "Ellam";
var audience = builder.Configuration["Jwt:Audience"] ?? "Ellam.Web";
builder.Services.AddDbContext<EllamDbContext>(options => options.UseSqlServer(connection).AddInterceptors(new ReadCommittedConnectionInterceptor()));
builder.Services.AddIdentityCore<IdentityUser>(options => { options.Password.RequiredLength = 12; options.Lockout.MaxFailedAccessAttempts = 5; options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15); options.Lockout.AllowedForNewUsers = true; }).AddRoles<IdentityRole>().AddEntityFrameworkStores<EllamDbContext>();
builder.Services.AddScoped<ICampaignRepository, CampaignRepository>();
builder.Services.AddScoped<CampaignCommands>();
builder.Services.AddSingleton(ChannelTransport.Default);
builder.Services.AddSingleton<IDeliveryProvider, SandboxDeliveryProvider>();
builder.Services.AddScoped<CampaignSandboxDeliveryHandler>();
builder.Services.AddScoped<CampaignQueries>();
builder.Services.AddScoped<ICampaignReviewHistory, CampaignReviewHistory>();
builder.Services.AddScoped<ICatalogRepository, CatalogRepository>();
builder.Services.AddScoped<IProductKnowledgeRepository, ProductKnowledgeRepository>();
builder.Services.AddScoped<ProductKnowledgeService>();
builder.Services.AddSingleton<AiSettingsStore>();
builder.Services.AddSingleton<LocalEmbeddings>();
builder.Services.AddScoped<SourceAccessStore>();
builder.Services.AddScoped<ProductAiAnalyzer>();
builder.Services.AddScoped<ProductQuestionGenerator>();
builder.Services.AddScoped<CatalogCommands>();
builder.Services.AddScoped<CatalogQueries>();
builder.Services.AddScoped<IDiscoverySourceRepository, DiscoverySourceRepository>();
builder.Services.AddScoped<DiscoverySourceCommands>();
builder.Services.AddScoped<DiscoverySourceQueries>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IContactRepository>(services => new ContactRepository(
    services.GetRequiredService<EllamDbContext>(),
    services.GetRequiredService<IHttpContextAccessor>().HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier)));
builder.Services.AddScoped<ContactCommands>();
builder.Services.AddScoped<ContactQueries>();
builder.Services.AddScoped<IContactPermissionRepository, ContactPermissionRepository>();
builder.Services.AddScoped<IContactConsentEvaluator, ContactConsentEvaluator>();
builder.Services.AddScoped<ContactPermissionService>();
builder.Services.AddScoped<IJobQueue, SqlJobQueue>();
builder.Services.AddScoped<CrawlHandler>();
builder.Services.AddScoped<IDivarListingRunner, DivarListingRunner>();
builder.Services.AddScoped<IDivarAdRunner, DivarAdRunner>();
builder.Services.AddSingleton<DivarContinuousSession>(services => new DivarContinuousSession(services.GetRequiredService<IConfiguration>(), services.GetRequiredService<IWebHostEnvironment>()));
builder.Services.AddScoped<DivarScheduledDiscovery>();
builder.Services.AddScoped<DivarScheduledAdvertisement>();
builder.Services.AddScoped<BusinessAiHandler>();
builder.Services.AddScoped<SiteStructureHandler>();
builder.Services.AddSingleton(new JobHandlerRegistration(SiteStructureHandler.Kind, typeof(SiteStructureHandler), true, MaxAttempts: 2, LeaseSeconds: 60, Concurrency: 1));
builder.Services.AddSingleton(new JobHandlerRegistration(BusinessAiHandler.Kind, typeof(BusinessAiHandler), true, MaxAttempts: 2, LeaseSeconds: 60, Concurrency: 1));
builder.Services.AddSingleton(new JobHandlerRegistration(CrawlHandler.Kind, typeof(CrawlHandler), true, MaxAttempts: 10, LeaseSeconds: 60, Concurrency: builder.Configuration.GetValue("Crawl:ConcurrentSources", 4)));
builder.Services.AddSingleton(new JobHandlerRegistration(DivarScheduledDiscovery.Kind, typeof(DivarScheduledDiscovery), true, MaxAttempts: 5, LeaseSeconds: 60, Concurrency: 1));
builder.Services.AddSingleton(new JobHandlerRegistration(DivarScheduledAdvertisement.Kind, typeof(DivarScheduledAdvertisement), true, MaxAttempts: 5, LeaseSeconds: 60, Concurrency: 1));
builder.Services.AddSingleton(new JobHandlerRegistration(CampaignSandboxDeliveryHandler.Kind, typeof(CampaignSandboxDeliveryHandler), false, MaxAttempts: 3, LeaseSeconds: 60, Concurrency: 1));
builder.Services.AddScoped<IJobMonitoring, JobMonitoring>();
builder.Services.AddScoped<IJobReviews, JobReviews>();
builder.Services.AddHostedService<JobWorker>();
builder.Services.AddHostedService<DivarScheduleDispatcher>();
builder.Services.AddScoped<IDashboardQuery, DashboardQuery>();
builder.Services.AddScoped<IPagedLists, PagedLists>();
builder.Services.AddScoped<IAuditQuery, AuditQuery>();
builder.Services.AddScoped<ISalesTaskRepository, SalesTaskRepository>();
builder.Services.AddScoped<SalesTaskCommands>();
builder.Services.AddScoped<SalesTaskQueries>();
builder.Services.AddScoped<IOpportunityRepository, OpportunityRepository>();
builder.Services.AddScoped<OpportunityCommands>();
builder.Services.AddScoped<OpportunityQueries>();
builder.Services.AddScoped<IStoredPages, StoredPages>();
builder.Services.AddScoped<IDiscoveryPreview>(services => new PythonDiscoveryPreview(builder.Configuration["Agent:PythonExecutable"] ?? "py", Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "agents")),
    (host, seconds, ct) => DomainRequestThrottle.RetryPolicyAsync(services.GetRequiredService<EllamDbContext>(), host, seconds, ct)));
builder.Services.AddSingleton<BrowserSessions>();
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options => { options.TokenValidationParameters = new TokenValidationParameters { ValidateIssuer = true, ValidIssuer = issuer, ValidateAudience = true, ValidAudience = audience, ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)), ValidateLifetime = true, ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.FromSeconds(30), RoleClaimType = ClaimTypes.Role }; options.Events = new JwtBearerEvents { OnMessageReceived = context => { if (string.IsNullOrEmpty(context.Token) && context.Request.Cookies.TryGetValue("ellam_access", out var token)) context.Token = token; return Task.CompletedTask; }, OnTokenValidated = async context => { var id = context.Principal?.FindFirstValue(JwtRegisteredClaimNames.Jti); var userId = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier); if (!Guid.TryParse(id, out var sessionId) || string.IsNullOrEmpty(userId)) { context.Fail("Invalid session."); return; } var db = context.HttpContext.RequestServices.GetRequiredService<EllamDbContext>(); var active = await db.AuthSessions.AsNoTracking().AnyAsync(s => s.Id == sessionId && s.UserId == userId && s.RevokedAt == null && s.ExpiresAt > DateTimeOffset.UtcNow); if (!active) { context.Fail("Session expired or revoked."); return; } var users = context.HttpContext.RequestServices.GetRequiredService<UserManager<IdentityUser>>(); var user = await users.FindByIdAsync(userId); if (user is null || await users.IsLockedOutAsync(user)) { context.Fail("Account unavailable."); return; } var currentRoles = await users.GetRolesAsync(user); var tokenRoles = context.Principal!.FindAll(ClaimTypes.Role).Select(c => c.Value); if (!currentRoles.Order().SequenceEqual(tokenRoles.Order())) context.Fail("Role membership changed."); } }; });
builder.Services.AddAuthorization();
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy.WithOrigins(frontendOrigin).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
// Partition by the transport peer, never by an untrusted forwarding header. If
// deployed behind a proxy, configure an edge limiter as well: all traffic here
// otherwise shares the proxy's address. This limiter is per application process.
builder.Services.AddRateLimiter(options => {
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) => { context.HttpContext.Response.Headers.RetryAfter = "60"; return ValueTask.CompletedTask; };
    foreach (var (policy, limit) in new[] { ("visitor", 90), ("channel-hook", 300) })
        options.AddPolicy(policy, context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("login", context => {
        var address = context.Connection.RemoteIpAddress;
        var key = address is null ? "unknown" : (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions {
            PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
        });
    });
});
builder.Services.AddEndpointsApiExplorer(); builder.Services.AddSwaggerGen();
var app = builder.Build();
if (!app.Environment.IsDevelopment()) app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    var secretDirectory = builder.Configuration["AiSettings:Directory"]!;
    Directory.CreateDirectory(secretDirectory);
    if (!OperatingSystem.IsWindows())
        throw new InvalidOperationException("Production AI secrets require Windows DPAPI on this deployment.");
}
InfrastructureMonitor.Install(app);
app.Use(async (context, next) => {
    var path = context.Request.Path.Value ?? "";
    var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
    var isUpload = HttpMethods.IsPost(context.Request.Method) && segments.Length == 5 && segments[0] == "api" && segments[1] == "v1" && segments[2] == "products" && Guid.TryParse(segments[3], out _) && segments[4] == "files";
    var limit = isUpload ? maxUploadBodyBytes : maxRequestBodyBytes;
    if (context.Request.ContentLength > limit) { context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge; return; }
    var feature = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = limit;
    await next();
});

if (args.Contains("--initialize-production"))
{
    if (!app.Environment.IsProduction()) throw new InvalidOperationException("Production initialization requires the Production environment.");
    using var scope = app.Services.CreateScope();
    await ProductionBootstrap.InitializeAsync(scope.ServiceProvider, builder.Configuration);
    return;
}

if (args.Contains("--migrate"))
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Automatic migration is only available in Development.");
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<EllamDbContext>().Database.MigrateAsync();
    Console.WriteLine("Database migrations applied.");
    return;
}
if (args.Contains("--reset-owner-password"))
{
    await OwnerPasswordResetCommand.RunAsync(app.Services);
    return;
}
if (args.Contains("--initialize"))
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Initialization is only available in Development.");
    var username = builder.Configuration["Bootstrap:Username"] ?? throw new InvalidOperationException("Set Bootstrap:Username via user secrets.");
    var password = builder.Configuration["Bootstrap:Password"] ?? throw new InvalidOperationException("Set Bootstrap:Password via user secrets.");
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<EllamDbContext>();
    await db.Database.MigrateAsync();
    var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
    var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
    foreach (var role in AppRoles.All) if (!await roles.RoleExistsAsync(role)) { var created = await roles.CreateAsync(new IdentityRole(role)); if (!created.Succeeded) throw new InvalidOperationException(string.Join("; ", created.Errors.Select(e => e.Description))); }
    if (!await users.Users.AnyAsync()) { var user = new IdentityUser { UserName = username, LockoutEnabled = true }; var allowWeak = builder.Configuration.GetValue<bool>("Bootstrap:AllowWeakPassword"); IdentityResult created; if (allowWeak) { created = await users.CreateAsync(user); if (created.Succeeded) { user.PasswordHash = users.PasswordHasher.HashPassword(user, password); created = await users.UpdateAsync(user); if (!created.Succeeded) await users.DeleteAsync(user); } } else created = await users.CreateAsync(user, password); if (!created.Succeeded) throw new InvalidOperationException(string.Join("; ", created.Errors.Select(e => e.Description))); var added = await users.AddToRoleAsync(user, AppRoles.Owner); if (!added.Succeeded) { await users.DeleteAsync(user); throw new InvalidOperationException("Could not assign owner role."); } Console.WriteLine("Initial owner created. Remove bootstrap secrets after initialization."); }
    else Console.WriteLine("Users already exist; no bootstrap account was created.");
    return;
}
if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }
app.Use(async (context, next) => {
    if (!app.Environment.IsDevelopment() && !context.Request.IsHttps)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = "HTTPS is required." });
        return;
    }
    await next();
});
app.UseCors(); app.UseRateLimiter();
app.Use(async (context, next) => { if ((context.Request.Cookies.ContainsKey("ellam_access") || context.Request.Path.StartsWithSegments("/api/v1/auth/login")) && !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && !HttpMethods.IsOptions(context.Request.Method) && !string.Equals(context.Request.Headers.Origin.ToString(), frontendOrigin, StringComparison.OrdinalIgnoreCase)) { context.Response.StatusCode = StatusCodes.Status403Forbidden; return; } await next(); });
app.UseAuthentication(); app.UseAuthorization();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }));
app.MapGet("/health/ready", async (EllamDbContext db, HttpContext context) => {
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
    timeout.CancelAfter(TimeSpan.FromSeconds(5));
    try {
        if (!await db.Database.CanConnectAsync(timeout.Token) || (await db.Database.GetPendingMigrationsAsync(timeout.Token)).Any())
            return Results.Json(new { status = "not_ready" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        return Results.Ok(new { status = "ready" });
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { throw; }
    catch (Exception) { return Results.Json(new { status = "not_ready" }, statusCode: StatusCodes.Status503ServiceUnavailable); }
});
app.MapAuthEndpoints(issuer, audience, jwtKey);
app.MapCrawlEndpoints();
app.MapCrawlScheduleEndpoints();
app.MapSourcePageIndexEndpoints();
app.MapWebsiteProfileEndpoints();
app.MapSiteStructureEndpoints();
app.MapExtractedEntityEndpoints();
app.MapUserManagementEndpoints();
app.MapCampaignEndpoints();
app.MapCommunicationEndpoints();
app.MapCatalogEndpoints();
app.MapKnowledgeDocumentEndpoints();
app.MapKnowledgeRetrieval();
app.MapKnowledgeFileEndpoints();
app.MapAiSettingsEndpoints();
app.MapWorkspaceSettingsEndpoints();
app.MapBusinessAiPolicyEndpoints();
app.MapDiscoverySourceEndpoints();
app.MapSourceAccessEndpoints();
app.MapBrowserSessionEndpoints();
app.MapSourceAdvertisementEndpoints();
app.MapBusinessCategoryEndpoints();
app.MapContactEndpoints();
app.MapContactPermissionEndpoints();
app.MapCustomerSegmentEndpoints();
app.MapPagedListEndpoints();
app.MapJobMonitoringEndpoints();
app.MapWorkspaceViews();
app.MapSalesTaskEndpoints();
app.MapOpportunityEndpoints();
app.MapReportEndpoints();
app.Run();

public sealed record LoginRequest(string Username, string Password);
public sealed record CreateUserRequest(string Username, string Password, string Role);
public sealed record CampaignRevisionRequest(int Revision);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public static class AppRoles { public const string Owner = "Owner", Admin = "Admin", Sales = "Sales", Analyst = "Analyst", Auditor = "Auditor", Technical = "Technical"; public static readonly string[] All = [Owner, Admin, Sales, Analyst, Auditor, Technical]; }

