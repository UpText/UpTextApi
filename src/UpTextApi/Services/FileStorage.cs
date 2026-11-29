using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using UpTextApi.Configuration;

namespace UpTextApi.Services;

public interface IFileStorage
{
    Task<StoredFileContent?> OpenReadAsync(string service, string tenant, FileReference file, CancellationToken ct);
    Task<CreatedFile> SaveAsync(string service, string tenant, string bucket, string contentType, Stream source, CancellationToken ct);
}

public sealed record StoredFileContent(string ContentType, Stream Content);
public sealed record CreatedFile(string ObjectPath, string BucketId, string ContentType, long BytesLength, string Sha256Hex, string StorageKind);
public sealed record NewStoredFile(string BucketId, string ObjectPath, string ContentType, long BytesLength, string Sha256Hex,
    string StorageKind, string? StorageKey, byte[]? Data);
public sealed class FileStorageUnavailableException(string message, Exception? inner = null) : IOException(message, inner);
public sealed class FileUploadTooLargeException : Exception;

/// <summary>Storage selection affects new writes only. Reads follow each SQL metadata row.</summary>
public sealed class FileStorage(IServiceConfigResolver services, ISqlFileStore metadata) : IFileStorage
{
    public async Task<StoredFileContent?> OpenReadAsync(string service, string tenant, FileReference file, CancellationToken ct)
    {
        var stored = await metadata.ReadAsync(service, tenant, file, ct);
        if (stored is null) return null;
        if (stored.StorageKind == "sql")
            return new(stored.ContentType, new MemoryStream(stored.Data ?? throw new FileStorageUnavailableException("SQL file content is missing."), writable: false));
        if (stored.StorageKind != "filesystem") throw new FileStorageUnavailableException("Unsupported file storage type.");

        FileStream? stream = null;
        try
        {
            var options = Options(service);
            var root = GetRoot(options);
            var readableKey = ReadableStorageKey(service, tenant, file, stored.ContentType);
            var legacyKey = StorageKey(service, tenant, file);
            // Accept only keys derived from this authorized metadata row. Never probe
            // alternative paths or interpret an arbitrary SQL value as a disk path.
            if (!string.Equals(stored.StorageKey, readableKey, StringComparison.Ordinal) &&
                !string.Equals(stored.StorageKey, legacyKey, StringComparison.Ordinal))
                throw new FileStorageUnavailableException("Invalid file storage key.");
            var path = Path.Combine(root, stored.StorageKey!.Replace('/', Path.DirectorySeparatorChar));
            RejectLinks(root, path);
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
            if (stored.BytesLength is { } length && stream.Length != length)
                throw new FileStorageUnavailableException("Stored file length does not match its metadata.");
            return new(stored.ContentType, stream);
        }
        catch (FileNotFoundException) { stream?.Dispose(); return null; }
        catch (DirectoryNotFoundException) { stream?.Dispose(); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stream?.Dispose();
            throw new FileStorageUnavailableException("Filesystem storage is unavailable.", ex);
        }
    }

