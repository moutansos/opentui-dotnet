namespace Bbt.OpenTui;

public sealed partial class CliRenderer
{
    private RawInputRegistration[] rawInputHandlers = [];

    /// <summary>Appends an owner-thread handler for unconsumed wire input. Return true to stop
    /// later handlers and suppress typed key delivery. Dispose the registration to remove it.</summary>
    public IDisposable AddInputHandler(Func<ReadOnlyMemory<byte>, bool> handler) => RegisterInput(handler, prepend: false, oscOnly: false);

    /// <summary>Places a handler first among application handlers. Host protocol handling always has priority.</summary>
    public IDisposable PrependInputHandler(Func<ReadOnlyMemory<byte>, bool> handler) => RegisterInput(handler, prepend: true, oscOnly: false);

    /// <summary>Observes complete unconsumed OSC sequences on the owner, before the application handler chain.</summary>
    public IDisposable SubscribeOsc(Action<ReadOnlyMemory<byte>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return RegisterInput(bytes => { handler(bytes); return false; }, prepend: false, oscOnly: true);
    }

    private IDisposable RegisterInput(Func<ReadOnlyMemory<byte>, bool> handler, bool prepend, bool oscOnly)
    {
        ArgumentNullException.ThrowIfNull(handler);
        VerifyCallbackAdmission();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (completion is not null) VerifyAccepting();
            RawInputRegistration registration = new(this, handler, oscOnly);
            Volatile.Write(ref rawInputHandlers, prepend ? [registration, .. rawInputHandlers] : [.. rawInputHandlers, registration]);
            return registration;
        }
    }

    private bool HandleRawInput(ReadOnlyMemory<byte> bytes, bool osc = false)
    {
        if (bytes.IsEmpty) return false;
        RawInputRegistration[] snapshot = Volatile.Read(ref rawInputHandlers);
        if (snapshot.Length == 0) return false;
        if (osc)
            foreach (RawInputRegistration item in snapshot)
            {
                if (inputPaused || !scheduler!.CanDispatchInput()) return true;
                if (item is { OscOnly: true, Active: true }) item.Handler(bytes);
            }
        foreach (RawInputRegistration item in snapshot)
        {
            if (inputPaused || !scheduler!.CanDispatchInput()) return true;
            if (item is { OscOnly: false, Active: true } && item.Handler(bytes)) return true;
        }
        return inputPaused || !scheduler!.CanDispatchInput();
    }

    private void ClearRawInputHandlers()
    {
        // Called with the host gate held, before startup or during teardown.
        foreach (RawInputRegistration registration in rawInputHandlers) registration.Deactivate();
        Volatile.Write(ref rawInputHandlers, []);
    }

    private sealed class RawInputRegistration(CliRenderer host, Func<ReadOnlyMemory<byte>, bool> handler, bool oscOnly) : IDisposable
    {
        private CliRenderer? owner = host;
        internal bool Active => Volatile.Read(ref owner) is not null;
        internal bool OscOnly { get; } = oscOnly;
        internal Func<ReadOnlyMemory<byte>, bool> Handler { get; } = handler;

        internal CliRenderer? Deactivate() => Interlocked.Exchange(ref owner, null);

        public void Dispose()
        {
            if (Deactivate() is not { } current) return;
            lock (current.gate)
                Volatile.Write(ref current.rawInputHandlers, Array.FindAll(current.rawInputHandlers, item => !ReferenceEquals(item, this)));
        }
    }
}
