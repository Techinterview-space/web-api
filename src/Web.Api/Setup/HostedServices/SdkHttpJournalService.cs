using System;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure.Services.Http;
using Microsoft.Extensions.Hosting;

namespace Web.Api.Setup.HostedServices;

internal sealed class SdkHttpJournalService : BackgroundService
{
    private readonly SdkHttpRequestObserver _observer;
    private readonly ExternalRequestJournal _journal;

    public SdkHttpJournalService(SdkHttpRequestObserver observer, ExternalRequestJournal journal)
    {
        _observer = observer;
        _journal = journal;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in _observer.ReadAllAsync(CancellationToken.None))
        {
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _journal.StartAsync(request.Entry, deadline.Token);
                await _journal.CompleteAsync(request.Entry.Id, request.Completion, deadline.Token);
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Could not write outbound SDK log {request.Entry.Id}: {exception.GetType().Name}");
            }
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _observer.Dispose();
        return base.StopAsync(cancellationToken);
    }
}
