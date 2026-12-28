using System;

namespace DellyBelly.Domain.Entities
{
    public class NewsletterCampaign
    {
        public int Id { get; set; }
        public string IdempotencyKey { get; set; } = string.Empty;
        public string Subject { get; set; } = string.Empty;
        public string? PreviewText { get; set; }
        public string? TemplateKey { get; set; }
        public string HtmlContent { get; set; } = string.Empty;
        public string? EditorContentJson { get; set; }
        public string Status { get; set; } = "Draft"; // Draft | Scheduled | Sending | Sent | Canceled | Failed | Ambiguous | Expired
        public bool IsArchived { get; set; }
        public DateTime? ArchivedAtUtc { get; set; }
        public DateTime? ScheduledAtUtc { get; set; }
        public DateTime? ExpiresAtUtc { get; set; }
        public string? ProviderBroadcastId { get; set; }
        public int RecipientCount { get; set; }
        public int? CreatedByAdminId { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        public byte[]? RowVersion { get; set; }
        public string? LastErrorCategory { get; set; }
    }
}
