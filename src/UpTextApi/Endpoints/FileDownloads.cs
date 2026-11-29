using Microsoft.Data.SqlClient;
using Microsoft.Net.Http.Headers;
using UpTextApi.Configuration;
using UpTextApi.Services;

namespace UpTextApi.Endpoints;

public static class FileDownloads
{
    public static IEndpointRouteBuilder MapFileDownloads(this IEndpointRouteBuilder app)
    {
        foreach (var prefix in new[] { "/{service}/files", "/swa/{service}/files" })
        {
            app.MapPost(prefix + "/download-urls", SignAsync).WithTags("Files");
            app.MapGet(prefix + "/content", DownloadAsync).WithTags("Files");
        }
        return app;
    }

    public sealed record SignRequest(FileReference[] Files);
    public sealed record SignedFileUrl(string BucketId, string ObjectPath, string? Url, DateTimeOffset? ExpiresAt);

    internal static async Task<IResult> SignAsync(string service, SignRequest input, HttpContext context,
        IConfiguration configuration, IServiceConfigResolver services, ISqlFileStore store,
        FileUrlSigner signer, CancellationToken cancellationToken)
    {
        PrivateResponse(context);
        if (!Enabled(services, service)) return Results.NotFound();
        var tenant = JwtHelper.GetClaimValue(context.Request, "tenant", configuration);
        var expiresAt = JwtHelper.GetExpiresAt(context.Request, configuration);
        if (string.IsNullOrWhiteSpace(tenant) || expiresAt is null) return Results.Unauthorized();
        var actorService = JwtHelper.GetClaimValue(context.Request, "service", configuration);
        if (!string.Equals(actorService, service, StringComparison.OrdinalIgnoreCase))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (input.Files is null || input.Files.Length is < 1 or > 100 || input.Files.Any(file => !FileReference.IsValid(file)))
            return Results.BadRequest(new { message = "Supply between 1 and 100 valid file references." });

        var files = input.Files.Distinct().ToArray();
        var available = await store.FindAsync(service, tenant, files, cancellationToken);
        // Missing and other-tenant objects are deliberately indistinguishable.
        // Return per-file failures so one stale reference cannot break a whole page.
        var path = context.Request.PathBase + context.Request.Path.Value![..^"download-urls".Length] + "content";
        var urls = files.Select(file =>
        {
            if (!available.Contains(file)) return new SignedFileUrl(file.BucketId, file.ObjectPath, null, null);
            var signed = signer.Sign(service, tenant, file, expiresAt.Value);
            return new SignedFileUrl(file.BucketId, file.ObjectPath, $"{path}?token={Uri.EscapeDataString(signed.Token)}", signed.ExpiresAt);
        }).ToArray();
        return Results.Ok(new { files = urls });
    }

    internal static async Task<IResult> DownloadAsync(string service, HttpContext context,
        IServiceConfigResolver services, IFileStorage store, FileUrlSigner signer, CancellationToken cancellationToken)
    {
        PrivateResponse(context);
        if (!Enabled(services, service)) return Results.NotFound();
        var grant = signer.Validate(context.Request.Query["token"].ToString(), service);
        if (grant is null) return Results.Unauthorized();
        StoredFileContent? file;
        try { file = await store.OpenReadAsync(service, grant.Tenant, new(grant.BucketId, grant.ObjectPath), cancellationToken); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqlException)
        {
            context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("FileDownloads").LogError(ex, "File download failed for service {Service}", service);
            return Results.Problem("File storage is unavailable. Please try again.", statusCode: 503);
        }
        if (file is null) return Results.NotFound();
        // Active content must not execute under the API's origin.
        var safeInline = file.ContentType.ToLowerInvariant() is
            "image/png" or "image/jpeg" or "image/gif" or "image/webp" or "image/avif" or "image/bmp" or "application/pdf" or "text/plain";
        var requestedName = context.Request.Query["filename"].ToString();
        var fileName = Path.GetFileName(requestedName.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(fileName)) fileName = "download";
        if (fileName.Length > 255) fileName = fileName[..255];
        if (safeInline)
            context.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline") { FileNameStar = fileName }.ToString();
        return safeInline
            ? Results.Stream(file.Content, file.ContentType, enableRangeProcessing: true)
            : Results.Stream(file.Content, "application/octet-stream", fileName, enableRangeProcessing: true);
    }

    private static bool Enabled(IServiceConfigResolver services, string service) =>
        services.TryGet(service, out var config) && config.FileObjectSchema is not null;

    private static void PrivateResponse(HttpContext context)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Content-Security-Policy"] = "sandbox";
    }
}
