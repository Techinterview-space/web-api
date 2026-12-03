using System.Collections.Generic;
using Infrastructure.Ai;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace InfrastructureTests.Ai;

public class AiUsageReaderTests
{
    [Fact]
    public void Read_ChatCompletion_RatesTheReturnedModelAndDoesNotCountReasoningTwice()
    {
        var reader = CreateReader();

        var result = reader.Read(
            "OpenAI",
            """
            {"model":"model-v1","usage":{"prompt_tokens":1000,"prompt_tokens_details":{"cached_tokens":400},
              "completion_tokens":200,"completion_tokens_details":{"reasoning_tokens":50},"total_tokens":1200}}
            """,
            "model-alias");

        Assert.NotNull(result);
        Assert.Equal("model-v1", result.ResponseModel);
        Assert.Equal(1000, result.InputTokens);
        Assert.Equal(400, result.CachedInputTokens);
        Assert.Equal(50, result.ReasoningTokens);
        Assert.Equal(1200, result.TotalTokens);
        Assert.Equal(0.0037m, result.EstimatedCostUsd);
        Assert.Equal("test-rates", result.PriceVersion);
    }

    [Fact]
    public void Read_ResponsesWithSeparateCacheWrites_UsesReturnedTierAndTtl()
    {
        var reader = CreateReader();

        var result = reader.Read(
            "OpenAI",
            """
            {"model":"model-v1","service_tier":"priority","usage":{"input_tokens":1000,
              "input_tokens_details":{"cached_tokens":200,"cache_write_tokens":300,"cache_write_tokens_details":
                {"ttl_30m_tokens":100,"ttl_12h_tokens":200}},
              "output_tokens":100,"output_tokens_details":{"reasoning_tokens":50},"total_tokens":1100}}
            """,
            "model-v1");

        Assert.NotNull(result);
        Assert.Equal(300, result.CacheWriteInputTokens);
        Assert.Equal(0.0077m, result.EstimatedCostUsd);
    }

    [Fact]
    public void Read_ClaudeMessages_AddsCacheToInputAndChargesEachCacheTtl()
    {
        var reader = CreateReader();

        var result = reader.Read(
            "Claude",
            """
            {"model":"test-claude","usage":{"input_tokens":100,"cache_read_input_tokens":300,
              "cache_creation_input_tokens":300,"cache_creation":{"ephemeral_5m_input_tokens":100,
              "ephemeral_1h_input_tokens":200},"output_tokens":20,"service_tier":"standard"}}
            """,
            "test-claude");

        Assert.NotNull(result);
        Assert.Equal(700, result.InputTokens);
        Assert.Equal(300, result.CachedInputTokens);
        Assert.Equal(720, result.TotalTokens);
        Assert.Equal(0.002265m, result.EstimatedCostUsd);
    }

    [Fact]
    public void Read_UnpricedResponseModel_PreservesUsageWithUnknownCost()
    {
        var reader = CreateReader();

        var result = reader.Read(
            "OpenAI",
            """{"model":"unknown","usage":{"input_tokens":4,"output_tokens":3,"total_tokens":7}}""",
            "model-v1");

        Assert.NotNull(result);
        Assert.Equal(7, result.TotalTokens);
        Assert.Null(result.EstimatedCostUsd);
        Assert.Null(result.PriceVersion);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{")]
    public void Read_InvalidResponse_ReturnsNull(string responseBody)
    {
        Assert.Null(CreateReader().Read("OpenAI", responseBody, "model-v1"));
    }

    private static AiUsageReader CreateReader()
    {
        var settings = new Dictionary<string, string>
        {
            ["AiPricing:Version"] = "test-rates",
            ["AiPricing:OpenAI:model-v1:default:Input"] = "2.5",
            ["AiPricing:OpenAI:model-v1:default:CachedInput"] = "0.5",
            ["AiPricing:OpenAI:model-v1:default:Output"] = "10",
            ["AiPricing:OpenAI:model-v1:priority:Input"] = "5",
            ["AiPricing:OpenAI:model-v1:priority:CachedInput"] = "1",
            ["AiPricing:OpenAI:model-v1:priority:Output"] = "20",
            ["AiPricing:OpenAI:model-v1:priority:ShortCacheWrite"] = "10",
            ["AiPricing:OpenAI:model-v1:priority:LongCacheWrite"] = "10",
            ["AiPricing:Claude:test-claude:standard:Input"] = "3",
            ["AiPricing:Claude:test-claude:standard:CachedInput"] = "0.3",
            ["AiPricing:Claude:test-claude:standard:Output"] = "15",
            ["AiPricing:Claude:test-claude:standard:ShortCacheWrite"] = "3.75",
            ["AiPricing:Claude:test-claude:standard:LongCacheWrite"] = "6",
        };

        return new AiUsageReader(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
    }
}
