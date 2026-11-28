using DellyBelly.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DellyBelly.Infrastructure.Configurations
{
    public class HomeHeroImageConfiguration : IEntityTypeConfiguration<HomeHeroImage>
    {
        public void Configure(EntityTypeBuilder<HomeHeroImage> builder)
        {
            builder.HasKey(h => h.Id);
            builder.HasIndex(h => h.SlotOrder).IsUnique();
            builder.Property(h => h.Label).IsRequired().HasMaxLength(120);
            builder.Property(h => h.FileName).IsRequired().HasMaxLength(255);
            builder.Property(h => h.ContentType).IsRequired().HasMaxLength(50);
            builder.Property(h => h.Data).IsRequired();
            builder.Property(h => h.UpdatedBy).HasMaxLength(120);
        }
    }
}
