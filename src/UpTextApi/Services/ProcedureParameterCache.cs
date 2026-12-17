using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using UpTextApi.Configuration;

namespace UpTextApi.Services;

internal sealed class ProcedureParameterCache(IMemoryCache cache)
{
    // Fixed stripes bound synchronization state even for unknown procedure names.
    private readonly SemaphoreSlim[] gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    internal async ValueTask PopulateAsync(ServiceConfiguration service, SqlCommand command,
        CancellationToken cancellationToken, Action<SqlCommand>? derive = null)
    {
        var key = (service, command.CommandText);
        if (!cache.TryGetValue(key, out SqlParameter[]? templates))
        {
            var gate = gates[(uint)key.GetHashCode() % gates.Length];
            await gate.WaitAsync(cancellationToken);
            try
            {
                if (!cache.TryGetValue(key, out templates))
                {
                    // DeriveParameters is synchronous. Only the cache miss owner calls it.
                    (derive ?? SqlCommandBuilder.DeriveParameters)(command);
                    templates = command.Parameters.Cast<SqlParameter>().Select(Clone).ToArray();
                    cache.Set(key, templates, TimeSpan.FromMinutes(5));
                    return;
                }
            }
            finally
            {
                gate.Release();
            }
        }

        foreach (var template in templates!)
            command.Parameters.Add(Clone(template));
    }

    private static SqlParameter Clone(SqlParameter parameter) => (SqlParameter)((ICloneable)parameter).Clone();
}
