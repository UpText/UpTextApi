using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using UpTextApi.Configuration;

namespace UpTextApi.Services;

public sealed class FileStorageHealthCheck(IOptions<ServiceConfigurations> services) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        foreach (var (name, service) in services.Value.Services)
        {
            if (service.FileObjectSchema is null) continue;
            if (service.FileStorage.MaxUploadBytes <= 0 || service.FileStorage.UploadGracePeriodSeconds is < 2 or > 300)
                return HealthCheckResult.Unhealthy($"Invalid upload limits for {name}.");
            if (string.IsNullOrWhiteSpace(service.FileStorage.RootPath)) continue;
            string? probe = null;
            try
            {
                var root = FileStorage.GetRoot(service.FileStorage);
                probe = Path.Combine(root, ".uptext-write-check-" + Guid.NewGuid().ToString("N"));
                await File.WriteAllBytesAsync(probe, [0], cancellationToken);
                File.Delete(probe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return HealthCheckResult.Unhealthy($"Filesystem storage for {name} is not accessible.");
            }
            finally
            {
                if (probe is not null)
                {
                    try { File.Delete(probe); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        return HealthCheckResult.Healthy("File storage is available.");
    }
}
