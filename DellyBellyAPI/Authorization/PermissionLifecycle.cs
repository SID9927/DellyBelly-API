namespace DellyBelly.API.Authorization;

// Snapshot at startup. Switching mode must never mutate grants.
public sealed record PermissionMode(bool Enabled);
