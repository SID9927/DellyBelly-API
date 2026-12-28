using System;

namespace DellyBelly.Domain.Entities
{
    public class NewsletterTemplate
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Category { get; set; } = "Custom";
        public string? Description { get; set; }
        public string HtmlContent { get; set; } = string.Empty;
        public string? EditorContentJson { get; set; }
        public bool IsSystem { get; set; }
        public bool IsArchived { get; set; }
        public int? CreatedByAdminId { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        public byte[]? RowVersion { get; set; }
    }
}
