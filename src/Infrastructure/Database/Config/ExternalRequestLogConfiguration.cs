using Domain.Entities.ExternalRequests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Database.Config;

public class ExternalRequestLogConfiguration : IEntityTypeConfiguration<ExternalRequestLog>
{
    public void Configure(EntityTypeBuilder<ExternalRequestLog> builder)
    {
        builder.ToTable("ExternalRequestLogs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Service).IsRequired();
        builder.Property(x => x.Method).IsRequired();
        builder.Property(x => x.Url).IsRequired();
        builder.Property(x => x.Outcome).IsRequired();
        builder.Property(x => x.StartedAtUtc)
            .HasColumnType("timestamp with time zone")
            .HasConversion(value => value, value => AsUtc(value));
        builder.Property(x => x.ExpiresAtUtc)
            .HasColumnType("timestamp with time zone")
            .HasConversion(value => value, value => AsUtc(value));
        builder.Property(x => x.EstimatedCostUsd).HasPrecision(20, 12);
        builder.HasIndex(x => new { x.StartedAtUtc, x.Id });
        builder.HasIndex(x => new { x.ExpiresAtUtc, x.Id });
    }

    private static DateTime AsUtc(DateTime value)
    {
        return value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value.ToUniversalTime();
    }
}
