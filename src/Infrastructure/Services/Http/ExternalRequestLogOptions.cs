namespace Infrastructure.Services.Http;

public static class ExternalRequestLogOptions
{
    public static readonly HttpRequestOptionsKey<Guid> Id = new HttpRequestOptionsKey<Guid>("ExternalRequestLog.Id");

    public static readonly HttpRequestOptionsKey<string> RequestedModel = new HttpRequestOptionsKey<string>("ExternalRequestLog.RequestedModel");

    public static readonly HttpRequestOptionsKey<string> CorrelationId = new HttpRequestOptionsKey<string>("ExternalRequestLog.CorrelationId");
}
