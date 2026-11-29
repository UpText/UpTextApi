using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using UpTextApi.Configuration;

namespace UpTextApi.Services;

// A file capability is deliberately not an authentication JWT. It only grants
// GET access to one tenant-scoped object in one configured service.
public sealed class FileUrlSigner(IConfiguration configuration, ISecretResolver secrets, TimeProvider clock)
{
    private const string Purpose = "UpTextApi.FileDownload.v1";
    public int LifetimeSeconds => Math.Clamp(configuration.GetValue("FileUrls:LifetimeSeconds", 300), 30, 900);

    public (string Token, DateTimeOffset ExpiresAt) Sign(string service, string tenant,
        FileReference file, DateTimeOffset actorExpiresAt)
    {
        var expiresAt = clock.GetUtcNow().AddSeconds(LifetimeSeconds);
        if (actorExpiresAt < expiresAt) expiresAt = actorExpiresAt;
        var grant = new FileDownloadGrant(1, service, tenant, file.BucketId, file.ObjectPath, expiresAt.ToUnixTimeSeconds());
        var payload = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(grant));
        var signature = WebEncoders.Base64UrlEncode(HMACSHA256.HashData(Key(), Encoding.UTF8.GetBytes(payload)));
        return ($"{payload}.{signature}", DateTimeOffset.FromUnixTimeSeconds(grant.Expires));
    }

    public FileDownloadGrant? Validate(string? token, string service)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 8192) return null;
        var parts = token.Split('.');
        if (parts.Length != 2) return null;
        try
        {
            var signature = WebEncoders.Base64UrlDecode(parts[1]);
            var expected = HMACSHA256.HashData(Key(), Encoding.UTF8.GetBytes(parts[0]));
            if (!CryptographicOperations.FixedTimeEquals(signature, expected)) return null;
            var grant = JsonSerializer.Deserialize<FileDownloadGrant>(WebEncoders.Base64UrlDecode(parts[0]));
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            return grant is { Version: 1 } && grant.Service == service &&
                !string.IsNullOrWhiteSpace(grant.Tenant) &&
                FileReference.IsValid(new(grant.BucketId, grant.ObjectPath)) &&
                grant.Expires > now
                ? grant : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private byte[] Key()
    {
        // Domain separation prevents a download signature from being used as a
        // login JWT, even when deployments use the existing shared JWT secret.
        var setting = configuration["FileUrls:SigningKey"] ?? configuration["JWT_SECRET"]
            ?? Environment.GetEnvironmentVariable("JWT_SECRET");
        var secret = setting is null ? null : secrets.Resolve(setting);
        if (string.IsNullOrWhiteSpace(secret) || Encoding.UTF8.GetByteCount(secret) < 32)
            throw new InvalidOperationException("A shared file signing key of at least 32 bytes is required.");
        return HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(Purpose));
    }
}

public sealed record FileDownloadGrant(int Version, string Service, string Tenant, string BucketId, string ObjectPath, long Expires);
public sealed record FileReference(string BucketId, string ObjectPath)
{
    public static bool IsValid(FileReference? file) => file is not null &&
        !string.IsNullOrWhiteSpace(file.BucketId) && file.BucketId.Length <= 128 &&
        !string.IsNullOrWhiteSpace(file.ObjectPath) && file.ObjectPath.Length <= 1024;
}
