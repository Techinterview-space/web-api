namespace Infrastructure.Ai;

public record AiDiagnosticResult
{
    public AiDiagnosticResult(
        bool success,
        string text,
        string model,
        int? statusCode,
        string error,
        Guid? logId,
        AiRequestUsage usage)
    {
        Success = success;
        Text = text;
        Model = model;
        StatusCode = statusCode;
        Error = error;
        LogId = logId;
        Usage = usage;
    }

    public bool Success { get; }

    public string Text { get; }

    public string Model { get; }

    public int? StatusCode { get; }

    public string Error { get; }

    public Guid? LogId { get; }

    public AiRequestUsage Usage { get; }
}
