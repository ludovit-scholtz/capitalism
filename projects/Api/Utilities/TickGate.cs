namespace Api.Utilities;

/// <summary>
/// Keeps player actions and the game tick apart. Actions share the gate and run alongside each other; the tick takes it
/// alone. The tick reads balances, loans, buildings and lots and saves them at its end, so an action saved in between could
/// spend the same money a second time or make the tick's save conflict and lose the whole tick.
/// A waiting tick stops new actions from entering, so a busy server cannot starve it.
/// In-process only: one API instance serves one game database. Always taken before the order-book lock.
/// </summary>
public static class TickGate
{
    private static readonly SemaphoreSlim Turnstile = new(1, 1);
    private static readonly SemaphoreSlim Room = new(1, 1);
    private static readonly SemaphoreSlim ReaderCountLock = new(1, 1);
    private static readonly AsyncLocal<Lease?> CurrentActionLease = new();
    private static int _actions;

    /// <summary>Waits until no tick is running or waiting, then holds ticks off until the lease is disposed.</summary>
    public static async Task<Lease> EnterActionAsync(CancellationToken ct = default)
    {
        await Turnstile.WaitAsync(ct);
        Turnstile.Release();

        await ReaderCountLock.WaitAsync(ct);
        try
        {
            if (_actions == 0)
            {
                await Room.WaitAsync(ct);
            }

            _actions++;
        }
        finally
        {
            ReaderCountLock.Release();
        }

        return new Lease(ExitAction);
    }

    /// <summary>Waits for the running actions to finish and keeps new ones waiting until the lease is disposed.</summary>
    public static async Task<Lease> EnterTickAsync(CancellationToken ct = default)
    {
        await Turnstile.WaitAsync(ct);
        try
        {
            await Room.WaitAsync(ct);
        }
        catch
        {
            Turnstile.Release();
            throw;
        }

        return new Lease(() =>
        {
            Room.Release();
            Turnstile.Release();
        });
    }

    /// <summary>Remembers the lease of the action running on this async flow, for <see cref="LeaveCurrentAction"/>.</summary>
    public static void SetCurrentAction(Lease lease) => CurrentActionLease.Value = lease;

    /// <summary>
    /// Lets ticks run again before the current action has returned. Only for an action that has nothing left to write to the
    /// game database and is about to wait for another server.
    /// </summary>
    public static void LeaveCurrentAction() => CurrentActionLease.Value?.Dispose();

    private static void ExitAction()
    {
        ReaderCountLock.Wait();
        try
        {
            if (--_actions == 0)
            {
                Room.Release();
            }
        }
        finally
        {
            ReaderCountLock.Release();
        }
    }

    /// <summary>Releases its hold once, however often it is disposed.</summary>
    public sealed class Lease(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