    public async Task<CreatedFile> SaveAsync(string service, string tenant, string bucket, string contentType, Stream source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var options = Options(service);
        if (options.MaxUploadBytes <= 0) throw new FileStorageUnavailableException("Invalid file upload limit.");
        var path = Guid.NewGuid().ToString("N");
        long length;
        string checksum;
        string? key = null;
        byte[]? data = null;
        var kind = string.IsNullOrWhiteSpace(options.RootPath) ? "sql" : "filesystem";
        if (kind == "sql")
        {
            using var buffer = new MemoryStream();
            (length, checksum) = await CopyAsync(source, buffer, options.MaxUploadBytes, ct);
            data = buffer.ToArray();
        }
        else
        {
            string? temporary = null;
            try
            {
                var root = GetRoot(options); // Must already exist. Never create a missing mount.
                key = ReadableStorageKey(service, tenant, new(bucket, path), contentType);
                var finalPath = Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));
                RejectLinks(root, finalPath);
                Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
                RejectLinks(root, finalPath);
                temporary = finalPath + ".upload-" + Guid.NewGuid().ToString("N");
                await using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
                {
                    (length, checksum) = await CopyAsync(source, target, options.MaxUploadBytes, ct);
                    await target.FlushAsync(ct);
                    target.Flush(flushToDisk: true);
                }
                ct.ThrowIfCancellationRequested();
                File.Move(temporary, finalPath, overwrite: false);
                temporary = null;
            }
            // A rejected/expired HTTP body is a client transport error, not a disk
            // failure. Preserve Kestrel's status while still cleaning the temporary file.
            catch (BadHttpRequestException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new FileStorageUnavailableException("Filesystem storage is unavailable.", ex);
            }
            finally
            {
                if (temporary is not null)
                {
                    try { File.Delete(temporary); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Do not mask the upload failure. */ }
                }
            }
        }

        // Publish metadata only after complete bytes exist. Do not delete the final
        // file on SQL errors: the transaction may have committed before connectivity
        // was lost. An unregistered file is safer than a dangling live reference.
        await metadata.CreateAsync(service, tenant, new(bucket, path, contentType, length, checksum, kind, key, data), ct);
        return new(path, bucket, contentType, length, checksum, kind);
    }

    private FileStorageOptions Options(string service)
    {
        if (!services.TryGet(service, out var config) || config.FileObjectSchema is null)
            throw new FileStorageUnavailableException("File storage is not configured for this service.");
        return config.FileStorage;
    }

    internal static string GetRoot(FileStorageOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.RootPath) || !Path.IsPathFullyQualified(options.RootPath))
            throw new FileStorageUnavailableException("An absolute file storage root is required.");
        string root;
        try { root = Path.GetFullPath(options.RootPath); }
        catch (ArgumentException ex) { throw new FileStorageUnavailableException("Invalid file storage root.", ex); }
        if (!Directory.Exists(root)) throw new FileStorageUnavailableException("Configured file storage directory is missing.");
        RejectLinks(Path.GetPathRoot(root)!, root);
        return root;
    }

    internal static string StorageKey(string service, string tenant, FileReference file) =>
        string.Join('/', Hash(service.ToLowerInvariant()), Hash(tenant), Hash(file.BucketId), Hash(file.ObjectPath));

    internal static string ReadableStorageKey(string service, string tenant, FileReference file, string contentType) =>
        string.Join('/', Segment(service.ToLowerInvariant()), Segment(tenant), Segment(file.BucketId),
            Segment(file.ObjectPath) + Extension(contentType));

    // Lowercase ASCII tenant names remain readable. Encode all other UTF-8 bytes,
    // including uppercase letters, dots, slashes and percent signs. This avoids
    // traversal and case collisions on macOS as well as Linux. Never trim names.
    private static string Segment(string value)
    {
        if (string.IsNullOrEmpty(value)) throw new FileStorageUnavailableException("An empty file namespace is not allowed.");
        var encoded = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            if (b is >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9' or (byte)'-' or (byte)'_')
                encoded.Append((char)b);
            else encoded.Append('%').Append(b.ToString("x2"));
        }
        // Filesystem components are typically limited to 255 bytes. The ~ prefix
        // cannot occur in an encoded name, keeping this fallback namespace distinct.
        return encoded.Length <= 180 ? encoded.ToString() : "~" + Hash(value);
    }

    // Use a fixed MIME mapping, never a client-supplied filename/extension. Unknown
    // types retain their original bytes with .bin; MIME is not content validation.
    private static string Extension(string contentType) => contentType.Split(';', 2)[0].Trim().ToLowerInvariant() switch
    {
        "application/pdf" => ".pdf",
        "image/jpeg" => ".jpg", "image/png" => ".png", "image/gif" => ".gif",
        "image/webp" => ".webp", "image/svg+xml" => ".svg", "image/avif" => ".avif",
        "image/bmp" => ".bmp", "image/tiff" => ".tif", "image/x-icon" or "image/vnd.microsoft.icon" => ".ico",
        "image/heic" => ".heic", "image/heif" => ".heif",
        "text/plain" => ".txt", "text/csv" => ".csv", "text/html" => ".html",
        "application/json" => ".json", "application/xml" or "text/xml" => ".xml",
        "application/msword" => ".doc",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx",
        "application/vnd.ms-excel" => ".xls",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx",
        "application/vnd.ms-powerpoint" => ".ppt",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation" => ".pptx",
        "application/rtf" or "text/rtf" => ".rtf",
        "application/zip" or "application/x-zip-compressed" => ".zip",
        "application/gzip" => ".gz", "application/x-7z-compressed" => ".7z",
        _ => ".bin"
    };

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static void RejectLinks(string root, string path)
    {
        var current = root;
        var relative = Path.GetRelativePath(root, path);
        foreach (var part in new[] { "." }.Concat(relative.Split(Path.DirectorySeparatorChar)))
        {
            current = Path.Combine(current, part);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new FileStorageUnavailableException("Symbolic links are not allowed in file storage paths.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static async Task<(long Length, string Checksum)> CopyAsync(Stream source, Stream target, long limit, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long length = 0;
        try
        {
            int count;
            while ((count = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) != 0)
            {
                if (count > limit - length) throw new FileUploadTooLargeException();
                length += count;
                hash.AppendData(buffer, 0, count);
                await target.WriteAsync(buffer.AsMemory(0, count), ct);
            }
            return (length, Convert.ToHexStringLower(hash.GetHashAndReset()));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
