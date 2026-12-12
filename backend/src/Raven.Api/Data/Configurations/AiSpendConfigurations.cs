using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Raven.Api.Features.Ai.Spend;

namespace Raven.Api.Data.Configurations;

public sealed class AiSpendMonthConfiguration : IEntityTypeConfiguration<AiSpendMonth>
{
    public void Configure(EntityTypeBuilder<AiSpendMonth> entity)
    {
        entity.ToTable("AiSpendMonths");
        entity.HasKey(spend => spend.Month);
        entity.Property(spend => spend.Month).HasMaxLength(7);
    }
}

public sealed class AiBudgetConfiguration : IEntityTypeConfiguration<AiBudget>
{
    public void Configure(EntityTypeBuilder<AiBudget> entity)
    {
        entity.ToTable("AiBudgets");
        entity.HasKey(budget => budget.Id);
        entity.Property(budget => budget.Id).HasMaxLength(16);
        entity.Property(budget => budget.MonthlyLimitUsd).HasPrecision(12, 2);
    }
}
