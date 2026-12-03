using System.Threading;
using System.Threading.Tasks;
using Domain.Enums;
using Domain.Validation.Exceptions;
using Infrastructure.Ai.ChatGpt;
using Infrastructure.Authentication.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Web.Api.Features.Admin.AiTest;
using Xunit;

namespace Web.Api.Tests.Features.Admin.AiTest;

public class AiTestControllerTests
{
    [Fact]
    public async Task TestAsync_NonAdmin_RejectsBeforeCallingAProvider()
    {
        var authorization = new Mock<IAuthorization>();
        authorization.Setup(x => x.HasRoleOrFailAsync(Role.Admin, CancellationToken.None))
            .ThrowsAsync(new NoPermissionsException());

        var controller = new AiTestController(authorization.Object, null, null);
        var request = new AiTestRequest { Provider = "openai", Message = "Hello" };

        await Assert.ThrowsAsync<NoPermissionsException>(() => controller.TestAsync(request, CancellationToken.None));
    }

    [Fact]
    public async Task TestAsync_MissingCredentials_ReturnsADiagnosticWithoutAnOutboundLogId()
    {
        var provider = new ChatGptProvider(
            NullLogger<ChatGptProvider>.Instance,
            null,
            new ConfigurationBuilder().Build());
        var controller = new AiTestController(Mock.Of<IAuthorization>(), provider, null);
        var request = new AiTestRequest { Provider = "openai", Message = "Hello", Model = " test-model " };

        var result = await controller.TestAsync(request, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("test-model", result.Model);
        Assert.Null(result.LogId);
        Assert.Contains("configuration", result.Error);
    }
}
