using System;

namespace Web.Api.Features.Admin.AiTest;

public record AiTestResponse
{
    public bool Success { get; init; }

    public string Text { get; init; }

    public string Model { get; init; }

    public int? StatusCode { get; init; }

    public string Error { get; init; }

    public Guid? LogId { get; init; }

    public int? InputTokens { get; init; }

    public int? CachedInputTokens { get; init; }

    public int? CacheWriteInputTokens { get; init; }

    public int? OutputTokens { get; init; }

    public int? ReasoningTokens { get; init; }

    public int? TotalTokens { get; init; }

    public decimal? EstimatedCostUsd { get; init; }
}
