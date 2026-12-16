using System.Collections.Concurrent;
using TestPlanRunner.Models;

namespace TestPlanRunner.Services;

public sealed class RunConfirmationStore
{
    private sealed record Pending(string Owner, RunSelection Selection, DateTimeOffset Expires);
    private readonly ConcurrentDictionary<string, Pending> pending = new();

    public string Add(string owner, RunSelection selection)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in pending.Where(p => p.Value.Expires <= now))
            pending.TryRemove(pair.Key, out _);
        var nonce = Guid.NewGuid().ToString("N");
        pending[nonce] = new(owner, selection, now.AddMinutes(10));
        return nonce;
    }

    public RunSelection Consume(string owner, string nonce)
    {
        if (!pending.TryGetValue(nonce, out var value) || value.Owner != owner ||
            !pending.TryRemove(nonce, out value) || value.Expires <= DateTimeOffset.UtcNow)
            throw new DevOpsApiException("This confirmation expired or was already submitted. Review the selection again; check pipeline history before retrying.");
        return value.Selection;
    }
}
