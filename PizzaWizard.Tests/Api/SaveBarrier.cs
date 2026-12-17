using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PizzaWizard.Tests.Api;

/// <summary>
/// Test-only hook into EF Core. When armed for N requests, each save waits just before writing
/// until all N requests have reached that point. By then every request has already read the
/// order, so they all write against the same Version: the exact "read at the same instant" race
/// the optimistic concurrency check exists for. Disarmed, it does nothing.
/// </summary>
public sealed class SaveBarrier : SaveChangesInterceptor
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10);
    private volatile Barrier? _barrier;

    public void Arm(int participants) => _barrier = new Barrier(participants);

    public void Disarm()
    {
        _barrier?.Dispose();
        _barrier = null;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        var barrier = _barrier;
        if (barrier is not null)
            await Task.Run(() => barrier.SignalAndWait(MaxWait), cancellationToken);
        return result;
    }
}
