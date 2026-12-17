using System.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using UpTextApi.Configuration;
using UpTextApi.Services;

namespace UpTextApi.Tests;

public class SqlExecutionCancellationTests
{
    [Test]
    public async Task InvalidJson_QueuesLogBeforeWorkerStarts()
    {
        var resolver = new Resolver
        {
            Value = new ServiceConfiguration { SqlSchema = "crmapi", SqlConnectionString = "unused" }
        };
        var log = CreateQueue();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var executor = new SqlWebApiExecutor(resolver, cache, new ConfigurationBuilder().Build(),
            log, NullLogger<SqlWebApiExecutor>.Instance, new TestEnvironment());
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Body = new MemoryStream("{invalid}"u8.ToArray());

        await executor.ExecuteAsync(context.Request, "crmapi", "deals", null, null, CancellationToken.None);

        log.Complete();
        var entries = new List<SqlLogEntry>();
        await foreach (var entry in log.ReadAllAsync(default)) entries.Add(entry);
        Assert.That(entries, Has.Count.EqualTo(1));
        Assert.That(entries[0].ReturnValue, Is.EqualTo(400));
    }

    private static SqlLogQueue CreateQueue() => new(Microsoft.Extensions.Options.Options.Create(
        new SqlLogOptions { ConnectionString = "unused", QueueCapacity = 1 }));

    [Test]
    public async Task FullQueue_WaitsForCapacityAndHonorsCancellation()
    {
        var queue = CreateQueue();
        var entry = new SqlLogEntry("test", "1", 200, "", "", "", "", "");
        await queue.EnqueueAsync(entry, default);
        using var cancellation = new CancellationTokenSource();
        var pending = queue.EnqueueAsync(entry, cancellation.Token);
        Assert.That(pending.IsCompleted, Is.False);
        cancellation.Cancel();
        await Assert.CatchAsync<OperationCanceledException>(async () => await pending);
    }

