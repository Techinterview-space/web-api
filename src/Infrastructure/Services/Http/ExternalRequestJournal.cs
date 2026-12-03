using System.Transactions;
using Domain.Entities.ExternalRequests;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure.Services.Http;

public class ExternalRequestJournal
{
    private static readonly AsyncLocal<bool> Writing = new AsyncLocal<bool>();

    private readonly IServiceScopeFactory _scopeFactory;

    public ExternalRequestJournal(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    public static bool IsWriting => Writing.Value;

    public Task StartAsync(ExternalRequestLog entry, CancellationToken cancellationToken)
    {
        return WriteAsync(database =>
        {
            database.ExternalRequestLogs.Add(entry);
            return database.SaveChangesAsync(cancellationToken);
        });
    }

    public Task CompleteAsync(Guid id, ExternalRequestCompletion completion, CancellationToken cancellationToken)
    {
        return WriteAsync(async database =>
        {
            var entry = await database.ExternalRequestLogs.SingleAsync(x => x.Id == id, cancellationToken);

            entry.DurationMs = completion.DurationMs;
            entry.StatusCode = completion.StatusCode;
            entry.Outcome = completion.Outcome;
            entry.Error = completion.Error;
            entry.ResponseBody = completion.ResponseBody;
            entry.ResponseBodyTruncated = completion.ResponseBodyTruncated;
            entry.ProviderRequestId = completion.ProviderRequestId;
            entry.ResponseModel = completion.Usage?.ResponseModel;
            entry.InputTokens = completion.Usage?.InputTokens;
            entry.CachedInputTokens = completion.Usage?.CachedInputTokens;
            entry.CacheWriteInputTokens = completion.Usage?.CacheWriteInputTokens;
            entry.OutputTokens = completion.Usage?.OutputTokens;
            entry.ReasoningTokens = completion.Usage?.ReasoningTokens;
            entry.TotalTokens = completion.Usage?.TotalTokens;
            entry.EstimatedCostUsd = completion.Usage?.EstimatedCostUsd;
            entry.PriceVersion = completion.Usage?.PriceVersion;

            await database.SaveChangesAsync(cancellationToken);
        });
    }

    private async Task WriteAsync(Func<DatabaseContext, Task> write)
    {
        var wasWriting = Writing.Value;
        Writing.Value = true;
        try
        {
            using var independentTransaction = new TransactionScope(
                TransactionScopeOption.Suppress,
                TransactionScopeAsyncFlowOption.Enabled);
            await using var scope = _scopeFactory.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<DatabaseContext>();
            await write(database);
            independentTransaction.Complete();
        }
        finally
        {
            Writing.Value = wasWriting;
        }
    }
}
