using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure.Ai;
using Infrastructure.Database;
using Infrastructure.Services.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TestUtils.Db;
using Xunit;

namespace InfrastructureTests.Services.Http;

public sealed class ExternalRequestHandlerTests
{
    [Fact]
    public async Task SendAsync_RecordsPendingBeforeTransportThenCompletesWithoutChangingResponse()
    {
        await using var database = new SqliteContext();
        await using var services = new ServiceCollection().AddSingleton<DatabaseContext>(database).BuildServiceProvider();
        var logId = Guid.NewGuid();
        const string original = "{\"usage\":{\"prompt_tokens\":12,\"completion_tokens\":4,\"total_tokens\":16},\"access_token\":\"response-secret\"}";
        using var handler = new ExternalRequestHandler(
            new ExternalRequestJournal(services.GetRequiredService<IServiceScopeFactory>()),
            new AiUsageReader(new ConfigurationBuilder().Build()),
            TimeProvider.System,
            "OpenAI")
        {
            InnerHandler = new StubHttpHandler(async () =>
            {
                var pending = await database.ExternalRequestLogs.AsNoTracking().SingleAsync();
                Assert.Equal(logId, pending.Id);
                Assert.Equal("pending", pending.Outcome);
                Assert.DoesNotContain("request-secret", pending.RequestBody);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(original, Encoding.UTF8, "application/json"),
                };
            }),
        };
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://provider.example/chat/completions")
        {
            Content = new StringContent("{\"api_key\":\"request-secret\"}", Encoding.UTF8, "application/json"),
        };
        request.Options.Set(ExternalRequestLogOptions.Id, logId);
        using var response = await client.SendAsync(request);

        var completed = await database.ExternalRequestLogs.AsNoTracking().SingleAsync();
        Assert.Equal(original, await response.Content.ReadAsStringAsync());
        Assert.Equal(200, completed.StatusCode);
        Assert.Equal(16, completed.TotalTokens);
        Assert.DoesNotContain("response-secret", completed.ResponseBody);
    }

    [Theory]
    [InlineData(48 * 1024, false)]
    [InlineData(144 * 1024, true)]
    public async Task SendAsync_WhenChunkedResponseExceedsLimit_LeavesEntireStreamAvailable(int bodyLength, bool omitted)
    {
        await using var database = new SqliteContext();
        await using var services = new ServiceCollection().AddSingleton<DatabaseContext>(database).BuildServiceProvider();
        var original = new string('a', bodyLength);
        var stream = new NonSeekableMemoryStream(Encoding.UTF8.GetBytes(original));
        using var handler = new ExternalRequestHandler(
            new ExternalRequestJournal(services.GetRequiredService<IServiceScopeFactory>()),
            new AiUsageReader(new ConfigurationBuilder().Build()),
            TimeProvider.System,
            "National Bank")
        {
            InnerHandler = new StubHttpHandler(() =>
            {
                var content = new StreamContent(stream);
                content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            }),
        };
        using var client = new HttpClient(handler);
        using var response = await client.GetAsync("https://provider.example/rates");

        Assert.Equal(original, await response.Content.ReadAsStringAsync());
        var entry = await database.ExternalRequestLogs.AsNoTracking().SingleAsync();
        Assert.True(entry.ResponseBodyTruncated);
        if (omitted)
        {
            Assert.Contains("body omitted", entry.ResponseBody);
        }
        else
        {
            const int previewSize = 32 * 1024;
            Assert.Equal(original[..previewSize], entry.ResponseBody);
        }
    }

    [Fact]
    public async Task Observer_RecordsResponseFromDirectSdkClient()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var serve = ServeOnceAsync(server, deadline.Token);
        var url = new Uri($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/");
        var config = new ConfigurationManager();
        config["ConnectionStrings:Elasticsearch"] = url.AbsoluteUri;
        using var observer = new SdkHttpRequestObserver(config);
        using var client = new HttpClient();
        using var response = await client.GetAsync(url, deadline.Token);
        await serve;

        await using var observed = observer.ReadAllAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);
        Assert.True(await observed.MoveNextAsync());
        Assert.Equal("Elasticsearch", observed.Current.Entry.Service);
        Assert.Equal(503, observed.Current.Completion.StatusCode);
        Assert.Equal("response", observed.Current.Completion.Outcome);
    }

    private static async Task ServeOnceAsync(TcpListener server, CancellationToken cancellationToken)
    {
        using var connection = await server.AcceptTcpClientAsync(cancellationToken);
        using var stream = connection.GetStream();
        using var input = new StreamReader(stream, leaveOpen: true);
        while (!string.IsNullOrEmpty(await input.ReadLineAsync(cancellationToken)))
        {
        }

        var response = Encoding.ASCII.GetBytes("HTTP/1.1 503 Service Unavailable\r\nContent-Length: 4\r\nConnection: close\r\n\r\nbusy");
        await stream.WriteAsync(response, cancellationToken);
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<Task<HttpResponseMessage>> _send;

        public StubHttpHandler(Func<Task<HttpResponseMessage>> send)
        {
            _send = send;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return _send();
        }
    }

    private sealed class NonSeekableMemoryStream : MemoryStream
    {
        public NonSeekableMemoryStream(byte[] bytes)
            : base(bytes)
        {
        }

        public override bool CanSeek => false;
    }
}
