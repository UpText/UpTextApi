using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.SqlClient;
using UpTextApi.Configuration;
using UpTextApi.Services;

namespace UpTextApi.Endpoints;

public static class FileUploads
{
    public static IEndpointRouteBuilder MapFileUploads(this IEndpointRouteBuilder app)
    {
        app.MapPost("/{service}/files", UploadAsync).WithTags("Files").WithName("UploadFile");
        app.MapPost("/swa/{service}/files", UploadAsync).WithTags("Files").WithName("UploadFileSwa");
        return app;
    }

    internal static async Task<IResult> UploadAsync(string service, HttpContext context, IConfiguration configuration,
        IServiceConfigResolver services, IFileStorage storage, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (!services.TryGet(service, out var config) || config.FileObjectSchema is null) return Results.NotFound();
        var tenant = JwtHelper.GetClaimValue(context.Request, "tenant", configuration);
        if (string.IsNullOrWhiteSpace(tenant)) return Results.Unauthorized();
        if (!string.Equals(JwtHelper.GetClaimValue(context.Request, "service", configuration), service, StringComparison.OrdinalIgnoreCase))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var bucket = context.Request.Query["bucket_id"].ToString();
        if (string.IsNullOrEmpty(bucket)) bucket = "attachments";
        if (string.IsNullOrWhiteSpace(bucket) || bucket.Length > 128 || bucket.Any(char.IsControl)) return Results.BadRequest(new { message = "Invalid file bucket." });
        var contentType = context.Request.ContentType ?? "application/octet-stream";
        if (contentType.Length > 255 || contentType.Any(char.IsControl)) return Results.BadRequest(new { message = "Invalid content type." });
        var limit = config.FileStorage.MaxUploadBytes;
        var graceSeconds = config.FileStorage.UploadGracePeriodSeconds;
        if (limit <= 0 || graceSeconds is < 2 or > 300) return Results.Problem("File storage is not configured correctly.", statusCode: 503);
        if (context.Request.ContentLength > limit) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
            bodySize.MaxRequestBodySize = limit;
        // HTTP/2+ does not support setting a non-null per-request data rate.
        // Only extend the startup grace for authenticated HTTP/1 uploads, never
        // disable the minimum rate or shorten a server-wide configured grace.
        if (context.Request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal) &&
            context.Features.Get<IHttpMinRequestBodyDataRateFeature>() is { MinDataRate: { } rate } dataRate &&
            rate.GracePeriod < TimeSpan.FromSeconds(graceSeconds))
            dataRate.MinDataRate = new MinDataRate(rate.BytesPerSecond, TimeSpan.FromSeconds(graceSeconds));
        try
        {
            var file = await storage.SaveAsync(service, tenant, bucket, contentType, context.Request.Body, cancellationToken);
            return Results.Json(new
            {
                id = file.ObjectPath, object_path = file.ObjectPath, bucket_id = file.BucketId,
                content_type = file.ContentType, bytes_length = file.BytesLength,
                sha256_hex = file.Sha256Hex, storage_kind = file.StorageKind
            }, statusCode: StatusCodes.Status201Created);
        }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException ex)
        {
            context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("FileUploads")
                .LogWarning("File upload request body rejected for service {Service} with status {Status}", service, ex.StatusCode);
            var message = ex.StatusCode == StatusCodes.Status408RequestTimeout
                ? "The upload timed out while receiving file data. Please retry."
                : ex.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? "The file exceeds the upload size limit."
                    : "The upload request body could not be read. Please retry.";
            return Results.Json(new { message }, statusCode: ex.StatusCode);
        }
        catch (FileUploadTooLargeException) { return Results.StatusCode(StatusCodes.Status413PayloadTooLarge); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqlException)
        {
            context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("FileUploads").LogError(ex, "File upload failed for service {Service}", service);
            return Results.Problem("File storage is unavailable. Please try again.", statusCode: 503);
        }
    }
}
