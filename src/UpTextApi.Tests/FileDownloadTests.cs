using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using UpTextApi.Configuration;
using UpTextApi.Endpoints;
using UpTextApi.Services;

namespace UpTextApi.Tests;

public class FileDownloadTests
{
    private const string Secret = "file-tests-shared-signing-key-at-least-32-bytes-long";
    private static IConfiguration Config(string secret = Secret) => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["JWT_SECRET"] = secret, ["JWT_ISSUER"] = "tests", ["JWT_AUDIENCE"] = "tests" }).Build();
    private static FileUrlSigner Signer(TimeProvider? clock = null, string secret = Secret) => new(Config(secret), new Secrets(), clock ?? TimeProvider.System);
    private static readonly FileReference File = new("attachments", "same-path");

    [Test]
    public void Grant_IsScopedTamperProofAndReadableAcrossInstances()
    {
        var signer = Signer();
        var (token, expires) = signer.Sign("crmapi", "tenant-a", File, DateTimeOffset.UtcNow.AddHours(1));
        var grant = Signer().Validate(token, "crmapi");
        Assert.Multiple(() =>
        {
            Assert.That(grant?.Tenant, Is.EqualTo("tenant-a"));
            Assert.That(grant?.ObjectPath, Is.EqualTo("same-path"));
            Assert.That(grant?.BucketId, Is.EqualTo("attachments"));
            Assert.That(expires, Is.InRange(DateTimeOffset.UtcNow.AddMinutes(4), DateTimeOffset.UtcNow.AddMinutes(6)));
            Assert.That(signer.Validate(token, "another-service"), Is.Null);
            Assert.That(Signer(secret: Secret + "different").Validate(token, "crmapi"), Is.Null);
            Assert.That(signer.Validate("A" + token[1..], "crmapi"), Is.Null);
            Assert.That(signer.Validate(token + "A", "crmapi"), Is.Null);
            Assert.That(signer.Validate("not-a-token", "crmapi"), Is.Null);
            Assert.That(signer.Validate(null, "crmapi"), Is.Null);
        });
    }

    [Test]
    public void ExpiredGrantFailsAndLifetimeCannotExceedActorJwt()
    {
        var clock = new Clock(DateTimeOffset.UtcNow);
        var signer = Signer(clock);
        var actorExpires = clock.Now.AddSeconds(20);
        var signed = signer.Sign("crmapi", "tenant-a", File, actorExpires);
        Assert.That(signed.ExpiresAt.ToUnixTimeSeconds(), Is.EqualTo(actorExpires.ToUnixTimeSeconds()));
        clock.Now = signed.ExpiresAt;
        Assert.That(signer.Validate(signed.Token, "crmapi"), Is.Null);
    }

    [TestCase(null)]
    [TestCase("invalid")]
    public async Task SigningWithoutValidJwt_DoesNotReadDatabase(string? token)
    {
        var context = Context(token);
        var store = new Store();
        var result = await FileDownloads.SignAsync("crmapi", new([File]), context, Config(), new Resolver(), store, Signer(), default);
        Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(401));
        Assert.That(store.Calls, Is.Zero);
    }

    [Test]
    public async Task SigningOnlyAuthorizesCurrentTenantAndDoesNotRevealMissingObjects()
    {
        var token = JwtHelper.CreateToken("{\"tenant\":\"tenant-a\",\"service\":\"crmapi\"}", new Dictionary<string, string>(), Config());
        var context = Context(token);
        var store = new Store();
        var missing = new FileReference("attachments", "missing-or-other-tenant");
        var result = await FileDownloads.SignAsync("crmapi", new([File, missing]), context, Config(), new Resolver(), store, Signer(), default);
        await result.ExecuteAsync(context);
        using var document = System.Text.Json.JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
        var files = document.RootElement.GetProperty("files");
        Assert.Multiple(() =>
        {
            Assert.That(store.LastTenant, Is.EqualTo("tenant-a"));
            Assert.That(files[0].GetProperty("url").GetString(), Does.StartWith("/crmapi/files/content?token="));
            Assert.That(files[1].GetProperty("url").ValueKind, Is.EqualTo(System.Text.Json.JsonValueKind.Null));
            Assert.That(context.Response.Headers.CacheControl.ToString(), Is.EqualTo("private, no-store"));
        });
    }

    [TestCase(null)]
    [TestCase("another-service")]
    public async Task WrongOrMissingJwtService_CannotAuthorizeFiles(string? actorService)
    {
        var claims = new Dictionary<string, string>();
        if (actorService is not null) claims["service"] = actorService;
        var token = JwtHelper.CreateToken("{\"tenant\":\"tenant-a\"}", claims, Config());
        var store = new Store();
        var result = await FileDownloads.SignAsync("crmapi", new([File]), Context(token), Config(), new Resolver(), store, Signer(), default);
        Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(403));
        Assert.That(store.Calls, Is.Zero);
    }

    [Test]
    public async Task BatchLimitsAreEnforcedBeforeDatabaseAccess()
    {
        var token = JwtHelper.CreateToken("{\"tenant\":\"tenant-a\",\"service\":\"crmapi\"}", new Dictionary<string, string>(), Config());
        var store = new Store();
        var result = await FileDownloads.SignAsync("crmapi", new(Enumerable.Repeat(File, 101).ToArray()), Context(token), Config(), new Resolver(), store, Signer(), default);
        Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(400));
        Assert.That(store.Calls, Is.Zero);
    }

    [Test]
    public async Task Download_UsesSignedTenantInsteadOfQueryParametersAndDoesNotNeedJwt()
    {
        var signed = Signer().Sign("crmapi", "tenant-a", File, DateTimeOffset.UtcNow.AddHours(1));
        var context = Context();
        context.Request.QueryString = new("?token=" + signed.Token + "&tenant=tenant-b&object_path=other");
        var store = new Store();
        var result = await FileDownloads.DownloadAsync("crmapi", context, new Resolver(), new FileStorage(new Resolver(), store), Signer(), default);
        Assert.Multiple(() =>
        {
            Assert.That(store.LastTenant, Is.EqualTo("tenant-a"));
            Assert.That(store.LastFile, Is.EqualTo(File));
            Assert.That(((IFileHttpResult)result).ContentType, Is.EqualTo("image/png"));
            Assert.That(context.Response.Headers["Referrer-Policy"].ToString(), Is.EqualTo("no-referrer"));
        });
    }

    [TestCase("text/html")]
    [TestCase("image/svg+xml")]
    public async Task ActiveContent_IsForcedToDownload(string contentType)
    {
        var signed = Signer().Sign("crmapi", "tenant-a", File, DateTimeOffset.UtcNow.AddHours(1));
        var context = Context();
        context.Request.QueryString = new("?token=" + signed.Token);
        var result = await FileDownloads.DownloadAsync("crmapi", context, new Resolver(), new FileStorage(new Resolver(), new Store { ContentType = contentType }), Signer(), default);
        Assert.That(((IFileHttpResult)result).ContentType, Is.EqualTo("application/octet-stream"));
        Assert.That(((IFileHttpResult)result).FileDownloadName, Is.EqualTo("download"));
    }

    [Test]
    public async Task UnsignedOrExpiredDownload_DoesNotReadDatabase()
    {
        var store = new Store();
        var context = Context();
        var result = await FileDownloads.DownloadAsync("crmapi", context, new Resolver(), new FileStorage(new Resolver(), store), Signer(), default);
        Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(401));
        Assert.That(store.Calls, Is.Zero);
    }

    [TestCase("GET")]
    [TestCase("get")]
    public async Task LegacyRoute_IsClosedEvenBeforeSqlMigration(string method)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var executor = new SqlWebApiExecutor(new Resolver(), cache, Config(), new Log(), NullLogger<SqlWebApiExecutor>.Instance, new EnvironmentStub());
        var context = Context();
        context.Request.Method = method;
        var result = await executor.ExecuteAsync(context.Request, "crmapi", "ObJeCtS", "attachments", null, default);
        await result.ExecuteAsync(context);
        Assert.That(context.Response.StatusCode, Is.EqualTo(410));
    }

    [Test]
    public async Task Routes_IncludeRootAndSwaAliases()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = Path.GetTempPath(), Args = [] });
        builder.Services.AddSingleton<IServiceConfigResolver>(new Resolver());
        builder.Services.AddSingleton<ISqlFileStore>(new Store());
        builder.Services.AddSingleton<IFileStorage, FileStorage>();
        builder.Services.AddSingleton(Signer());
        await using var app = builder.Build();
        app.MapFileDownloads();
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
        Assert.That(endpoints.Select(endpoint => endpoint.RoutePattern.RawText), Is.EquivalentTo(new[] {
            "/{service}/files/download-urls", "/{service}/files/content", "/swa/{service}/files/download-urls", "/swa/{service}/files/content" }));
    }

    [TestCase("/crmapi/files/download-urls")]
    [TestCase("/swa/crmapi/files/download-urls")]
    public async Task SigningRoute_BindsRealJsonBodyAndPreservesAlias(string path)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = Path.GetTempPath(), Args = [] });
        builder.Services.AddSingleton<IConfiguration>(Config());
        builder.Services.AddSingleton<IServiceConfigResolver>(new Resolver());
        builder.Services.AddSingleton<ISqlFileStore>(new Store());
        builder.Services.AddSingleton<IFileStorage, FileStorage>();
        builder.Services.AddSingleton(Signer());
        await using var app = builder.Build();
        app.MapFileDownloads();
        var rawPattern = path.StartsWith("/swa/") ? "/swa/{service}/files/download-urls" : "/{service}/files/download-urls";
        var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Single(endpoint => endpoint.RoutePattern.RawText == rawPattern);
        var token = JwtHelper.CreateToken("{\"tenant\":\"tenant-a\",\"service\":\"crmapi\"}", new Dictionary<string, string>(), Config());
        var context = Context(token);
        context.RequestServices = app.Services;
        context.Request.Path = path;
        context.Request.RouteValues["service"] = "crmapi";
        var bytes = System.Text.Encoding.UTF8.GetBytes("{\"files\":[{\"bucketId\":\"attachments\",\"objectPath\":\"same-path\"}]}");
        context.Request.Body = new MemoryStream(bytes);
        context.Request.ContentType = "application/json";
        context.Request.ContentLength = bytes.Length;
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyFeature());
        await endpoint.RequestDelegate!(context);
        var body = System.Text.Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
        Assert.That(context.Response.StatusCode, Is.EqualTo(200));
        Assert.That(body, Does.Contain(path.Replace("download-urls", "content") + "?token="));
    }

    private static DefaultHttpContext Context(string? token = null)
    {
        var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = "POST";
        context.Request.Path = "/crmapi/files/download-urls";
        if (token is not null) context.Request.Headers.Authorization = "Bearer " + token;
        context.Response.Body = new MemoryStream();
        return context;
    }

    private sealed class Store : ISqlFileStore
    {
        public Task CreateAsync(string service, string tenant, NewStoredFile file, CancellationToken ct) => throw new NotSupportedException();
        public int Calls;
        public string? LastTenant;
        public FileReference? LastFile;
        public string ContentType = "image/png";
        public Task<IReadOnlySet<FileReference>> FindAsync(string service, string tenant, IReadOnlyList<FileReference> files, CancellationToken ct)
        {
            Calls++; LastTenant = tenant;
            return Task.FromResult<IReadOnlySet<FileReference>>(tenant == "tenant-a" ? new HashSet<FileReference> { File } : new HashSet<FileReference>());
        }
        public Task<StoredSqlFile?> ReadAsync(string service, string tenant, FileReference file, CancellationToken ct)
        {
            Calls++; LastTenant = tenant; LastFile = file;
            return Task.FromResult<StoredSqlFile?>(tenant == "tenant-a" && file == File ? new(ContentType, [1, 2, 3]) : null);
        }
    }
    private sealed class Resolver : IServiceConfigResolver
    {
        public bool TryGet(string service, out ServiceConfiguration config) { config = new() { SqlSchema = "crmapi", SqlConnectionString = "not-used" }; return service == "crmapi"; }
    }
    private sealed class BodyFeature : IHttpRequestBodyDetectionFeature { public bool CanHaveBody => true; }
    private sealed class Secrets : ISecretResolver { public string Resolve(string value) => value; }
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public DateTimeOffset Now = now; public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class Log : ISqlLog
    {
        public Task EnsureTableAsync(CancellationToken cancellationToken = default) => throw new AssertionException("No file SQL logging");
        public Task<long> PurgeOlderThanAsync(TimeSpan retention, int batchSize, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ServiceLogStatusResult> ReadServiceStatusAsync(string service, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SqlProcedureSource?> ReadProcedureSourceAsync(string procedure, string? connectionString = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SqlLogRow>> ReadAsync(string? service, int? maxHours, int? aboveTime,
            bool? onlySqlError, bool? userError, bool? today, string? procedure, int fromRow, int toRow,
            SqlLogSortColumn sortColumn, SqlLogSortDirection sortDirection, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task LogAsync(SqlLogEntry entry, CancellationToken cancellationToken = default) => throw new AssertionException("No file SQL logging");
    }
    private sealed class EnvironmentStub : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
