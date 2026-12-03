using System.Threading;
using System.Threading.Tasks;
using Domain.Enums;
using Domain.Validation.Exceptions;
using Infrastructure.Ai.ChatGpt;
using Infrastructure.Ai.Claude;
using Infrastructure.Authentication.Contracts;
using Microsoft.AspNetCore.Mvc;
using Web.Api.Setup.Attributes;

namespace Web.Api.Features.Admin.AiTest;

[HasAnyRole(Role.Admin)]
[ApiController]
[Route("api/admin/ai-test")]
public class AiTestController : ControllerBase
{
    private readonly IAuthorization _authorization;
    private readonly ChatGptProvider _openAi;
    private readonly ClaudeAiProvider _claude;

    public AiTestController(
        IAuthorization authorization,
        ChatGptProvider openAi,
        ClaudeAiProvider claude)
    {
        _authorization = authorization;
        _openAi = openAi;
        _claude = claude;
    }

    [HttpPost]
    public async Task<AiTestResponse> TestAsync(
        [FromBody] AiTestRequest request,
        CancellationToken cancellationToken)
    {
        await _authorization.HasRoleOrFailAsync(Role.Admin, cancellationToken);

        var model = string.IsNullOrWhiteSpace(request.Model) ? null : request.Model.Trim();
        var result = (request.Provider, request.ApiMode ?? "chat") switch
        {
            ("openai", "chat") => await _openAi.TestAsync(request.Message, model, false, cancellationToken),
            ("openai", "responses") => await _openAi.TestAsync(request.Message, model, true, cancellationToken),
            ("claude", "chat") => await _claude.TestAsync(request.Message, model, cancellationToken),
            _ => throw new BadRequestException("Choose a supported provider and API mode."),
        };

        return new AiTestResponse
        {
            Success = result.Success,
            Text = result.Text,
            Model = result.Model,
            StatusCode = result.StatusCode,
            Error = result.Error,
            LogId = result.LogId,
            InputTokens = result.Usage?.InputTokens,
            CachedInputTokens = result.Usage?.CachedInputTokens,
            CacheWriteInputTokens = result.Usage?.CacheWriteInputTokens,
            OutputTokens = result.Usage?.OutputTokens,
            ReasoningTokens = result.Usage?.ReasoningTokens,
            TotalTokens = result.Usage?.TotalTokens,
            EstimatedCostUsd = result.Usage?.EstimatedCostUsd,
        };
    }
}
