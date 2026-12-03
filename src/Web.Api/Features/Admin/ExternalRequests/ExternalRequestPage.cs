using System.Collections.Generic;

namespace Web.Api.Features.Admin.ExternalRequests;

public record ExternalRequestPage
{
    public IReadOnlyList<ExternalRequestLogItem> Items { get; init; }

    public int TotalCount { get; init; }

    public decimal EstimatedCostUsd { get; init; }

    public int UsageWithoutCostCount { get; init; }
}
