using System;

namespace Domain.Entities.ExternalRequests;

public class ExternalRequestLog
{
    private ExternalRequestLog()
    {
    }

    public ExternalRequestLog(
        Guid id,
        string service,
        string method,
        string url,
        DateTime startedAtUtc,
        string requestBody,
        bool requestBodyTruncated,
        string correlationId,
        string requestedModel)
    {
        Id = id;
        Service = service;
        Method = method;
        Url = url;
        StartedAtUtc = startedAtUtc;
        ExpiresAtUtc = startedAtUtc.AddMonths(1);
        RequestBody = requestBody;
        RequestBodyTruncated = requestBodyTruncated;
        CorrelationId = correlationId;
        RequestedModel = requestedModel;
    }

    public Guid Id { get; private set; }

    public string Service { get; private set; }

    public string Method { get; private set; }

    public string Url { get; private set; }

    public DateTime StartedAtUtc { get; private set; }

    public DateTime ExpiresAtUtc { get; private set; }

    public long? DurationMs { get; set; }

    public int? StatusCode { get; set; }

    public string Outcome { get; set; } = "pending";

    public string RequestBody { get; private set; }

    public bool RequestBodyTruncated { get; private set; }

    public string ResponseBody { get; set; }

    public bool ResponseBodyTruncated { get; set; }

    public string Error { get; set; }

    public string CorrelationId { get; private set; }

    public string ProviderRequestId { get; set; }

    public string RequestedModel { get; private set; }

    public string ResponseModel { get; set; }

    public int? InputTokens { get; set; }

    public int? CachedInputTokens { get; set; }

    public int? CacheWriteInputTokens { get; set; }

    public int? OutputTokens { get; set; }

    public int? ReasoningTokens { get; set; }

    public int? TotalTokens { get; set; }

    public decimal? EstimatedCostUsd { get; set; }

    public string PriceVersion { get; set; }
}
