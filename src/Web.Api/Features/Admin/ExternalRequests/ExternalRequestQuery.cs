using System;
using System.ComponentModel.DataAnnotations;

namespace Web.Api.Features.Admin.ExternalRequests;

public record ExternalRequestQuery
{
    [StringLength(128)]
    public string Service { get; init; }

    [StringLength(32)]
    public string Outcome { get; init; }

    [StringLength(256)]
    public string Model { get; init; }

    public DateTimeOffset? FromUtc { get; init; }

    public DateTimeOffset? ToUtc { get; init; }

    [Range(1, int.MaxValue / 100)]
    public int Page { get; init; } = 1;

    [Range(1, 100)]
    public int PageSize { get; init; } = 25;
}
