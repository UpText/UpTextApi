using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using UpTextApi.Configuration;

namespace UpTextApi.Services;

public interface ISqlFileStore
{
    Task<IReadOnlySet<FileReference>> FindAsync(string service, string tenant, IReadOnlyList<FileReference> files, CancellationToken ct);
    Task CreateAsync(string service, string tenant, NewStoredFile file, CancellationToken ct);
    Task<StoredSqlFile?> ReadAsync(string service, string tenant, FileReference file, CancellationToken ct);
}

public sealed record StoredSqlFile(string ContentType, byte[]? Data, string StorageKind = "sql", string? StorageKey = null, long? BytesLength = null);

public sealed class SqlFileStore(IServiceConfigResolver services) : ISqlFileStore
{
    private (string ConnectionString, string Schema) Resolve(string service)
    {
        if (!services.TryGet(service, out var config) || config.FileObjectSchema is null || string.IsNullOrWhiteSpace(config.SqlSchema))
            throw new InvalidOperationException("SQL file storage is not configured for this service.");
        return (config.SqlConnectionString, $"[{config.SqlSchema.Replace("]", "]]")}]");
    }

    public async Task<IReadOnlySet<FileReference>> FindAsync(string service, string tenant, IReadOnlyList<FileReference> files, CancellationToken ct)
    {
        var (connectionString, schema) = Resolve(service);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new SqlCommand($"{schema}.[file_download_lookup]", connection)
        {
            CommandType = CommandType.StoredProcedure
        };
        command.Parameters.Add("@auth_tenant", SqlDbType.NVarChar, 255).Value = tenant;
        command.Parameters.Add("@files", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(files);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var result = new HashSet<FileReference>();
        while (await reader.ReadAsync(ct)) result.Add(new(reader.GetString(0), reader.GetString(1)));
        return result;
    }

    public async Task<StoredSqlFile?> ReadAsync(string service, string tenant, FileReference file, CancellationToken ct)
    {
        var (connectionString, schema) = Resolve(service);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new SqlCommand($"{schema}.[file_download_content]", connection)
        {
            CommandType = CommandType.StoredProcedure
        };
        command.Parameters.Add("@auth_tenant", SqlDbType.NVarChar, 255).Value = tenant;
        command.Parameters.Add("@bucket_id", SqlDbType.NVarChar, 128).Value = file.BucketId;
        command.Parameters.Add("@object_path", SqlDbType.NVarChar, 1024).Value = file.ObjectPath;
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new(reader.IsDBNull(0) ? "application/octet-stream" : reader.GetString(0),
            reader.IsDBNull(1) ? null : (byte[])reader.GetValue(1),
            reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt64(4));
    }

    public async Task CreateAsync(string service, string tenant, NewStoredFile file, CancellationToken ct)
    {
        var (connectionString, schema) = Resolve(service);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new SqlCommand($"{schema}.[file_upload_create]", connection) { CommandType = CommandType.StoredProcedure };
        command.Parameters.Add("@auth_tenant", SqlDbType.NVarChar, 255).Value = tenant;
        command.Parameters.Add("@bucket_id", SqlDbType.NVarChar, 128).Value = file.BucketId;
        command.Parameters.Add("@object_path", SqlDbType.NVarChar, 1024).Value = file.ObjectPath;
        command.Parameters.Add("@content_type", SqlDbType.NVarChar, 255).Value = file.ContentType;
        command.Parameters.Add("@bytes_length", SqlDbType.BigInt).Value = file.BytesLength;
        command.Parameters.Add("@sha256_hex", SqlDbType.Char, 64).Value = file.Sha256Hex;
        command.Parameters.Add("@storage_kind", SqlDbType.VarChar, 16).Value = file.StorageKind;
        command.Parameters.Add("@storage_key", SqlDbType.NVarChar, 1024).Value = (object?)file.StorageKey ?? DBNull.Value;
        command.Parameters.Add("@data", SqlDbType.VarBinary, -1).Value = (object?)file.Data ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(ct);
    }

}
