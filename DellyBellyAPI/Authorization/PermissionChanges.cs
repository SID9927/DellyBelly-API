using System.Collections.Concurrent;

namespace DellyBelly.API.Authorization;

// One wait handle per connected account. Every request independently checks current grants.
public sealed class PermissionChanges
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource> _pending = new();
    public void Notify(int id)
    {
        if (_pending.TryRemove(id, out var signal)) signal.TrySetResult();
    }

    public async Task Wait(int id, CancellationToken cancel)
    {
        var signal = _pending.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        try { await signal.Task.WaitAsync(TimeSpan.FromSeconds(45), cancel); }
        catch (TimeoutException) { }
        finally
        {
            if (_pending.TryRemove(new KeyValuePair<int, TaskCompletionSource>(id, signal)))
                signal.TrySetResult();
        }
    }
}
