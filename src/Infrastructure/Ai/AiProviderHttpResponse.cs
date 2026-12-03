namespace Infrastructure.Ai;

internal record AiProviderHttpResponse
{
    public AiProviderHttpResponse(int? statusCode, string body, string error)
    {
        StatusCode = statusCode;
        Body = body;
        Error = error;
    }

    public int? StatusCode { get; }

    public string Body { get; }

    public string Error { get; }

    public bool IsSuccess => StatusCode is >= 200 and < 300;
}
