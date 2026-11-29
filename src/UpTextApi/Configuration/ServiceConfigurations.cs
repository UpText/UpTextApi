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
    // CRM uses crm.objects by default. Other services can opt in explicitly.
    public string? FileStorageSchema { get; set; }
    public string? FileObjectSchema => string.IsNullOrWhiteSpace(FileStorageSchema)
        ? (string.Equals(SqlSchema, "crmapi", StringComparison.OrdinalIgnoreCase) ? "crm" : null)
        : FileStorageSchema;
}
