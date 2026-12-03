using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Domain.Entities.ExternalRequests;
using Domain.Enums;
using Domain.Validation.Exceptions;
using Infrastructure.Authentication.Contracts;
using Infrastructure.Database;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Web.Api.Setup.Attributes;

namespace Web.Api.Features.Admin.ExternalRequests;

[HasAnyRole(Role.Admin)]
[ApiController]
[Route("api/admin/external-requests")]
public class ExternalRequestsController : ControllerBase
{
    private readonly IAuthorization _authorization;
    private readonly DatabaseContext _database;
    private readonly TimeProvider _clock;

    public ExternalRequestsController(
        IAuthorization authorization,
        DatabaseContext database,
        TimeProvider clock)
    {
        _authorization = authorization;
        _database = database;
        _clock = clock;
    }

    [HttpGet]
    public async Task<ExternalRequestPage> List(
        [FromQuery] ExternalRequestQuery filter,
        CancellationToken cancellationToken)
    {
        await _authorization.HasRoleOrFailAsync(Role.Admin, cancellationToken);
        if (filter.FromUtc >= filter.ToUtc)
        {
            throw new BadRequestException("The start of the range must precede the end.");
        }

        var query = ApplyFilters(ActiveLogs(), filter);
        var totals = await query
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Count = group.Count(),
                Cost = group.Sum(x => x.EstimatedCostUsd) ?? 0,
                Unpriced = group.Count(x =>
                    (x.Service == "OpenAI" || x.Service == "Claude") && x.EstimatedCostUsd == null),
            })
            .SingleOrDefaultAsync(cancellationToken);

        var items = await query
            .OrderByDescending(x => x.StartedAtUtc)
            .ThenByDescending(x => x.Id)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .Select(x => new ExternalRequestLogItem
            {
                Id = x.Id,
                Service = x.Service,
                Method = x.Method,
                Url = x.Url,
                StartedAtUtc = x.StartedAtUtc,
                ExpiresAtUtc = x.ExpiresAtUtc,
                DurationMs = x.DurationMs,
                StatusCode = x.StatusCode,
                Outcome = x.Outcome,
                Error = x.Error,
                CorrelationId = x.CorrelationId,
                ProviderRequestId = x.ProviderRequestId,
                RequestedModel = x.RequestedModel,
                ResponseModel = x.ResponseModel,
                InputTokens = x.InputTokens,
                CachedInputTokens = x.CachedInputTokens,
                CacheWriteInputTokens = x.CacheWriteInputTokens,
                OutputTokens = x.OutputTokens,
                ReasoningTokens = x.ReasoningTokens,
                TotalTokens = x.TotalTokens,
                EstimatedCostUsd = x.EstimatedCostUsd,
                PriceVersion = x.PriceVersion,
            })
            .ToListAsync(cancellationToken);

        return new ExternalRequestPage
        {
            Items = items,
            TotalCount = totals?.Count ?? 0,
            EstimatedCostUsd = totals?.Cost ?? 0,
            UsageWithoutCostCount = totals?.Unpriced ?? 0,
        };
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ExternalRequestLog>> Get(Guid id, CancellationToken cancellationToken)
    {
        await _authorization.HasRoleOrFailAsync(Role.Admin, cancellationToken);
        var log = await ActiveLogs().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (log == null)
        {
            return NotFound();
        }

        return log;
    }

    private static IQueryable<ExternalRequestLog> ApplyFilters(
        IQueryable<ExternalRequestLog> query,
        ExternalRequestQuery filter)
    {
        if (!string.IsNullOrWhiteSpace(filter.Service))
        {
            var service = filter.Service.Trim().ToUpperInvariant();
            query = query.Where(x => x.Service.ToUpper().Contains(service));
        }

        if (!string.IsNullOrWhiteSpace(filter.Outcome))
        {
            var outcome = filter.Outcome.Trim().ToLowerInvariant();
            query = query.Where(x => x.Outcome == outcome);
        }

        if (!string.IsNullOrWhiteSpace(filter.Model))
        {
            var model = filter.Model.Trim().ToUpperInvariant();
            query = query.Where(x =>
                (x.RequestedModel != null && x.RequestedModel.ToUpper().Contains(model)) ||
                (x.ResponseModel != null && x.ResponseModel.ToUpper().Contains(model)));
        }

        if (filter.FromUtc is { } from)
        {
            query = query.Where(x => x.StartedAtUtc >= from.UtcDateTime);
        }

        if (filter.ToUtc is { } to)
        {
            query = query.Where(x => x.StartedAtUtc < to.UtcDateTime);
        }

        return query;
    }

    private IQueryable<ExternalRequestLog> ActiveLogs()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        return _database.ExternalRequestLogs.AsNoTracking().Where(x => x.ExpiresAtUtc > now);
    }
}
