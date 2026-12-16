using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProcureAi.Access.Application.Visitors;
using ProcureAi.Access.Domain;
using ProcureAi.BuildingBlocks.Persistence;

namespace ProcureAi.Access.Infrastructure.Configurations;

/// <summary>Not captured by Debezium and not audited (statistics, not business data); the nightly demo reset keeps it.</summary>
internal sealed class SiteVisitConfiguration : IEntityTypeConfiguration<SiteVisit>
{
    public void Configure(EntityTypeBuilder<SiteVisit> builder)
    {
        builder.ToTable("site_visits");
        builder.ExcludeFromAudit();
        builder.KeepOnDemoReset();
        builder.HasKey(v => new { v.Day, v.Visitor });
        builder.Property(v => v.Day).HasColumnName("day");
        builder.Property(v => v.Visitor).HasColumnName("visitor").HasMaxLength(32);
        builder.Property(v => v.FirstSeen).HasColumnName("first_seen");
        builder.Property(v => v.LastSeen).HasColumnName("last_seen");
        builder.Property(v => v.PageLoads).HasColumnName("page_loads");
        builder.Property(v => v.Country).HasColumnName("country").HasMaxLength(VisitLimits.Place);
        builder.Property(v => v.City).HasColumnName("city").HasMaxLength(VisitLimits.Place);
        builder.Property(v => v.Network).HasColumnName("network").HasMaxLength(VisitLimits.Place);
        builder.Property(v => v.Referrer).HasColumnName("referrer").HasMaxLength(VisitLimits.Place);
        builder.Property(v => v.Device).HasColumnName("device").HasMaxLength(VisitLimits.Short);
        builder.Property(v => v.Browser).HasColumnName("browser").HasMaxLength(VisitLimits.Short);
        builder.Property(v => v.LandingPage).HasColumnName("landing_page").HasMaxLength(VisitLimits.Place);
        builder.Property(v => v.DemoRoles).HasColumnName("demo_roles").HasMaxLength(VisitLimits.Roles);
        builder.Property(v => v.LikelyBot).HasColumnName("likely_bot");
    }
}
