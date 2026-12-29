using System.Threading;
using System.Threading.Tasks;

namespace DellyBelly.Application.Interfaces
{
    public sealed record EmailQuotaStatus(
        string Provider,
        bool IsAvailable,
        int ConfiguredDailyLimit,
        int ConfiguredMonthlyLimit,
        int? SentToday,
        int? SentThisMonth,
        int? RemainingDaily,
        int? RemainingMonthly,
        string Note);

    public sealed record MarketingResult(
        bool Success,
        bool Ambiguous,
        string? ProviderId,
        string? ProviderStatus,
        string? ErrorCategory,
        int HttpStatus,
        int? RetryAfterSeconds = null);

    public sealed record BroadcastScheduleRequest(
        string FromEmail,
        string Subject,
        string HtmlBody,
        string SegmentId,
        string IdempotencyKey,
        System.DateTime? ScheduledAtUtc);

    public interface IResendMarketingClient
    {
        bool IsEnabled { get; }
        bool IsConfigured => IsEnabled;
        bool IsContactSyncEnabled => IsEnabled;
        bool IsBroadcastEnabled => IsEnabled;
        bool IsScheduledDispatchEnabled => IsBroadcastEnabled;
        bool HasDedicatedApiKey => !string.IsNullOrWhiteSpace(SegmentId);
        string SegmentId { get; }
        int MaxContacts { get; }
        int MaxRequestsPerSecond => 5;
        Task<MarketingResult> ValidateSegmentAsync(CancellationToken cancel) =>
            Task.FromResult(new MarketingResult(IsEnabled, false, SegmentId, "validated", null, 200));
        Task<MarketingResult> UpsertContactAsync(string email, bool unsubscribed, string idempotencyKey, CancellationToken cancel);
        Task<MarketingResult> CreateBroadcastAsync(BroadcastScheduleRequest request, CancellationToken cancel);
        Task<MarketingResult> SendBroadcastAsync(string broadcastId, string idempotencyKey, CancellationToken cancel);
        Task<MarketingResult> CancelBroadcastAsync(string broadcastId, CancellationToken cancel);
        Task<MarketingResult> GetBroadcastAsync(string broadcastId, CancellationToken cancel);
    }
}
