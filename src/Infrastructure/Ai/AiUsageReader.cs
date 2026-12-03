using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Ai;

public class AiUsageReader
{
    private readonly IConfiguration _pricing;

    public AiUsageReader(IConfiguration configuration)
    {
        _pricing = configuration.GetSection("AiPricing");
    }

    public AiRequestUsage Read(
        string service,
        string responseBody,
        string requestedModel)
    {
        if (string.IsNullOrWhiteSpace(responseBody) ||
            (service != "OpenAI" && service != "Claude"))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(responseBody);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return service == "OpenAI"
                ? ReadOpenAi(document.RootElement, requestedModel)
                : ReadClaude(document.RootElement, requestedModel);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement ReadProperty(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value
            : default;
    }

    private static string ReadString(JsonElement element, string name)
    {
        var value = ReadProperty(element, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static int? ReadCount(JsonElement element, string name)
    {
        var value = ReadProperty(element, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= 0
            ? count
            : null;
    }

    private static decimal? Charge(int? count, IConfiguration rates, string name)
    {
        if (count == null || count == 0)
        {
            return 0;
        }

        return decimal.TryParse(rates[name], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate)
            && rate >= 0
            ? count.Value * rate
            : null;
    }

    private AiRequestUsage ReadOpenAi(JsonElement response, string requestedModel)
    {
        var usage = ReadProperty(response, "usage");
        var inputDetails = ReadProperty(usage, "input_tokens_details");
        if (inputDetails.ValueKind == JsonValueKind.Undefined)
        {
            inputDetails = ReadProperty(usage, "prompt_tokens_details");
        }

        var outputDetails = ReadProperty(usage, "output_tokens_details");
        if (outputDetails.ValueKind == JsonValueKind.Undefined)
        {
            outputDetails = ReadProperty(usage, "completion_tokens_details");
        }

        var input = ReadCount(usage, "input_tokens") ?? ReadCount(usage, "prompt_tokens");
        var output = ReadCount(usage, "output_tokens") ?? ReadCount(usage, "completion_tokens");
        var cachedInput = ReadCount(inputDetails, "cached_tokens");
        var cacheWrites = ReadCount(inputDetails, "cache_write_tokens");
        var writeDetails = ReadProperty(inputDetails, "cache_write_tokens_details");
        var shortWrites = ReadCount(writeDetails, "ttl_30m_tokens");
        var longWrites = ReadCount(writeDetails, "ttl_12h_tokens");
        var model = ReadString(response, "model");
        var metadata = new AiRequestUsage
        {
            ResponseModel = model,
            InputTokens = input,
            CachedInputTokens = cachedInput,
            CacheWriteInputTokens = cacheWrites,
            OutputTokens = output,
            ReasoningTokens = ReadCount(outputDetails, "reasoning_tokens"),
            TotalTokens = ReadCount(usage, "total_tokens") ?? (input + output),
        };

        var tier = ReadString(response, "service_tier") ?? "default";
        return Estimate(
            metadata,
            "OpenAI",
            requestedModel,
            tier == "fast" ? "priority" : tier,
            input - (cachedInput ?? 0) - (cacheWrites ?? 0),
            shortWrites,
            longWrites);
    }

    private AiRequestUsage ReadClaude(JsonElement response, string requestedModel)
    {
        var usage = ReadProperty(response, "usage");
        var input = ReadCount(usage, "input_tokens");
        var output = ReadCount(usage, "output_tokens");
        var cacheRead = ReadCount(usage, "cache_read_input_tokens");
        var cacheWrite = ReadCount(usage, "cache_creation_input_tokens");
        var creation = ReadProperty(usage, "cache_creation");
        var longWrites = ReadCount(creation, "ephemeral_1h_input_tokens");
        var shortWrites = ReadCount(creation, "ephemeral_5m_input_tokens") ?? cacheWrite - (longWrites ?? 0);
        var totalInput = input + (cacheRead ?? 0) + (cacheWrite ?? 0);
        var metadata = new AiRequestUsage
        {
            ResponseModel = ReadString(response, "model"),
            InputTokens = totalInput,
            CachedInputTokens = cacheRead,
            CacheWriteInputTokens = cacheWrite,
            OutputTokens = output,
            TotalTokens = totalInput + output,
        };

        var tier = ReadString(usage, "service_tier") ?? "standard";
        var speed = ReadString(usage, "speed");
        var inferenceGeo = ReadString(usage, "inference_geo");
        if (inferenceGeo is not null and not "global")
        {
            tier = $"{tier}-{inferenceGeo}";
        }

        if (speed is not null and not "standard")
        {
            tier = $"{tier}-{speed}";
        }

        return Estimate(metadata, "Claude", requestedModel, tier, input, shortWrites, longWrites);
    }

    private AiRequestUsage Estimate(
        AiRequestUsage usage,
        string service,
        string requestedModel,
        string tier,
        int? uncachedInput,
        int? shortWrites,
        int? longWrites)
    {
        var model = usage.ResponseModel ?? requestedModel;
        var version = _pricing["Version"];
        if (string.IsNullOrEmpty(model) ||
            string.IsNullOrWhiteSpace(version) ||
            uncachedInput == null ||
            uncachedInput < 0 ||
            usage.OutputTokens == null ||
            (shortWrites ?? 0) + (longWrites ?? 0) != (usage.CacheWriteInputTokens ?? 0))
        {
            return usage;
        }

        var pricingModel = _pricing[$"Aliases:{service}:{model}"] ?? model;
        var rates = _pricing.GetSection($"{service}:{pricingModel}:{tier}");
        if (rates["Input"] == null ||
            rates["Output"] == null ||
            (int.TryParse(rates["MaxInputTokens"], NumberStyles.None, CultureInfo.InvariantCulture, out var limit)
                && usage.InputTokens > limit))
        {
            return usage;
        }

        var cost = Charge(uncachedInput, rates, "Input")
            + Charge(usage.CachedInputTokens, rates, "CachedInput")
            + Charge(usage.OutputTokens, rates, "Output")
            + Charge(shortWrites, rates, "ShortCacheWrite")
            + Charge(longWrites, rates, "LongCacheWrite");

        return usage with
        {
            EstimatedCostUsd = cost / 1_000_000,
            PriceVersion = cost.HasValue ? version : null,
        };
    }
}
