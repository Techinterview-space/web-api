using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Ai.ChatGpt;

public class ChatGptProvider : IAiProvider
{
    private const string ApiKeyTemplate = "__OPENAI_API_KEY";
    private const string Service = "OpenAI";
    private const int DiagnosticOutputLimit = 2048;

    private readonly ILogger<ChatGptProvider> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly AiUsageReader _usageReader;

    public ChatGptProvider(
        ILogger<ChatGptProvider> logger,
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
        model ??= _configuration["OpenAI:DefaultModel"];
        using var request = CreateRequest(model, "chat/completions");
        if (request == null)
        {
            _logger.LogError("OpenAI configuration is missing. CorrelationId: {CorrelationId}", correlationId);
            throw new InvalidOperationException("OpenAI configuration is not set.");
        }

        var body = new ChatGptRequest
        {
            Model = model,
            Messages =
            [
                new ChatGptMessage("system", systemPrompt),
                new ChatGptMessage("user", input),
            ],
        };

        var response = await AiProviderHttp.SendAsync(
            _httpClientFactory,
            _logger,
            Service,
            request,
            JsonSerializer.Serialize(body),
            model,
            correlationId,
            null,
            cancellationToken);

        var choices = response.IsSuccess
            ? AiProviderHttp.ReadJson<ChatGptResponse>(response.Body)?.Choices
            : null;
        return choices == null
            ? AiChatResult.Failure(model)
            : AiChatResult.Success(
                choices.Where(x => x?.Message != null).Select(x => new AiChoice(x.Message)).ToList(),
                model);
    }

    public async Task<AiDiagnosticResult> TestAsync(
        string input,
        string model,
        bool responsesApi,
        CancellationToken cancellationToken)
    {
        model ??= _configuration["OpenAI:DefaultModel"];
        using var request = CreateRequest(model, responsesApi ? "responses" : "chat/completions");
        if (request == null)
        {
            return new AiDiagnosticResult(false, null, model, null, "OpenAI configuration is not set.", null, null);
        }

        var body = new Dictionary<string, object>
        {
            ["model"] = model,
            ["store"] = false,
        };
        if (responsesApi)
        {
            body["input"] = input;
            body["max_output_tokens"] = DiagnosticOutputLimit;
        }
        else
        {
            body["messages"] = new[] { new ChatGptMessage("user", input) };
            body["max_completion_tokens"] = DiagnosticOutputLimit;
        }

        var id = Guid.NewGuid();
        var response = await AiProviderHttp.SendAsync(
            _httpClientFactory,
            _logger,
            Service,
            request,
            JsonSerializer.Serialize(body),
            model,
            null,
            id,
            cancellationToken);

        var usage = _usageReader.Read(Service, response.Body, model);
        model = usage?.ResponseModel ?? model;
        if (!response.IsSuccess)
        {
            return new AiDiagnosticResult(false, null, model, response.StatusCode, response.Error, id, usage);
        }

        if (responsesApi)
        {
            var reply = AiProviderHttp.ReadJson<OpenAiResponsesReply>(response.Body);
            var text = reply?.Output?
                .Where(item => item?.Type == "message" && item.Content != null)
                .SelectMany(item => item.Content)
                .Select(item => item?.Text ?? item?.Refusal)
                .Where(value => !string.IsNullOrWhiteSpace(value));
            var success = reply?.Status is "completed" or "incomplete";
            var error = reply?.Status switch
            {
                "completed" => null,
                "incomplete" => "The model accepted the request but its response was incomplete.",
                _ => "The provider did not complete the response.",
            };

            return new AiDiagnosticResult(
                success,
                text == null ? null : string.Join("\n", text),
                model,
                response.StatusCode,
                error,
                id,
                usage);
        }

        var message = AiProviderHttp.ReadJson<ChatGptResponse>(response.Body)?.Choices?.FirstOrDefault()?.Message;
        return new AiDiagnosticResult(
            message != null,
            message?.Content ?? message?.Refusal,
            model,
            response.StatusCode,
            message == null ? "The provider returned no message." : null,
            id,
            usage);
    }

    private HttpRequestMessage CreateRequest(string model, string path)
    {
        var apiKey = _configuration["OpenAI:ApiKey"];
        var baseUrl = _configuration["OpenAI:BaseUrl"];
        if (string.IsNullOrWhiteSpace(apiKey) ||
            apiKey == ApiKeyTemplate ||
            string.IsNullOrWhiteSpace(model) ||
            string.IsNullOrWhiteSpace(baseUrl) ||
            !Uri.TryCreate($"{baseUrl.TrimEnd('/')}/{path}", UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return request;
    }
}
