using System.Diagnostics;
using Domain.Entities.ExternalRequests;
using Infrastructure.Ai;

namespace Infrastructure.Services.Http;

public sealed class ExternalRequestHandler : DelegatingHandler
{
    private static readonly string[] CredentialHeaders =
    {
        "Authorization", "Proxy-Authorization", "X-Api-Key", "Api-Key", "X-Auth-Token", "Cookie",
    };

    private readonly ExternalRequestJournal _journal;
    private readonly AiUsageReader _usageReader;
    private readonly string _clientName;
    private readonly TimeProvider _clock;

    public ExternalRequestHandler(
        ExternalRequestJournal journal,
        AiUsageReader usageReader,
        TimeProvider clock,
        string clientName)
    {
        _journal = journal;
        _usageReader = usageReader;
        _clock = clock;
        _clientName = clientName;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Options.TryGetValue(ExternalRequestLogOptions.Id, out var id) ||
            request.Options.TryGetValue(ExternalRequestLoggingOptions.Instrumented, out _))
        {
            id = Guid.NewGuid();
            request.Options.Set(ExternalRequestLogOptions.Id, id);
        }

        request.Options.Set(ExternalRequestLoggingOptions.Instrumented, true);
        request.Options.TryGetValue(ExternalRequestLogOptions.RequestedModel, out var requestedModel);
        var service = ServiceName(request.RequestUri);
        var secrets = GetSecrets(request);
        var requestBody = await ExternalRequestBodies.ReadRequestAsync(request.Content, service, secrets, cancellationToken);
        var entry = new ExternalRequestLog(
            id,
            service,
            request.Method.Method,
            ExternalRequestCapture.SanitizeUrl(request.RequestUri),
            _clock.GetUtcNow().UtcDateTime,
            requestBody.Body,
            requestBody.Truncated,
            GetCorrelationId(request),
            requestedModel == null ? null : ExternalRequestCapture.SanitizeString(requestedModel, secrets));

        await _journal.StartAsync(entry, cancellationToken);
        var started = Stopwatch.GetTimestamp();
        HttpResponseMessage response = null;
        try
        {
            response = await base.SendAsync(request, cancellationToken);
            var body = await ExternalRequestBodies.ReadResponseAsync(response, service, secrets, cancellationToken);
            await TryCompleteAsync(id, new ExternalRequestCompletion
            {
                StatusCode = (int)response.StatusCode,
                DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                Outcome = "response",
                Error = response.IsSuccessStatusCode ? null : $"HTTP {(int)response.StatusCode}",
                ResponseBody = body.Body,
                ResponseBodyTruncated = body.Truncated,
                ProviderRequestId = ProviderRequestId(response, secrets),
                Usage = ReadUsage(service, body.Raw, requestedModel, secrets),
            });
            return response;
        }
        catch (Exception exception)
        {
            await TryCompleteAsync(id, new ExternalRequestCompletion
            {
                StatusCode = (int?)response?.StatusCode,
                DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                Outcome = FailureOutcome(exception),
                Error = FailureDescription(exception),
            });
            response?.Dispose();
            throw;
        }
    }

    internal static string GetCorrelationId(HttpRequestMessage request)
    {
        if (!request.Options.TryGetValue(ExternalRequestLogOptions.CorrelationId, out var correlation))
        {
            correlation = Activity.Current?.TraceId.ToString();
        }

        return Guid.TryParse(correlation, out _) ? correlation : Activity.Current?.TraceId.ToString();
    }

    internal static string[] GetSecrets(HttpRequestMessage request)
    {
        var secrets = new List<string>();
        foreach (var header in CredentialHeaders)
        {
            if (!request.Headers.TryGetValues(header, out var values))
            {
                continue;
            }

            foreach (var value in values)
            {
                if (header == "Cookie")
                {
                    secrets.AddRange(value.Split(';').Select(part => part.Split('=', 2).Last().Trim()));
                    continue;
                }

                secrets.Add(value);
                var index = value.IndexOf(' ');
                if (index >= 0)
                {
                    secrets.Add(value.Substring(index + 1));
                }
            }
        }

        return secrets.ToArray();
    }

    internal static string ProviderRequestId(HttpResponseMessage response, IReadOnlyCollection<string> secrets)
    {
        foreach (var name in new[] { "x-request-id", "request-id", "x-amz-request-id", "x-github-request-id" })
        {
            if (response.Headers.TryGetValues(name, out var values) && values.FirstOrDefault() is string id)
            {
                var sanitized = ExternalRequestCapture.SanitizeString(id, secrets);
                return sanitized[..Math.Min(sanitized.Length, 128)];
            }
        }

        return null;
    }

    internal static string FailureOutcome(Exception exception)
    {
        if (exception is TimeoutException || exception.InnerException is TimeoutException)
        {
            return "timeout";
        }

        return exception is OperationCanceledException ? "cancelled" : "network_error";
    }

    internal static string FailureDescription(Exception exception)
    {
        return exception is HttpRequestException request
            ? $"{nameof(HttpRequestException)} ({request.HttpRequestError})"
            : exception.GetType().Name;
    }

    private string ServiceName(Uri uri)
    {
        if (!string.IsNullOrEmpty(_clientName))
        {
            return _clientName;
        }

        return uri?.Host ?? "HTTP";
    }

    private AiRequestUsage ReadUsage(string service, string raw, string requestedModel, IReadOnlyCollection<string> secrets)
    {
        try
        {
            var usage = _usageReader.Read(service, raw, requestedModel);
            if (usage?.ResponseModel is string model)
            {
                return usage with { ResponseModel = ExternalRequestCapture.SanitizeString(model, secrets) };
            }

            return usage;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private async Task TryCompleteAsync(Guid id, ExternalRequestCompletion completion)
    {
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _journal.CompleteAsync(id, completion, deadline.Token);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Could not complete outbound HTTP log {id}: {exception.GetType().Name}");
        }
    }
}

internal static class ExternalRequestLoggingOptions
{
    public static readonly HttpRequestOptionsKey<bool> Instrumented = new HttpRequestOptionsKey<bool>("ExternalRequestLog.Instrumented");
}
