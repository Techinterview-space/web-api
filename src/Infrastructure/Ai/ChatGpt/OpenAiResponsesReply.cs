using System.Text.Json.Serialization;

namespace Infrastructure.Ai.ChatGpt;

internal record OpenAiResponsesReply
{
    [JsonPropertyName("status")]
    public string Status { get; init; }

    [JsonPropertyName("output")]
    public List<OpenAiResponsesItem> Output { get; init; }
}

internal record OpenAiResponsesItem
{
    [JsonPropertyName("type")]
    public string Type { get; init; }

    [JsonPropertyName("content")]
    public List<OpenAiResponsesContent> Content { get; init; }
}

internal record OpenAiResponsesContent
{
    [JsonPropertyName("text")]
    public string Text { get; init; }

    [JsonPropertyName("refusal")]
    public string Refusal { get; init; }
}
