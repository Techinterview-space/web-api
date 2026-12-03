using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure.Ai.ChatGpt;
using Infrastructure.Ai.Claude;
using Infrastructure.Services.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace InfrastructureTests.Ai;

public class AiProviderDiagnosticsTests
{
    [Fact]
    public async Task OpenAi_ResponsesDiagnostic_SendsOnlyTheUserMessage()
    {
        Guid? logId = null;
        using var client = new HttpClient(new CallbackHandler(async (request, token) =>
        {
            Assert.True(request.Options.TryGetValue(ExternalRequestLogOptions.Id, out var capturedLogId));
            logId = capturedLogId;
            Assert.Equal("/v1/responses", request.RequestUri.AbsolutePath);
            Assert.Equal("fixture-key", request.Headers.Authorization?.Parameter);

            using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
            Assert.Equal("my-model", body.RootElement.GetProperty("model").GetString());
            Assert.Equal("Hello", body.RootElement.GetProperty("input").GetString());
            Assert.Equal(JsonValueKind.False, body.RootElement.GetProperty("store").ValueKind);
            Assert.False(body.RootElement.TryGetProperty("temperature", out _));

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {"model":"my-model-v2","status":"completed","output":[
                      {"type":"reasoning"},{"type":"message","content":[{"type":"output_text","text":"Hi"}]}],
                      "usage":{"input_tokens":8,"output_tokens":2,"total_tokens":10}}
                    """),
            };
        }));

        var configuration = CreateConfiguration("OpenAI", "https://open-ai.example/v1");
        var provider = new ChatGptProvider(
            NullLogger<ChatGptProvider>.Instance,
            CreateFactory("OpenAI", client),
            configuration);

        var result = await provider.TestAsync("Hello", "my-model", true, default);

        Assert.True(result.Success);
        Assert.Equal("Hi", result.Text);
        Assert.Equal("my-model-v2", result.Model);
        Assert.Equal(10, result.Usage?.TotalTokens);
        Assert.NotNull(result.LogId);
        Assert.Equal(logId, result.LogId);
    }

    [Fact]
    public async Task Claude_DiagnosticReturnsSafeErrorAndDoesNotSendSystemPrompt()
    {
        using var client = new HttpClient(new CallbackHandler(async (request, token) =>
        {
            Assert.Equal("/v1/messages", request.RequestUri.AbsolutePath);

            using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
            Assert.Equal("default-model", body.RootElement.GetProperty("model").GetString());
            Assert.False(body.RootElement.TryGetProperty("system", out _));

            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(
                    """{"error":{"type":"authentication_error","message":"Unsafe error echoed fixture-key"}}"""),
            };
        }));

        var configuration = CreateConfiguration("Claude", "https://claude.example/v1/messages");
        var provider = new ClaudeAiProvider(
            NullLogger<ClaudeAiProvider>.Instance,
            CreateFactory("Claude", client),
            configuration);

        var result = await provider.TestAsync("Hello", null, default);

        Assert.False(result.Success);
        Assert.Equal(401, result.StatusCode);
        Assert.NotNull(result.Error);
        Assert.DoesNotContain("fixture-key", result.Error, StringComparison.Ordinal);
        Assert.NotNull(result.LogId);
    }

    [Fact]
    public async Task OpenAi_BusinessRequest_PreservesItsConfiguredModelAndSystemPrompt()
    {
        using var client = new HttpClient(new CallbackHandler(async (request, token) =>
        {
            Assert.Equal("/v1/chat/completions", request.RequestUri.AbsolutePath);
            Assert.True(request.Options.TryGetValue(ExternalRequestLogOptions.RequestedModel, out var model));
            Assert.Equal("default-model", model);

            using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
            Assert.Equal(0.7, body.RootElement.GetProperty("temperature").GetDouble());
            var messages = body.RootElement.GetProperty("messages");
            Assert.Equal("system", messages[0].GetProperty("role").GetString());
            Assert.Equal("A business prompt", messages[0].GetProperty("content").GetString());
            Assert.Equal("user", messages[1].GetProperty("role").GetString());
            Assert.False(body.RootElement.TryGetProperty("max_completion_tokens", out _));

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"choices":[{"message":{"role":"assistant","content":"Hi"}}]}"""),
            };
        }));

        var provider = new ChatGptProvider(
            NullLogger<ChatGptProvider>.Instance,
            CreateFactory("OpenAI", client),
            CreateConfiguration("OpenAI", "https://open-ai.example/v1/"));

        var result = await provider.AnalyzeChatAsync("Hello", "A business prompt");

        Assert.True(result.IsSuccess);
        Assert.Equal("Hi", result.GetResponseTextOrNull());
        Assert.Equal("default-model", result.Model);
    }

    private static IConfiguration CreateConfiguration(string service, string baseUrl)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string>
            {
                [$"{service}:ApiKey"] = "fixture-key",
                [$"{service}:BaseUrl"] = baseUrl,
                [$"{service}:DefaultModel"] = "default-model",
            }).Build();
    }

    private static IHttpClientFactory CreateFactory(string service, HttpClient client)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(x => x.CreateClient(service)).Returns(client);
        return factory.Object;
    }

    private sealed class CallbackHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _callback;

        public CallbackHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback)
        {
            _callback = callback;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return _callback(request, cancellationToken);
        }
    }
}
