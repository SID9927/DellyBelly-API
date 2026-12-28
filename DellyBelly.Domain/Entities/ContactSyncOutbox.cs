using System;

namespace DellyBelly.Domain.Entities
{
    public class ContactSyncOutbox
    {
        public long Id { get; set; }
        public int SubscriptionId { get; set; }
        public string Email { get; set; } = string.Empty;
        public string Action { get; set; } = "Subscribe"; // Subscribe | Unsubscribe | Suppress
        public string Status { get; set; } = "Pending";   // Pending | Processing | Synced | Retry | DeadLetter
        public int AttemptCount { get; set; }
        public DateTime NextAttemptAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? LockedUntilUtc { get; set; }
        public string? ProviderContactId { get; set; }
        public string? LastErrorCategory { get; set; }
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    }
}
