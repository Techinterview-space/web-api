using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Domain.Entities.ExternalRequests;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services.Http;

public sealed class SdkHttpRequestObserver : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object>>, IDisposable
{
    private const string StartEvent = "System.Net.Http.HttpRequestOut.Start";
    private const string StopEvent = "System.Net.Http.HttpRequestOut.Stop";
    private const string ExceptionEvent = "System.Net.Http.Exception";

    private readonly IDisposable _subscription;
    private readonly ConcurrentBag<IDisposable> _subscribers = new ConcurrentBag<IDisposable>();
    private readonly ConditionalWeakTable<HttpRequestMessage, InFlight> _requests = new ConditionalWeakTable<HttpRequestMessage, InFlight>();
    private readonly Channel<ObservedRequest> _completed = Channel.CreateBounded<ObservedRequest>(new BoundedChannelOptions(1024)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });

    private readonly Uri _elasticsearch;
    private readonly Uri _s3Endpoint;
    private long _dropped;

    public SdkHttpRequestObserver(IConfiguration configuration)
    {
        Uri.TryCreate(configuration.GetConnectionString("Elasticsearch"), UriKind.Absolute, out _elasticsearch);
        Uri.TryCreate(configuration["S3:CloudStorageUrl"], UriKind.Absolute, out _s3Endpoint);
        _subscription = DiagnosticListener.AllListeners.Subscribe(this);
    }

    public IAsyncEnumerable<ObservedRequest> ReadAllAsync(CancellationToken cancellationToken)
    {
        return _completed.Reader.ReadAllAsync(cancellationToken);
    }

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == "HttpHandlerDiagnosticListener")
        {
            _subscribers.Add(listener.Subscribe(this, name => name.StartsWith("System.Net.Http.HttpRequestOut", StringComparison.Ordinal) || name == ExceptionEvent));
        }
    }

    public void OnNext(KeyValuePair<string, object> value)
    {
        try
        {
            if (ReadPayload<HttpRequestMessage>(value.Value, "Request") is not HttpRequestMessage request ||
                request.Options.TryGetValue(ExternalRequestLoggingOptions.Instrumented, out _))
            {
                return;
            }

            switch (value.Key)
            {
                case StartEvent:
                    Start(request);
                    break;
                case ExceptionEvent when _requests.TryGetValue(request, out var attempt):
                    attempt.Exception = ReadPayload<Exception>(value.Value, "Exception");
                    break;
                case StopEvent when _requests.TryGetValue(request, out var finished):
                    _requests.Remove(request);
                    Complete(finished, ReadPayload<HttpResponseMessage>(value.Value, "Response"), value.Value);
                    break;
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Could not observe an SDK HTTP request: {exception.GetType().Name}");
        }
    }

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }

    public void Dispose()
    {
        _subscription.Dispose();
        foreach (var subscriber in _subscribers)
        {
            subscriber.Dispose();
        }

        _completed.Writer.TryComplete();
    }

    private static T ReadPayload<T>(object payload, string property)
    {
        return payload?.GetType().GetProperty(property)?.GetValue(payload) is T value ? value : default;
    }

    private void Start(HttpRequestMessage request)
    {
        var uri = request.RequestUri;
        var service = EndpointMatches(uri, _elasticsearch) ? "Elasticsearch"
            : EndpointMatches(uri, _s3Endpoint) || uri?.Host.Contains(".amazonaws.com", StringComparison.OrdinalIgnoreCase) == true
                ? "S3" : uri?.Host ?? "HTTP";
        var secrets = ExternalRequestHandler.GetSecrets(request);
        var body = service == "Elasticsearch" && uri?.AbsolutePath.EndsWith("/_bulk", StringComparison.Ordinal) == true
            ? ExternalRequestBodies.Metadata(request.Content)
            : ExternalRequestBodies.ReadBuffered(request.Content, service, secrets);
        var entry = new ExternalRequestLog(
            Guid.NewGuid(),
            service,
            request.Method.Method,
            ExternalRequestCapture.SanitizeUrl(uri),
            DateTime.UtcNow,
            body.Body,
            body.Truncated,
            ExternalRequestHandler.GetCorrelationId(request),
            null);
        _requests.AddOrUpdate(request, new InFlight(entry, Stopwatch.GetTimestamp(), secrets));
    }

    private void Complete(InFlight request, HttpResponseMessage response, object payload)
    {
        var body = ExternalRequestBodies.ReadBuffered(response?.Content, request.Entry.Service, request.Secrets);
        var status = (int?)response?.StatusCode;
        var outcome = status.HasValue ? "response" : request.Exception != null ? ExternalRequestHandler.FailureOutcome(request.Exception)
            : ReadPayload<TaskStatus>(payload, "RequestTaskStatus") == TaskStatus.Canceled ? "cancelled" : "network_error";
        var completion = new ExternalRequestCompletion
        {
            DurationMs = (long)Stopwatch.GetElapsedTime(request.Timestamp).TotalMilliseconds,
            StatusCode = status,
            Outcome = outcome,
            Error = request.Exception != null ? ExternalRequestHandler.FailureDescription(request.Exception) : status >= 400 ? $"HTTP {status}" : null,
            ResponseBody = body.Body,
            ResponseBodyTruncated = body.Truncated,
            ProviderRequestId = response == null ? null : ExternalRequestHandler.ProviderRequestId(response, request.Secrets),
        };
        if (!_completed.Writer.TryWrite(new ObservedRequest(request.Entry, completion)))
        {
            var dropped = Interlocked.Increment(ref _dropped);
            if (dropped == 1 || dropped % 100 == 0)
            {
                Console.Error.WriteLine($"Outbound SDK journal queue is full. Dropped requests: {dropped}");
            }
        }
    }

    private static bool EndpointMatches(Uri actual, Uri configured)
    {
        return actual != null && configured != null && actual.Port == configured.Port &&
            string.Equals(actual.Host, configured.Host, StringComparison.OrdinalIgnoreCase);
    }

    public sealed class ObservedRequest
    {
        public ObservedRequest(ExternalRequestLog entry, ExternalRequestCompletion completion)
        {
            Entry = entry;
            Completion = completion;
        }

        public ExternalRequestLog Entry { get; }

        public ExternalRequestCompletion Completion { get; }
    }

    private sealed class InFlight
    {
        public InFlight(ExternalRequestLog entry, long timestamp, string[] secrets)
        {
            Entry = entry;
            Timestamp = timestamp;
            Secrets = secrets;
        }

        public ExternalRequestLog Entry { get; }

        public long Timestamp { get; }

        public string[] Secrets { get; }

        public Exception Exception { get; set; }
    }
}
