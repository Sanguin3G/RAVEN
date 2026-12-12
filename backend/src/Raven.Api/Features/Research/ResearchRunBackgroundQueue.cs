using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Raven.Api.Features.Research;

public interface IResearchRunBackgroundQueue
{
    ValueTask EnqueueAsync(Guid runId, Guid companyId, DiscoverResearchRequest request, CancellationToken cancellationToken = default);
    bool Cancel(Guid runId);
}

public sealed record ResearchRunWork(Guid RunId, Guid CompanyId, DiscoverResearchRequest Request);

public sealed class ResearchRunBackgroundQueue : BackgroundService, IResearchRunBackgroundQueue
{
    private readonly Channel<ResearchRunWork> queue = Channel.CreateUnbounded<ResearchRunWork>();
    private readonly IServiceScopeFactory scopeFactory;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> active = new();

    private readonly ILogger<ResearchRunBackgroundQueue> logger;

    public ResearchRunBackgroundQueue(IServiceScopeFactory scopeFactory, ILogger<ResearchRunBackgroundQueue> logger)
    {
        this.scopeFactory = scopeFactory;
        this.logger = logger;
    }

    public ValueTask EnqueueAsync(Guid runId, Guid companyId, DiscoverResearchRequest request, CancellationToken cancellationToken = default) =>
        queue.Writer.WriteAsync(new ResearchRunWork(runId, companyId, request), cancellationToken);

    public bool Cancel(Guid runId)
    {
        if (!active.TryGetValue(runId, out var cancellation)) return false;
        cancellation.Cancel();
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var work in queue.Reader.ReadAllAsync(stoppingToken))
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            active[work.RunId] = cancellation;
            try
            {
                using var scope = scopeFactory.CreateScope();
                var research = scope.ServiceProvider.GetRequiredService<IResearchCompanyService>();
                await research.DiscoverAsync(work.CompanyId, work.Request with { ResearchRunId = work.RunId }, cancellation.Token);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // The explicit cancel endpoint owns the persisted terminal state.
            }
            catch (Exception exception)
            {
                // The research service records provider failures on the run. When the failure
                // was recording itself (a locked database, say), the run would stay "running"
                // forever, so mark it failed here. Keep the worker alive for the next company.
                await MarkFailedAsync(work.RunId, exception, stoppingToken);
            }
            finally
            {
                active.TryRemove(work.RunId, out _);
            }
        }
    }

    private async Task MarkFailedAsync(Guid runId, Exception exception, CancellationToken cancellationToken)
    {
        logger.LogWarning(exception, "Research run {RunId} stopped unexpectedly.", runId);
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<Raven.Api.Data.RavenDbContext>();
            var run = await db.ResearchRuns.FindAsync([runId], cancellationToken);
            if (run is null || run.Stage is not (ResearchStage.Identifying or ResearchStage.Discovering or ResearchStage.Grounding or ResearchStage.Acquiring)) return;
            run.Status = ResearchRunStatus.Failed;
            run.Stage = ResearchStage.Failed;
            run.CompletedAt = DateTimeOffset.UtcNow;
            run.Error = "Research stopped unexpectedly. Start it again.";
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception recordFailure) when (recordFailure is not OperationCanceledException)
        {
            logger.LogWarning(recordFailure, "Could not mark research run {RunId} as failed.", runId);
        }
    }
}
