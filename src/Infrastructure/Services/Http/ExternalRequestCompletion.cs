using Infrastructure.Ai;

namespace Infrastructure.Services.Http;

public record ExternalRequestCompletion
{
    public long DurationMs { get; init; }

    public int? StatusCode { get; init; }

    public string Outcome { get; init; }

    public string Error { get; init; }

    public string ResponseBody { get; init; }

    public bool ResponseBodyTruncated { get; init; }

    public string ProviderRequestId { get; init; }

    public AiRequestUsage Usage { get; init; }
}
