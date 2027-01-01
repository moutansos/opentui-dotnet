namespace Bbt.OpenTui.Ssh;

// The channel in 3.12.42 updates its send window from both the sender and the receive loop without
// synchronization, which can lose credit for good. The receive loop only queues credit here; the
// single sender takes it and is then the only one to touch the library's window.
internal sealed class SshSendWindow(uint initial)
{
    private readonly SemaphoreSlim opened = new(0);
    private uint available = initial;
    private long queued;

    /// <summary>Queues credit from the peer. Called only by the receive loop.</summary>
    internal void Add(uint bytes)
    {
        Interlocked.Add(ref queued, bytes);
        if (opened.CurrentCount == 0) opened.Release();
    }

    /// <summary>Reserves 1 to <paramref name="wanted"/> bytes, passing new credit to <paramref name="apply"/> first.</summary>
    internal async Task<int> ReserveAsync(int wanted, Func<uint, Task> apply, CancellationToken token)
    {
        while (true)
        {
            // A conforming peer never exceeds the 32-bit window; drop any excess instead of wrapping.
            uint added = (uint)Math.Min(Interlocked.Exchange(ref queued, 0), uint.MaxValue - available);
            if (added != 0)
            {
                available += added;
                await apply(added).ConfigureAwait(false);
            }
            if (available != 0)
            {
                int reserved = (int)Math.Min(available, (uint)wanted);
                available -= (uint)reserved;
                return reserved;
            }
            await opened.WaitAsync(token).ConfigureAwait(false);
        }
    }
}
