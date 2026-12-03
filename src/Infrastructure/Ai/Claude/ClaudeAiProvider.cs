using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Ai.Claude;

public class ClaudeAiProvider : IAiProvider
{
    private const string ApiKeyTemplate = "__CLAUDE_API_KEY";
    private const string Service = "Claude";

    private readonly ILogger<ClaudeAiProvider> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly AiUsageReader _usageReader;

    public ClaudeAiProvider(
        ILogger<ClaudeAiProvider> logger,
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration)
    {
        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _usageReader = new AiUsageReader(configuration);
    }

    public async Task<AiChatResult> AnalyzeChatAsync(
        string input,
        string systemPrompt,
        string model = null,
        string correlationId = null,
        CancellationToken cancellationToken = default)
    {
        model ??= _configuration["Claude:DefaultModel"];
        using var request = CreateRequest(model);
        if (request == null)
        {
            _logger.LogError("Claude configuration is missing. CorrelationId: {CorrelationId}", correlationId);
            throw new InvalidOperationException("Claude configuration is not set.");
        }

        var response = await SendAsync(request, input, systemPrompt, model, correlationId, null, cancellationToken);
        var result = response.IsSuccess ? AiProviderHttp.ReadJson<ClaudeChatResponse>(response.Body) : null;
        return result?.Content == null
            ? AiChatResult.Failure(model)
            : AiChatResult.Success(
                result.Content.Where(x => x != null).Select(x => new AiChoice(result.Model, x)).ToList(),
                model);
    }

    public async Task<AiDiagnosticResult> TestAsync(
        string input,
        string model,
        CancellationToken cancellationToken)
    {
        model ??= _configuration["Claude:DefaultModel"];
        using var request = CreateRequest(model);
        if (request == null)
        {
            return new AiDiagnosticResult(false, null, model, null, "Claude configuration is not set.", null, null);
        }

        var id = Guid.NewGuid();
        var response = await SendAsync(request, input, null, model, null, id, cancellationToken);
        var usage = _usageReader.Read(Service, response.Body, model);
        model = usage?.ResponseModel ?? model;
        if (!response.IsSuccess)
        {
            return new AiDiagnosticResult(false, null, model, response.StatusCode, response.Error, id, usage);
        }

        var result = AiProviderHttp.ReadJson<ClaudeChatResponse>(response.Body);
        var text = result?.Content?.Where(x => x?.Type == "text").Select(x => x.Text);
        return new AiDiagnosticResult(
            result?.Content != null,
            text == null ? null : string.Join("\n", text),
            model,
            response.StatusCode,
            result?.Content == null ? "The provider returned no message." : null,
            id,
            usage);
    }

    private Task<AiProviderHttpResponse> SendAsync(
        HttpRequestMessage request,
        string input,
        string systemPrompt,
        string model,
        string correlationId,
        Guid? logId,
        CancellationToken cancellationToken)
    {
        var body = new ClaudeRequest
        {
            Model = model,
            SystemPrompt = systemPrompt,
            MaxTokens = 2048,
            Messages = new List<ClaudeChatMessage> { new ClaudeChatMessage("user", input) },
        };

        return AiProviderHttp.SendAsync(
            _httpClientFactory,
            _logger,
            Service,
            request,
            JsonSerializer.Serialize(body),
            model,
            correlationId,
            logId,
            cancellationToken);
    }

    private HttpRequestMessage CreateRequest(string model)
    {
        var apiKey = _configuration["Claude:ApiKey"];
        var baseUrl = _configuration["Claude:BaseUrl"];
        if (string.IsNullOrWhiteSpace(apiKey) ||
            apiKey == ApiKeyTemplate ||
            string.IsNullOrWhiteSpace(model) ||
            !Uri.TryCreate(baseUrl, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Add("x-api-key", apiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");
        return request;
    }
}
