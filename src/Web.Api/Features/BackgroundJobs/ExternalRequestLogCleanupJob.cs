using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Web.Api.Features.BackgroundJobs;

public class ExternalRequestLogCleanupJob : InvocableJobBase<ExternalRequestLogCleanupJob>
{
    private const int BatchSize = 1000;

    private readonly DatabaseContext _database;
    private readonly TimeProvider _clock;

    public ExternalRequestLogCleanupJob(
        ILogger<ExternalRequestLogCleanupJob> logger,
        DatabaseContext database,
        TimeProvider clock)
        : base(logger)
    {
        _database = database;
        _clock = clock;
    }

    public override async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var cutoff = _clock.GetUtcNow().UtcDateTime;
        var expired = _database.ExternalRequestLogs.Where(x => x.ExpiresAtUtc <= cutoff);
        var deleted = 0;

        while (true)
        {
            var batch = await expired
                .OrderBy(x => x.ExpiresAtUtc)
                .ThenBy(x => x.Id)
                .Select(x => x.Id)
                .Take(BatchSize)
                .ToArrayAsync(cancellationToken);

            if (batch.Length == 0)
            {
                break;
            }

            deleted += await expired
                .Where(x => batch.Contains(x.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }

        Logger.LogInformation("Deleted {Count} expired external request logs", deleted);
    }
}
