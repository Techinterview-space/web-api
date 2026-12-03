namespace Infrastructure.Ai;

public record AiRequestUsage
{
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
