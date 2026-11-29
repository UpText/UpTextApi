namespace UpTextApi.Configuration;

public sealed class ServiceConfigurations
{
    public const string SectionName = "Services";

    public Dictionary<string, ServiceConfiguration> Services { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ServiceConfiguration
{
    public string SqlSchema { get; set; } = string.Empty;
    public string TableSchema { get; set; } = "dbo";
    public string SqlConnectionString { get; set; } = string.Empty;
    public bool SqlGenerator { get; set; } = true;
    public FileStorageOptions FileStorage { get; set; } = new();
    // CRM uses crm.objects by default. Other services can opt in explicitly.
    public string? FileStorageSchema { get; set; }
    public string? FileObjectSchema => string.IsNullOrWhiteSpace(FileStorageSchema)
        ? (string.Equals(SqlSchema, "crmapi", StringComparison.OrdinalIgnoreCase) ? "crm" : null)
        : FileStorageSchema;
}

public sealed class FileStorageOptions
{
    // Empty means SQL for new files. Existing filesystem files still require their root.
    public string? RootPath { get; set; }
    public long MaxUploadBytes { get; set; } = 100 * 1024 * 1024;
    // Authenticated HTTP/1 uploads can take longer to start sending their body.
    // The server's minimum bytes/second remains enforced after this grace period.
    public int UploadGracePeriodSeconds { get; set; } = 30;
}
