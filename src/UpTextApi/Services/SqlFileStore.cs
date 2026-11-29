using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using UpTextApi.Configuration;

namespace UpTextApi.Services;

public interface ISqlFileStore
{
    Task<IReadOnlySet<FileReference>> FindAsync(string service, string tenant, IReadOnlyList<FileReference> files, CancellationToken ct);
    Task<StoredSqlFile?> ReadAsync(string service, string tenant, FileReference file, CancellationToken ct);
}

public sealed record StoredSqlFile(string ContentType, byte[] Data);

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
        return new(reader.IsDBNull(0) ? "application/octet-stream" : reader.GetString(0), (byte[])reader.GetValue(1));
    }
}
