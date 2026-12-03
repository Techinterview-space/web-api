using System.ComponentModel.DataAnnotations;

namespace Web.Api.Features.Admin.AiTest;

public record AiTestRequest
{
    [Required]
    public string Provider { get; init; }

    public string ApiMode { get; init; }

    [StringLength(200)]
    public string Model { get; init; }

    [Required]
    [StringLength(4000)]
    public string Message { get; init; }
}
