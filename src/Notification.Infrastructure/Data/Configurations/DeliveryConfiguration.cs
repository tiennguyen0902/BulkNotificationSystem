using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Notification.Domain.Entities;

namespace Notification.Infrastructure.Data.Configurations;

public class DeliveryConfiguration
    : IEntityTypeConfiguration<Delivery>
{
    public void Configure(EntityTypeBuilder<Delivery> builder)
    {
        builder.ToTable("deliveries");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(50);

        builder.Property(x => x.ErrorMessage)
            .HasMaxLength(2000);

        builder.HasOne(x => x.Campaign)
            .WithMany(x => x.Deliveries)
            .HasForeignKey(x => x.CampaignId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Employee)
            .WithMany(x => x.Deliveries)
            .HasForeignKey(x => x.EmployeeId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new
        {
            x.CampaignId,
            x.EmployeeId
        }).IsUnique();

        builder.HasIndex(x => new
        {
            x.CampaignId,
            x.Status
        });

        builder.HasIndex(x => new
        {
            x.EmployeeId,
            x.ReadAt
        });

        builder.HasIndex(x => new
        {
            x.Status,
            x.LockedUntil
        });
    }
}
