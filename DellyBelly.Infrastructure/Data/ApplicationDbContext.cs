using DellyBelly.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Text;

namespace DellyBelly.Infrastructure.Data
{
    public class ApplicationDbContext : DbContext
    {
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
            : base(options)
        {
        }
        // DbSet properties for your entities
        public DbSet<Category> Categories { get; set; }
        public DbSet<Product> Products { get; set; }
        public DbSet<Ingredient> Ingredients { get; set; }
        public DbSet<ProductIngredient> ProductIngredients { get; set; }
        public DbSet<Customer> Customers { get; set; }
        public DbSet<CustomerAddress> CustomerAddresses { get; set; }
        public DbSet<Employee> Employees { get; set; }
        public DbSet<ImageEntity> Images { get; set; }
        public DbSet<Gallery> Galleries { get; set; }
        public DbSet<ApiLog> ApiLogs { get; set; }
        public DbSet<NewsletterSubscription> NewsletterSubscriptions { get; set; }
        public DbSet<ContactMessage> ContactMessages { get; set; }
        public DbSet<EmailLog> EmailLogs { get; set; }
        public DbSet<SiteSettings> SiteSettings { get; set; }
        public DbSet<HomeHeroImage> HomeHeroImages { get; set; }
        public DbSet<AdminUser> AdminUsers { get; set; }
        public DbSet<Feedback> Feedbacks { get; set; }
        public DbSet<FeedbackCategory> FeedbackCategories { get; set; }
        public DbSet<Wishlist> Wishlists { get; set; }
        public DbSet<NewsletterCampaign> NewsletterCampaigns { get; set; }
        public DbSet<ContactSyncOutbox> ContactSyncOutbox { get; set; }
        public DbSet<NewsletterTemplate> NewsletterTemplates { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
            modelBuilder.Entity<NewsletterCampaign>(entity =>
            {
                entity.ToTable("NewsletterCampaigns");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.IdempotencyKey).HasMaxLength(128).IsRequired();
                entity.Property(e => e.Subject).HasMaxLength(255).IsRequired();
                entity.Property(e => e.PreviewText).HasMaxLength(180);
                entity.Property(e => e.TemplateKey).HasMaxLength(64);
                entity.Property(e => e.Status).HasMaxLength(24).IsRequired();
                entity.Property(e => e.IsArchived).HasDefaultValue(false);
                entity.Property(e => e.ProviderBroadcastId).HasMaxLength(128);
                entity.Property(e => e.LastErrorCategory).HasMaxLength(64);
                entity.Property(e => e.RowVersion).IsRowVersion();
                entity.HasIndex(e => e.IdempotencyKey).IsUnique();
            });
            modelBuilder.Entity<NewsletterTemplate>(entity =>
            {
                entity.ToTable("NewsletterTemplates");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Name).HasMaxLength(120).IsRequired();
                entity.Property(e => e.Category).HasMaxLength(64).IsRequired();
                entity.Property(e => e.Description).HasMaxLength(255);
                entity.Property(e => e.IsSystem).HasDefaultValue(false);
                entity.Property(e => e.IsArchived).HasDefaultValue(false);
                entity.Property(e => e.RowVersion).IsRowVersion();
            });
            modelBuilder.Entity<ContactSyncOutbox>(entity =>
            {
                entity.ToTable("ContactSyncOutbox");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Email).HasMaxLength(320).IsRequired();
                entity.Property(e => e.Action).HasMaxLength(24).IsRequired();
                entity.Property(e => e.Status).HasMaxLength(24).IsRequired();
                entity.Property(e => e.ProviderContactId).HasMaxLength(128);
                entity.Property(e => e.LastErrorCategory).HasMaxLength(64);
                entity.HasIndex(e => new { e.Status, e.NextAttemptAtUtc });
            });
        }
    }
}
