using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace UpTextApi.Services;

public interface ISqlLogQueue
{
    bool Enabled { get; }
    ValueTask EnqueueAsync(SqlLogEntry entry, CancellationToken cancellationToken);
}

public sealed class SqlLogQueue(IOptions<SqlLogOptions> options) : ISqlLogQueue
{
    public bool Enabled { get; } = !string.IsNullOrWhiteSpace(options.Value.ConnectionString);
    private readonly Channel<SqlLogEntry> entries = Channel.CreateBounded<SqlLogEntry>(
        new BoundedChannelOptions(options.Value.QueueCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });

    public ValueTask EnqueueAsync(SqlLogEntry entry, CancellationToken cancellationToken) =>
        Enabled ? entries.Writer.WriteAsync(entry, cancellationToken) : ValueTask.CompletedTask;

    internal IAsyncEnumerable<SqlLogEntry> ReadAllAsync(CancellationToken cancellationToken) =>
        entries.Reader.ReadAllAsync(cancellationToken);

    internal void Complete() => entries.Writer.TryComplete();
}

public sealed class SqlLogWriter(SqlLogQueue queue, ISqlLog log, ILogger<SqlLogWriter> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var entry in queue.ReadAllAsync(stoppingToken))
        {
            stoppingToken.ThrowIfCancellationRequested();
            try
            {
                await log.LogAsync(entry, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Failed to write queued SQL log for {ApiName}", entry.ApiName);
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // Let accepted writes finish before BackgroundService cancels the worker.
        queue.Complete();
        try
        {
            if (ExecuteTask is not null)
                await ExecuteTask.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Shutdown timed out while draining SQL logs. Pending entries may be lost.");
        }
        finally
        {
            await base.StopAsync(cancellationToken);
        }
    }
}
