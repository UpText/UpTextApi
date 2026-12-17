using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using UpTextApi.Configuration;
using UpTextApi.Services;

namespace UpTextApi.Tests;

public class ProcedureParameterCacheTests
{
    [Test]
    public async Task ConcurrentMisses_DeriveOnceAndKeepRequestValuesSeparate()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new ProcedureParameterCache(memory);
        var service = new ServiceConfiguration();
        using var first = new SqlCommand("dbo.read");
        using var second = new SqlCommand("dbo.read");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        void Derive(SqlCommand command)
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            release.Task.Wait(timeout.Token);
            command.Parameters.Add("@id", SqlDbType.Int);
        }

        var owner = Task.Run(async () => await cache.PopulateAsync(service, first, timeout.Token, Derive));
        await started.Task.WaitAsync(timeout.Token);
        var other = cache.PopulateAsync(service, second, timeout.Token, Derive);
        release.SetResult();
        await owner;
        await other;
        first.Parameters[0].Value = 42;
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(second.Parameters[0].Value, Is.Null);
        using var third = new SqlCommand("dbo.read");
        await cache.PopulateAsync(service, third, timeout.Token, Derive);
        Assert.That(third.Parameters[0].Value, Is.Null);
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public async Task FailedDiscovery_CanRetryAndDifferentServicesDoNotShareMetadata()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new ProcedureParameterCache(memory);
        var service = new ServiceConfiguration();
        using var first = new SqlCommand("dbo.read");
        using var second = new SqlCommand("dbo.read");
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await cache.PopulateAsync(service, first, default, _ => throw new InvalidOperationException()));
        await cache.PopulateAsync(service, first, default, c => c.Parameters.Add("@id", SqlDbType.Int));
        await cache.PopulateAsync(new ServiceConfiguration(), second, default,
            c => c.Parameters.Add("@name", SqlDbType.NVarChar));
        Assert.That(first.Parameters[0].ParameterName, Is.EqualTo("@id"));
        Assert.That(second.Parameters[0].ParameterName, Is.EqualTo("@name"));
    }
}
