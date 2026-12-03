using System;
using Infrastructure.Services.Http;
using Xunit;

namespace InfrastructureTests.Services.Http;

public class ExternalRequestCaptureTests
{
    [Fact]
    public void SanitizeUrl_MasksPathAndQueryCredentials()
    {
        var uri = new Uri("https://user:password@api.telegram.org/bot123456:private-token/sendMessage?token=private-query&page=2#private-fragment");

        var result = ExternalRequestCapture.SanitizeUrl(uri);

        Assert.Contains("api.telegram.org/bot[redacted]/sendMessage", result);
        Assert.Contains("page=2", result);
        Assert.DoesNotContain("password", result);
        Assert.DoesNotContain("private-", result);
    }

    [Fact]
    public void SanitizeText_RedactsCredentialsAndPreservesOtherJson()
    {
        var result = ExternalRequestCapture.SanitizeText(
            """{"model":"gpt-test","error":{"message":"Credential example-value was rejected"},"access_token":"secret-value"}""",
            "application/json",
            "OpenAI",
            ["example-value"]);

        Assert.Contains("gpt-test", result);
        Assert.Contains("was rejected", result);
        Assert.DoesNotContain("example-value", result);
        Assert.DoesNotContain("secret-value", result);
    }

    [Fact]
    public void SanitizeText_RedactsVerificationEmailHtml()
    {
        var result = ExternalRequestCapture.SanitizeText(
            """{"subject":"Welcome","html":"private-link","attachments":[{"content":"private-file"}]}""",
            "application/json",
            "Resend",
            []);

        Assert.Contains("Welcome", result);
        Assert.DoesNotContain("private-", result);
    }

    [Fact]
    public void SanitizeText_RedactsFormEncodedOAuthCredentials()
    {
        var result = ExternalRequestCapture.SanitizeText(
            "client_id=public-app&client_secret=hidden&code=private-code&grant_type=authorization_code",
            "application/x-www-form-urlencoded",
            "Google OAuth",
            []);

        Assert.DoesNotContain("hidden", result);
        Assert.DoesNotContain("private-code", result);
        Assert.Contains("grant_type=authorization_code", result);
    }
}