    [Test]
    public async Task Stop_DrainsAcceptedEntriesInOrderEvenAfterRequestCancellation()
    {
        var queue = CreateQueue();
        var log = new RecordingLog();
        using var writer = new SqlLogWriter(queue, log, NullLogger<SqlLogWriter>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var request = new CancellationTokenSource();
        var first = new SqlLogEntry("first", "1", 200, "", "", "", "", "");
        await queue.EnqueueAsync(first, request.Token);
        request.Cancel();
        await writer.StartAsync(timeout.Token);
        await queue.EnqueueAsync(first with { ApiName = "second" }, timeout.Token);
        await writer.StopAsync(timeout.Token);
        Assert.That(log.Names, Is.EqualTo(new[] { "first", "second" }));
    }

    [Test]
    public async Task DisabledQueue_DiscardsEntries()
    {
        var queue = new SqlLogQueue(Microsoft.Extensions.Options.Options.Create(new SqlLogOptions()));
        await queue.EnqueueAsync(new SqlLogEntry("test", "1", 200, "", "", "", "", ""), default);
        queue.Complete();
        await foreach (var _ in queue.ReadAllAsync(default)) Assert.Fail("Logging is disabled");
    }

    [Test]
    public async Task CanceledRequest_DoesNotResolveServiceOpenConnectionOrLog()
    {
        var resolver = new Resolver();
        var log = new RecordingQueue();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var executor = new SqlWebApiExecutor(resolver, cache, new ConfigurationBuilder().Build(),
            log, NullLogger<SqlWebApiExecutor>.Instance, new TestEnvironment());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var context = new DefaultHttpContext();

        var result = await executor.ExecuteAsync(context.Request, "crmapi", "deals", null, null,
            cancellation.Token);

        Assert.Multiple(() =>
        {
            Assert.That(((IStatusCodeHttpResult)result).StatusCode, Is.EqualTo(499));
            Assert.That(resolver.Calls, Is.Zero);
            Assert.That(log.Calls, Is.Zero);
        });
    }

    [Test]
    public async Task ConnectionFailure_ReturnsServiceUnavailableWithoutOpeningLoggingConnection()
    {
        // Reserve then release a local port with no SQL listener; no database is required.
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var resolver = new Resolver
        {
            Value = new ServiceConfiguration
            {
                SqlSchema = "crmapi",
                SqlConnectionString = $"Server=127.0.0.1,{port};User ID=test;Password=test;Connect Timeout=1;Pooling=false;Encrypt=false"
            }
        };
        var log = new RecordingQueue();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var executor = new SqlWebApiExecutor(resolver, cache, new ConfigurationBuilder().Build(),
            log, NullLogger<SqlWebApiExecutor>.Instance, new TestEnvironment());
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Response.Body = new MemoryStream();

        var result = await executor.ExecuteAsync(context.Request, "crmapi", "deals", null, null,
            CancellationToken.None);
        await result.ExecuteAsync(context);

        Assert.Multiple(() =>
        {
            Assert.That(context.Response.StatusCode, Is.EqualTo(503));
            Assert.That(log.Calls, Is.Zero);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReadTableAsync_PreservesRowsTypesNullsAndBinary(bool firstRowAvailable)
    {
        var source = new DataTable();
        source.Columns.Add("id", typeof(int));
        source.Columns.Add("name", typeof(string));
        source.Columns.Add("data", typeof(byte[]));
        source.Rows.Add(1, DBNull.Value, new byte[] { 1, 2 });
        source.Rows.Add(2, "second", new byte[] { 3 });
        using var reader = source.CreateDataReader();
        if (firstRowAvailable) await reader.ReadAsync();

        var table = await SqlWebApiExecutor.ReadTableAsync(reader, CancellationToken.None, firstRowAvailable);

        Assert.Multiple(() =>
        {
            Assert.That(table.Rows.Count, Is.EqualTo(2));
            Assert.That(table.Columns["id"]!.DataType, Is.EqualTo(typeof(int)));
            Assert.That(table.Rows[0]["name"], Is.EqualTo(DBNull.Value));
            Assert.That(table.Rows[0]["data"], Is.EqualTo(new byte[] { 1, 2 }));
            Assert.That(table.Rows[1]["name"], Is.EqualTo("second"));
        });
    }

    [Test]
    public async Task ReadTableAsync_ObservesCancellation()
    {
        using var reader = new DataTable().CreateDataReader();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await SqlWebApiExecutor.ReadTableAsync(reader, cancellation.Token));
    }

    [Test]
    public void TableSerialization_PreservesNestedJsonNullsAndResponseShape()
    {
        using var table = new DataTable();
        table.Columns.Add("tags");
        table.Columns.Add("note");
        table.Columns.Add("id", typeof(int));
        table.Rows.Add("[1,2]", DBNull.Value, 7);
        const string row = """{"tags":[1,2],"note":null,"id":7}""";
        Assert.That(SqlWebApiExecutor.SerializeDataTable(table, true), Is.EqualTo(row));
        Assert.That(SqlWebApiExecutor.SerializeDataTable(table, false), Is.EqualTo($"[{row}]"));
    }

    private sealed class Resolver : IServiceConfigResolver
    {
        public int Calls { get; private set; }
        public ServiceConfiguration? Value { get; init; }
        public bool TryGet(string name, out ServiceConfiguration configuration)
        {
            Calls++;
            configuration = Value ?? new ServiceConfiguration();
            return Value is not null;
        }
    }

    private sealed class RecordingQueue : ISqlLogQueue
    {
        public bool Enabled => true;
        public int Calls { get; private set; }
        public ValueTask EnqueueAsync(SqlLogEntry entry, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingLog : ISqlLog
    {
        public List<string> Names { get; } = [];
        public Task EnsureTableAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<long> PurgeOlderThanAsync(TimeSpan retention, int batchSize, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ServiceLogStatusResult> ReadServiceStatusAsync(string service, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SqlProcedureSource?> ReadProcedureSourceAsync(string procedure, string? connectionString = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SqlLogRow>> ReadAsync(string? service, int? maxHours, int? aboveTime,
            bool? onlySqlError, bool? userError, bool? today, string? procedure, int fromRow, int toRow,
            SqlLogSortColumn sortColumn, SqlLogSortDirection sortDirection, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task LogAsync(SqlLogEntry entry, CancellationToken cancellationToken = default)
        {
            Names.Add(entry.ApiName);
            return Task.CompletedTask;
        }
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = "/tmp";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
