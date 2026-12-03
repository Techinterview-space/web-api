using System;

namespace Web.Api.Features.Admin.ExternalRequests;

public record ExternalRequestLogItem
{
    public Guid Id { get; init; }

    public string Service { get; init; }

    public string Method { get; init; }

    public string Url { get; init; }

    public DateTime StartedAtUtc { get; init; }

    public DateTime ExpiresAtUtc { get; init; }

    public long? DurationMs { get; init; }

    public int? StatusCode { get; init; }

    public string Outcome { get; init; }

    public string Error { get; init; }

    public string CorrelationId { get; init; }

    public string ProviderRequestId { get; init; }

    public string RequestedModel { get; init; }

    public string ResponseModel { get; init; }

    public int? InputTokens { get; init; }

    public int? CachedInputTokens { get; init; }

    public int? CacheWriteInputTokens { get; init; }

    public int? OutputTokens { get; init; }

    public int? ReasoningTokens { get; init; }

    public int? TotalTokens { get; init; }

    public decimal? EstimatedCostUsd { get; init; }

    public string PriceVersion { get; init; }
}
