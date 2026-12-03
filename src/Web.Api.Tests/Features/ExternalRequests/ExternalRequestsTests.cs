using System;
using System.Linq;
using System.Threading.Tasks;
using Domain.Entities.ExternalRequests;
using Domain.Enums;
using Domain.Validation.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TestUtils.Auth;
using TestUtils.Db;
using TestUtils.Fakes;
using Web.Api.Features.Admin.ExternalRequests;
using Web.Api.Features.BackgroundJobs;
using Xunit;

namespace Web.Api.Tests.Features.ExternalRequests;

public class ExternalRequestsTests
{
    [Fact]
    public async Task List_FiltersAndPaginatesWithCostSummary()
    {
        await using var context = new SqliteContext();
        var user = await new UserFake(Role.Admin).PleaseAsync(context);
        var now = new DateTime(2026, 6, 20, 0, 0, 0, DateTimeKind.Utc);
        var priced = NewEntry("OpenAI", now.AddDays(-2), 0.000024m);
        var unpriced = NewEntry("OpenAI", now.AddDays(-1));
        context.ExternalRequestLogs.AddRange(priced, unpriced, NewEntry("Currencies", now.AddDays(-1)));
        await context.SaveChangesAsync();

        var controller = new ExternalRequestsController(new FakeAuth(user), context, new FixedClock(now));
        var result = await controller.List(new ExternalRequestQuery { Service = "openai", PageSize = 1 }, default);

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(0.000024m, result.EstimatedCostUsd);
        Assert.Equal(1, result.UsageWithoutCostCount);
        Assert.Equal(unpriced.Id, Assert.Single(result.Items).Id);
    }

    [Fact]
    public async Task List_RejectsNonAdmin()
    {
        await using var context = new SqliteContext();
        var user = await new UserFake(Role.Interviewer).PleaseAsync(context);
        var controller = new ExternalRequestsController(new FakeAuth(user), context, TimeProvider.System);

        await Assert.ThrowsAsync<NoPermissionsException>(() => controller.List(new ExternalRequestQuery(), default));
    }

    [Fact]
    public async Task Cleanup_ExpiresAtTheSameUtcTimeOneCalendarMonthLater()
    {
        await using var context = new SqliteContext();
        var jan31 = new DateTime(2026, 1, 31, 12, 0, 0, DateTimeKind.Utc);
        var expired = NewEntry("OpenAI", jan31);
        var active = NewEntry("Currencies", jan31.AddMinutes(1));
        var now = new DateTime(2026, 2, 28, 12, 0, 0, DateTimeKind.Utc);
        context.ExternalRequestLogs.AddRange(expired, active);
        await context.SaveChangesAsync();

        var job = new ExternalRequestLogCleanupJob(
            NullLogger<ExternalRequestLogCleanupJob>.Instance,
            context,
            new FixedClock(now));
        await job.ExecuteAsync();
        await job.ExecuteAsync();

        Assert.Equal(active.Id, await context.ExternalRequestLogs.Select(x => x.Id).SingleAsync());
    }

    private static ExternalRequestLog NewEntry(string service, DateTime time, decimal? cost = null)
    {
        return new ExternalRequestLog(Guid.NewGuid(), service, "GET", "https://service.example/", time, null, false, null, null)
        {
            EstimatedCostUsd = cost,
            Outcome = "response",
            ResponseBody = "example response",
        };
    }

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset now)
        {
            _now = now;
        }

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
