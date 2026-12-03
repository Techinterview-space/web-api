using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Amazon;
using Amazon.Runtime;
using Infrastructure.Ai;
using Infrastructure.Services.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;

namespace Web.Api.Setup;

internal static class OutboundHttpJournalConfig
{
    public static void AddOutboundHttpJournal(this IServiceCollection services)
    {
        services.AddHttpClient();
        services.ConfigureHttpClientDefaults(builder => builder.RemoveAllLoggers());
        services.AddSingleton<AiUsageReader>();
        services.AddSingleton<IHttpMessageHandlerBuilderFilter, JournalHandlerFilter>();
        services.AddHostedService<S3HttpJournalLifecycle>();
    }

    private sealed class JournalHandlerFilter : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next)
        {
            return builder =>
            {
                next(builder);
                builder.AdditionalHandlers.Add(new ExternalRequestHandler(
                    builder.Services.GetRequiredService<ExternalRequestJournal>(),
                    builder.Services.GetRequiredService<AiUsageReader>(),
                    builder.Services.GetRequiredService<TimeProvider>(),
                    builder.Name));
            };
        }
    }

    private sealed class S3HttpJournalLifecycle : IHostedService
    {
        private readonly JournaledAwsHttpClientFactory _factory;

        public S3HttpJournalLifecycle(ExternalRequestJournal journal, AiUsageReader usageReader, TimeProvider clock)
        {
            _factory = new JournaledAwsHttpClientFactory(journal, usageReader, clock);
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            AWSConfigs.HttpClientFactory ??= _factory;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            if (ReferenceEquals(AWSConfigs.HttpClientFactory, _factory))
            {
                AWSConfigs.HttpClientFactory = null;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class JournaledAwsHttpClientFactory : Amazon.Runtime.HttpClientFactory
    {
        private readonly ExternalRequestJournal _journal;
        private readonly AiUsageReader _usageReader;
        private readonly TimeProvider _clock;

        public JournaledAwsHttpClientFactory(ExternalRequestJournal journal, AiUsageReader usageReader, TimeProvider clock)
        {
            _journal = journal;
            _usageReader = usageReader;
            _clock = clock;
        }

        public override HttpClient CreateHttpClient(IClientConfig clientConfig)
        {
            var transport = new HttpClientHandler
            {
                AllowAutoRedirect = clientConfig.AllowAutoRedirect,
                AutomaticDecompression = DecompressionMethods.None,
                Proxy = clientConfig.GetWebProxy(),
            };
            if (clientConfig.MaxConnectionsPerServer is int maxConnections)
            {
                transport.MaxConnectionsPerServer = maxConnections;
            }

            if (transport.Proxy != null && clientConfig.ProxyCredentials != null)
            {
                transport.Proxy.Credentials = clientConfig.ProxyCredentials;
            }

            var journaled = new ExternalRequestHandler(_journal, _usageReader, _clock, "S3")
            {
                InnerHandler = transport,
            };
            var client = new HttpClient(journaled);
            if (clientConfig.Timeout is TimeSpan timeout)
            {
                client.Timeout = timeout;
            }

            return client;
        }
    }
}
