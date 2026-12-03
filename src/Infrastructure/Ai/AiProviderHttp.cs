using System.Text;
using System.Text.Json;
using Infrastructure.Services.Http;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Ai;

internal static class AiProviderHttp
{
    public static async Task<AiProviderHttpResponse> SendAsync(
        IHttpClientFactory factory,
        ILogger logger,
        string service,
        HttpRequestMessage request,
        string json,
        string model,
        string correlationId,
        Guid? logId,
        CancellationToken cancellationToken)
    {
        request.Options.Set(ExternalRequestLogOptions.RequestedModel, model);
        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            request.Options.Set(ExternalRequestLogOptions.CorrelationId, correlationId);
        }

        if (logId.HasValue)
        {
            request.Options.Set(ExternalRequestLogOptions.Id, logId.Value);
        }

        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var client = factory.CreateClient(service);

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var status = (int)response.StatusCode;

            if (response.IsSuccessStatusCode)
            {
                return new AiProviderHttpResponse(status, body, null);
            }

            logger.LogWarning(
                "{AiProvider} returned HTTP {StatusCode}. CorrelationId: {CorrelationId}",
                service,
                status,
                correlationId);
            return new AiProviderHttpResponse(status, body, DescribeError(status));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("{AiProvider} timed out. CorrelationId: {CorrelationId}", service, correlationId);
            return new AiProviderHttpResponse(null, null, "The AI provider timed out.");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            logger.LogWarning("{AiProvider} could not be reached. CorrelationId: {CorrelationId}", service, correlationId);
            return new AiProviderHttpResponse(null, null, "Could not connect to the AI provider.");
        }
    }

    public static T ReadJson<T>(string body)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string DescribeError(int statusCode)
    {
        return statusCode switch
        {
            400 or 422 => "The provider rejected the request for the selected model and API.",
            401 => "The provider rejected the configured API credentials.",
            403 => "The configured API credentials cannot access this model or API.",
            404 => "The model or endpoint is unavailable to the configured API credentials.",
            429 => "The provider's quota or rate limit was reached.",
            >= 500 => "The AI provider is temporarily unavailable.",
            _ => $"The provider rejected the request (HTTP {statusCode}).",
        };
    }
}
