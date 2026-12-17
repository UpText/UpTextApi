using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using UpTextApi.Configuration;
using UpTextApi.Endpoints;
using UpTextApi.Services;

namespace UpTextApi.Tests;

public class FileStorageTests
{
    private string root = null!;
    private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("original document bytes");
    private static IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["JWT_SECRET"] = "filesystem-test-signing-key-at-least-32-bytes-long",
        ["JWT_ISSUER"] = "test", ["JWT_AUDIENCE"] = "test"
    }).Build();

    [SetUp]
    public void SetUp()
    {
        root = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath(), "uptext-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }
    [TearDown] public void TearDown() { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public async Task MissingPath_UsesSqlForUploads(string? path)
    {
        var metadata = new Metadata();
        var storage = new FileStorage(new Resolver(path), metadata);
        var created = await storage.SaveAsync("crmapi", "tenant-a", "attachments", "application/pdf", new MemoryStream(Bytes), default);
        var row = metadata.Created!;
        var content = await storage.OpenReadAsync("crmapi", "tenant-a", new("attachments", created.ObjectPath), default);
        await using var stream = content!.Content;
        Assert.Multiple(() =>
        {
            Assert.That(created.StorageKind, Is.EqualTo("sql"));
            Assert.That(row.Data, Is.EqualTo(Bytes));
            Assert.That(row.StorageKey, Is.Null);
            Assert.That(row.BytesLength, Is.EqualTo(Bytes.Length));
            Assert.That(row.Sha256Hex, Is.EqualTo(Convert.ToHexStringLower(SHA256.HashData(Bytes))));
            Assert.That(Directory.GetFiles(root, "*", SearchOption.AllDirectories), Is.Empty);
        });
    }

    [Test]
    public async Task FilesystemUpload_IsReadableByAnotherInstance_AndDoesNotPutBytesInSql()
    {
        var metadata = new Metadata();
        var storage = new FileStorage(new Resolver(root), metadata);
        var created = await storage.SaveAsync("crmapi", "tenant-a", "attachments", "application/pdf", new MemoryStream(Bytes), default);
        var second = new FileStorage(new Resolver(root), metadata);
        var file = new FileReference("attachments", created.ObjectPath);
        var content = await second.OpenReadAsync("crmapi", "tenant-a", file, default);
        await using var stream = content!.Content;
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        Assert.Multiple(() =>
        {
            Assert.That(created.StorageKind, Is.EqualTo("filesystem"));
            Assert.That(metadata.Created!.Data, Is.Null);
            Assert.That(metadata.Created.StorageKey, Is.Not.Null);
            Assert.That(buffer.ToArray(), Is.EqualTo(Bytes));
            Assert.That(Directory.GetFiles(root, "*.upload-*", SearchOption.AllDirectories), Is.Empty);
        });
        Assert.That(await second.OpenReadAsync("crmapi", "tenant-b", file, default), Is.Null);
    }

    [Test]
    public async Task ConfiguredFilesystem_StillReadsExistingSqlRows()
    {
        var metadata = new Metadata();
        var sql = new FileStorage(new Resolver(null), metadata);
        var created = await sql.SaveAsync("crmapi", "tenant-a", "attachments", "image/png", new MemoryStream(Bytes), default);
        var fs = new FileStorage(new Resolver(Path.Combine(root, "missing")), metadata);
        var content = await fs.OpenReadAsync("crmapi", "tenant-a", new("attachments", created.ObjectPath), default);
        await using var stream = content!.Content;
        Assert.That(stream.Length, Is.EqualTo(Bytes.Length));
    }

    [Test]
    public async Task ClearingPath_ChangesNewUploadsToSql_ButDoesNotSilentlyReadFsFromSql()
    {
        var metadata = new Metadata();
        var created = await new FileStorage(new Resolver(root), metadata).SaveAsync("crmapi", "tenant-a", "attachments", "image/png", new MemoryStream(Bytes), default);
        var sql = new FileStorage(new Resolver(null), metadata);
        await Assert.ThrowsAsync<FileStorageUnavailableException>(async () =>
            await sql.OpenReadAsync("crmapi", "tenant-a", new("attachments", created.ObjectPath), default));
        var next = await sql.SaveAsync("crmapi", "tenant-a", "attachments", "image/png", new MemoryStream(Bytes), default);
        Assert.That(next.StorageKind, Is.EqualTo("sql"));
    }

    [TestCase("relative/path")]
    [TestCase("missing")]
    public async Task InvalidConfiguredRoot_NeverFallsBackToSqlOrCreatesTheRoot(string value)
    {
        var path = value == "missing" ? Path.Combine(root, "missing") : value;
        var metadata = new Metadata();
        await Assert.ThrowsAsync<FileStorageUnavailableException>(async () =>
            await new FileStorage(new Resolver(path), metadata).SaveAsync("crmapi", "tenant-a", "attachments", "image/png", new MemoryStream(Bytes), default));
        Assert.That(metadata.Created, Is.Null);
        Assert.That(Directory.Exists(Path.Combine(root, "missing")), Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task OversizedUpload_DoesNotPublishMetadataOrLeaveTemporaryFiles(bool filesystem)
    {
        var metadata = new Metadata();
        var resolver = new Resolver(filesystem ? root : null, 4);
        await Assert.ThrowsAsync<FileUploadTooLargeException>(async () =>
            await new FileStorage(resolver, metadata).SaveAsync("crmapi", "tenant-a", "attachments", "image/png", new MemoryStream(Bytes), default));
        Assert.That(metadata.Created, Is.Null);
        Assert.That(Directory.GetFiles(root, "*", SearchOption.AllDirectories), Is.Empty);
    }

    [Test]
    public async Task CanceledUpload_IsNotPublished()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var metadata = new Metadata();
        await Assert.CatchAsync<OperationCanceledException>(async () =>
            await new FileStorage(new Resolver(root), metadata).SaveAsync("crmapi", "tenant-a", "attachments", "image/png", new MemoryStream(Bytes), cancellation.Token));
        Assert.That(metadata.Created, Is.Null);
        Assert.That(Directory.GetFiles(root, "*", SearchOption.AllDirectories), Is.Empty);
    }

    [Test]
    public async Task DatabaseFailure_DoesNotDeleteAFileWhoseTransactionMayHaveCommitted()
    {
        var metadata = new Metadata { FailCreate = true };
        var storage = new FileStorage(new Resolver(root), metadata);
        await Assert.ThrowsAsync<IOException>(async () => await storage.SaveAsync("crmapi", "tenant-a", "attachments", "image/png", new MemoryStream(Bytes), default));
        var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        Assert.That(files, Has.Length.EqualTo(1));
        Assert.That(await File.ReadAllBytesAsync(files[0]), Is.EqualTo(Bytes));
    }

    [Test]
    public async Task TamperedStorageKey_CannotReadOutsideItsNamespace()
    {
        var metadata = new Metadata();
        var storage = new FileStorage(new Resolver(root), metadata);
        var created = await storage.SaveAsync("crmapi", "tenant-a", "attachments", "image/png", new MemoryStream(Bytes), default);
        metadata.Replace("crmapi", "tenant-a", metadata.Created!, "../../outside");
        await Assert.ThrowsAsync<FileStorageUnavailableException>(async () =>
            await storage.OpenReadAsync("crmapi", "tenant-a", new("attachments", created.ObjectPath), default));
    }

    [Test]
    public async Task SymbolicLinkRoot_IsRejected()
    {
        if (OperatingSystem.IsWindows()) Assert.Ignore("Symbolic link privileges vary on Windows.");
        var link = Path.Combine(root, "link");
        Directory.CreateSymbolicLink(link, root);
        await Assert.ThrowsAsync<FileStorageUnavailableException>(async () =>
            await new FileStorage(new Resolver(link), new Metadata()).SaveAsync("crmapi", "tenant-a", "attachments", "image/png", new MemoryStream(Bytes), default));
    }

    [Test]
    public async Task UnwritableDirectory_DoesNotFallBackToSql()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            Assert.Ignore("Requires Unix file permissions and a non-root user.");
            return;
        }

        var metadata = new Metadata();
        try
        {
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            await Assert.ThrowsAsync<FileStorageUnavailableException>(async () =>
                await new FileStorage(new Resolver(root), metadata).SaveAsync("crmapi", "tenant-a", "attachments", "image/png", new MemoryStream(Bytes), default));
            Assert.That(metadata.Created, Is.Null);
        }
        finally { File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Test]
    public async Task SignedDownload_StreamsFilesystemBytesAndSupportsRanges()
    {
        var metadata = new Metadata();
        var resolver = new Resolver(root);
        var first = new FileStorage(resolver, metadata);
        var created = await first.SaveAsync("crmapi", "tenant-a", "attachments", "image/png", new MemoryStream(Bytes), default);
        var signer = new FileUrlSigner(Config(), new Secrets(), TimeProvider.System);
        var signed = signer.Sign("crmapi", "tenant-a", new("attachments", created.ObjectPath), DateTimeOffset.UtcNow.AddHours(1));
        var context = Context();
        context.Request.Method = "GET";
        context.Request.QueryString = new("?token=" + signed.Token);
        context.Request.Headers.Range = "bytes=1-3";
        var result = await FileDownloads.DownloadAsync("crmapi", context, resolver, new FileStorage(resolver, metadata), signer, default);
        await result.ExecuteAsync(context);
        Assert.That(context.Response.StatusCode, Is.EqualTo(206));
        Assert.That(((MemoryStream)context.Response.Body).ToArray(), Is.EqualTo(Bytes[1..4]));
        Assert.That(context.Response.Headers.CacheControl.ToString(), Is.EqualTo("private, no-store"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task UploadEndpoint_ReturnsDurableReferencesForBothModes(bool filesystem)
    {
        var context = Context(Actor());
        context.Request.Body = new MemoryStream(Bytes);
        context.Request.ContentType = "application/pdf";
        var resolver = new Resolver(filesystem ? root : null);
        var metadata = new Metadata();
        var result = await FileUploads.UploadAsync("crmapi", context, Config(), resolver, new FileStorage(resolver, metadata), default);
        await result.ExecuteAsync(context);
        var json = JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray()).RootElement;
        Assert.That(context.Response.StatusCode, Is.EqualTo(201));
        Assert.That(json.GetProperty("storage_kind").GetString(), Is.EqualTo(filesystem ? "filesystem" : "sql"));
        Assert.That(json.TryGetProperty("storage_key", out _), Is.False);
        Assert.That(json.GetProperty("object_path").GetString(), Has.Length.EqualTo(32));
        Assert.That(metadata.LastTenant, Is.EqualTo("tenant-a"));
    }

    [TestCase(null, 401)]
    [TestCase("wrong-service", 403)]
    public async Task UploadEndpoint_RejectsUnauthorizedRequestsWithoutReadingBytes(string? service, int status)
    {
        var context = Context(service is null ? null : Actor(service));
        var metadata = new Metadata();
        var result = await FileUploads.UploadAsync("crmapi", context, Config(), new Resolver(root), new FileStorage(new Resolver(root), metadata), default);
        Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(status));
        Assert.That(metadata.Created, Is.Null);
        Assert.That(Directory.GetFiles(root, "*", SearchOption.AllDirectories), Is.Empty);
    }

    [Test]
    public async Task UploadEndpoint_Returns503ForMissingConfiguredDirectory()
    {
        var context = Context(Actor());
        context.Request.Body = new MemoryStream(Bytes);
        var resolver = new Resolver(Path.Combine(root, "missing"));
        var metadata = new Metadata();
        var result = await FileUploads.UploadAsync("crmapi", context, Config(), resolver, new FileStorage(resolver, metadata), default);
        Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(503));
        Assert.That(metadata.Created, Is.Null);
    }

    [Test]
    public async Task UploadEndpoint_Returns413EvenWithoutContentLength()
    {
        var context = Context(Actor());
        context.Request.Body = new MemoryStream(Bytes);
        var resolver = new Resolver(root, 4);
        var result = await FileUploads.UploadAsync("crmapi", context, Config(), resolver, new FileStorage(resolver, new Metadata()), default);
        Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(413));
    }

    [Test]
    public async Task Readiness_FailsForMissingRootWithoutCreatingIt_AndSqlNeedsNoDirectory()
    {
        foreach (var path in new string?[] { null, root, Path.Combine(root, "missing") })
        {
            var config = new Resolver(path).Value;
            var check = new FileStorageHealthCheck(Options.Create(new ServiceConfigurations { Services = new() { ["crmapi"] = config } }));
            var result = await check.CheckHealthAsync(new HealthCheckContext());
            Assert.That(result.Status, Is.EqualTo(path?.EndsWith("missing") == true ? HealthStatus.Unhealthy : HealthStatus.Healthy));
        }
        Assert.That(Directory.Exists(Path.Combine(root, "missing")), Is.False);
    }

    [Test]
    public async Task UploadRoutes_HaveBothPrefixesAndBindTheRawBody()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = Path.GetTempPath(), Args = [] });
        builder.Services.AddSingleton<IConfiguration>(Config());
        builder.Services.AddSingleton<IServiceConfigResolver>(new Resolver(root));
        builder.Services.AddSingleton<ISqlFileStore>(new Metadata());
        builder.Services.AddSingleton<IFileStorage, FileStorage>();
        await using var app = builder.Build();
        app.MapFileUploads();
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
        Assert.That(endpoints.Select(endpoint => endpoint.RoutePattern.RawText), Is.EquivalentTo(new[] { "/{service}/files", "/swa/{service}/files" }));
        foreach (var endpoint in endpoints)
        {
            var context = Context(Actor());
            context.RequestServices = app.Services;
            context.Request.RouteValues["service"] = "crmapi";
            context.Request.Body = new MemoryStream(Bytes);
            context.Request.ContentType = "application/pdf";
            await endpoint.RequestDelegate!(context);
            Assert.That(context.Response.StatusCode, Is.EqualTo(201));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RequestTimeout_IsNotWrappedAsAStorageFailure_AndCleansPartialFiles(bool filesystem)
    {
        var metadata = new Metadata();
        var source = new RejectedBody(408);
        var error = await Assert.CatchAsync<Microsoft.AspNetCore.Http.BadHttpRequestException>(async () =>
            await new FileStorage(new Resolver(filesystem ? root : null), metadata)
                .SaveAsync("crmapi", "tenant-a", "attachments", "application/pdf", source, default));
        Assert.That(error, Is.SameAs(source.Error));
        Assert.That(metadata.Created, Is.Null);
        Assert.That(Directory.GetFiles(root, "*", SearchOption.AllDirectories), Is.Empty);
    }

    [TestCase(false, 400)]
    [TestCase(true, 400)]
    [TestCase(false, 408)]
    [TestCase(true, 408)]
    [TestCase(false, 413)]
    [TestCase(true, 413)]
    public async Task UploadEndpoint_PreservesRejectedBodyStatusInsteadOf503(bool filesystem, int status)
    {
        var metadata = new Metadata();
        var resolver = new Resolver(filesystem ? root : null);
        var context = Context(Actor());
        context.Request.Body = new RejectedBody(status);
        var result = await FileUploads.UploadAsync("crmapi", context, Config(), resolver, new FileStorage(resolver, metadata), default);
        Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(status));
        Assert.That(metadata.Created, Is.Null);
        Assert.That(Directory.GetFiles(root, "*", SearchOption.AllDirectories), Is.Empty);
        await result.ExecuteAsync(context);
        var body = JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray()).RootElement;
        Assert.That(body.GetProperty("message").GetString(), Does.Contain(status == 408 ? "timed out" : status == 413 ? "size limit" : "could not be read"));
    }

    [TestCase(5, 30)]
    [TestCase(60, 60)]
    public async Task UploadGrace_ExtendsOnlyTheStartupPeriodWithoutDisablingMinimumRate(int serverGrace, int expectedGrace)
    {
        var metadata = new Metadata();
        var resolver = new Resolver(root);
        var context = Context(Actor());
        context.Request.Protocol = "HTTP/1.1";
        context.Request.Body = new RejectedBody(408);
        var rate = new DataRateFeature { MinDataRate = new(4096, TimeSpan.FromSeconds(serverGrace)) };
        context.Features.Set<Microsoft.AspNetCore.Server.Kestrel.Core.Features.IHttpMinRequestBodyDataRateFeature>(rate);
        var result = await FileUploads.UploadAsync("crmapi", context, Config(), resolver, new FileStorage(resolver, metadata), default);
        Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(408));
        Assert.That(rate.MinDataRate, Is.Not.Null);
        Assert.That(rate.MinDataRate!.BytesPerSecond, Is.EqualTo(4096));
        Assert.That(rate.MinDataRate.GracePeriod, Is.EqualTo(TimeSpan.FromSeconds(expectedGrace)));
    }

    [Test]
    public async Task UploadGrace_DoesNotChangeLimitsBeforeAuthentication()
    {
        var context = Context();
        context.Request.Protocol = "HTTP/1.1";
        var rate = new DataRateFeature { MinDataRate = new(240, TimeSpan.FromSeconds(5)) };
        context.Features.Set<Microsoft.AspNetCore.Server.Kestrel.Core.Features.IHttpMinRequestBodyDataRateFeature>(rate);
        var resolver = new Resolver(root);
        var result = await FileUploads.UploadAsync("crmapi", context, Config(), resolver, new FileStorage(resolver, new Metadata()), default);
        Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(401));
        Assert.That(rate.MinDataRate!.GracePeriod, Is.EqualTo(TimeSpan.FromSeconds(5)));
    }

    [Test]
    public async Task UploadGrace_DoesNotAccessUnsupportedHttp2RateFeature()
    {
        var context = Context(Actor());
        context.Request.Protocol = "HTTP/2";
        context.Request.Body = new RejectedBody(408);
        context.Features.Set<Microsoft.AspNetCore.Server.Kestrel.Core.Features.IHttpMinRequestBodyDataRateFeature>(new Http2RateFeature());
        var resolver = new Resolver(root);
        var result = await FileUploads.UploadAsync("crmapi", context, Config(), resolver, new FileStorage(resolver, new Metadata()), default);
        Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(408));
    }

    private sealed class RejectedBody(int status) : MemoryStream
    {
        public readonly Microsoft.AspNetCore.Http.BadHttpRequestException Error = new("Request body rejected", status);
        private bool read;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (read) return ValueTask.FromException<int>(Error);
            read = true;
            buffer.Span[0] = 42;
            return ValueTask.FromResult(1);
        }
    }
    private sealed class DataRateFeature : Microsoft.AspNetCore.Server.Kestrel.Core.Features.IHttpMinRequestBodyDataRateFeature
    {
        public Microsoft.AspNetCore.Server.Kestrel.Core.MinDataRate? MinDataRate { get; set; }
    }
    private sealed class Http2RateFeature : Microsoft.AspNetCore.Server.Kestrel.Core.Features.IHttpMinRequestBodyDataRateFeature
    {
        public Microsoft.AspNetCore.Server.Kestrel.Core.MinDataRate? MinDataRate
        {
            get => throw new NotSupportedException("HTTP/2 per-request minimum rate is not readable.");
            set => throw new NotSupportedException("HTTP/2 non-null per-request minimum rate is not writable.");
        }
    }

    private static string Actor(string service = "crmapi") => JwtHelper.CreateToken("{\"tenant\":\"tenant-a\"}", new Dictionary<string, string> { ["service"] = service }, Config())!;
    private static DefaultHttpContext Context(string? token = null)
    {
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider() };
        context.Request.Method = "POST";
        if (token is not null) context.Request.Headers.Authorization = "Bearer " + token;
        context.Response.Body = new MemoryStream();
        return context;
    }
    [Test]
    public async Task LegacyHashedFile_RemainsReadableWithAnExistingSignedToken()
    {
        var metadata = new Metadata();
        var reference = new FileReference("attachments", Guid.NewGuid().ToString("N"));
        var key = string.Join('/', new[] { "crmapi", "tenant-a", reference.BucketId, reference.ObjectPath }
            .Select(x => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(x)))));
        var diskPath = Path.Combine(root, key);
        Directory.CreateDirectory(Path.GetDirectoryName(diskPath)!);
        await File.WriteAllBytesAsync(diskPath, Bytes);
        metadata.Replace("crmapi", "tenant-a", new("attachments", reference.ObjectPath, "application/pdf", Bytes.Length,
            "unused", "filesystem", key, null), key);
        var resolver = new Resolver(root);
        var signer = new FileUrlSigner(Config(), new Secrets(), TimeProvider.System);
        var signed = signer.Sign("crmapi", "tenant-a", reference, DateTimeOffset.UtcNow.AddHours(1));
        var context = Context();
        context.Request.Method = "GET";
        context.Request.QueryString = new("?token=" + signed.Token);
        var result = await FileDownloads.DownloadAsync("crmapi", context, resolver, new FileStorage(resolver, metadata), signer, default);
        await result.ExecuteAsync(context);
        Assert.That(context.Response.StatusCode, Is.EqualTo(200));
        Assert.That(((MemoryStream)context.Response.Body).ToArray(), Is.EqualTo(Bytes));
        Assert.That(File.Exists(diskPath), Is.True);
    }

    [TestCase("application/pdf", ".pdf")]
    [TestCase("image/jpeg", ".jpg")]
    [TestCase("image/png", ".png")]
    [TestCase("image/webp", ".webp")]
    [TestCase("application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".docx")]
    [TestCase("text/plain; charset=utf-8", ".txt")]
    [TestCase("APPLICATION/PDF", ".pdf")]
    [TestCase("unknown/../../exe", ".bin")]
    public async Task NewFiles_HaveReadableNamespacesAndMimeExtensions(string mime, string extension)
    {
        var metadata = new Metadata();
        var storage = new FileStorage(new Resolver(root), metadata);
        var created = await storage.SaveAsync("crmapi", "demo", "attachments", mime, new MemoryStream(Bytes), default);
        var expected = $"crmapi/demo/attachments/{created.ObjectPath}{extension}";
        Assert.That(metadata.Created!.StorageKey, Is.EqualTo(expected));
        Assert.That(await File.ReadAllBytesAsync(Path.Combine(root, expected)), Is.EqualTo(Bytes));
        var read = await storage.OpenReadAsync("crmapi", "demo", new("attachments", created.ObjectPath), default);
        await using var stream = read!.Content;
        Assert.That(stream.Length, Is.EqualTo(Bytes.Length));
    }

    [TestCase("../outside")]
    [TestCase("/absolute")]
    [TestCase("back\\slash")]
    [TestCase("Demo")]
    [TestCase("demo.")]
    [TestCase("%2e%2e")]
    [TestCase("tenant ø")]
    public async Task LegacyTenantNames_AreEncodedAsSingleSafeComponents(string tenant)
    {
        var metadata = new Metadata();
        var storage = new FileStorage(new Resolver(root), metadata);
        var created = await storage.SaveAsync("crmapi", tenant, "attachments", "application/pdf", new MemoryStream(Bytes), default);
        var parts = metadata.Created!.StorageKey!.Split('/');
        Assert.That(parts, Has.Length.EqualTo(4));
        Assert.That(parts[1], Does.Not.Contain(".").And.Not.Contain("\\"));
        var path = Path.GetFullPath(Path.Combine(root, metadata.Created.StorageKey));
        Assert.That(path, Does.StartWith(root + Path.DirectorySeparatorChar));
        var read = await storage.OpenReadAsync("crmapi", tenant, new("attachments", created.ObjectPath), default);
        await using var stream = read!.Content;
        Assert.That(stream.Length, Is.EqualTo(Bytes.Length));
    }

    [Test]
    public async Task LongNames_FitFilesystemLimits_AndDoNotCollideWithShortNames()
    {
        var metadata = new Metadata();
        var storage = new FileStorage(new Resolver(root), metadata);
        var created = await storage.SaveAsync("crmapi", new string('ø', 255), "attachments", "application/pdf", new MemoryStream(Bytes), default);
        var key = metadata.Created!.StorageKey!;
        Assert.That(key.Split('/')[1], Has.Length.EqualTo(65));
        var read = await storage.OpenReadAsync("crmapi", new string('ø', 255), new("attachments", created.ObjectPath), default);
        await using var stream = read!.Content;
        Assert.That(stream.Length, Is.EqualTo(Bytes.Length));
        var reference = new FileReference("attachments", "id");
        Assert.That(FileStorage.ReadableStorageKey("crmapi", "Demo", reference, "application/pdf"),
            Is.Not.EqualTo(FileStorage.ReadableStorageKey("crmapi", "demo", reference, "application/pdf")).IgnoreCase);
        Assert.That(FileStorage.ReadableStorageKey("crmapi", "../demo", reference, "application/pdf"),
            Is.Not.EqualTo(FileStorage.ReadableStorageKey("crmapi", "%2e%2e%2fdemo", reference, "application/pdf")));
    }

    [Test]
    public async Task ReadableNamespaceSymlink_IsRejected()
    {
        if (OperatingSystem.IsWindows()) Assert.Ignore("Symbolic link privileges vary on Windows.");
        Directory.CreateSymbolicLink(Path.Combine(root, "crmapi"), root);
        await Assert.ThrowsAsync<FileStorageUnavailableException>(async () => await new FileStorage(new Resolver(root), new Metadata())
            .SaveAsync("crmapi", "demo", "attachments", "application/pdf", new MemoryStream(Bytes), default));
        await Task.CompletedTask;
    }

    private sealed class Secrets : ISecretResolver { public string Resolve(string value) => value; }
    private sealed class Resolver(string? root, long limit = 1024) : IServiceConfigResolver
    {
        public ServiceConfiguration Value { get; } = new() { SqlSchema = "crmapi", FileStorage = new() { RootPath = root, MaxUploadBytes = limit } };
        public bool TryGet(string service, out ServiceConfiguration config) { config = Value; return service == "crmapi"; }
    }
    private sealed class Metadata : ISqlFileStore
    {
        private readonly Dictionary<(string, string, string, string), StoredSqlFile> files = new();
        public NewStoredFile? Created;
        public string? LastTenant;
        public bool FailCreate;
        public Task CreateAsync(string service, string tenant, NewStoredFile file, CancellationToken ct)
        {
            if (FailCreate) throw new IOException("Database result was lost");
            Created = file; LastTenant = tenant;
            Replace(service, tenant, file, file.StorageKey);
            return Task.CompletedTask;
        }
        public void Replace(string service, string tenant, NewStoredFile file, string? key) =>
            files[(service, tenant, file.BucketId, file.ObjectPath)] = new(file.ContentType, file.Data, file.StorageKind, key, file.BytesLength);
        public Task<StoredSqlFile?> ReadAsync(string service, string tenant, FileReference file, CancellationToken ct) =>
            Task.FromResult(files.GetValueOrDefault((service, tenant, file.BucketId, file.ObjectPath)));
        public Task<IReadOnlySet<FileReference>> FindAsync(string service, string tenant, IReadOnlyList<FileReference> references, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<FileReference>>(references.Where(file => files.ContainsKey((service, tenant, file.BucketId, file.ObjectPath))).ToHashSet());
    }
}
