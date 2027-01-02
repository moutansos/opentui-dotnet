using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Layout;

// Thread/mailbox state. It owns only the native config and addresses, never a node,
// application delegate or LayoutTree facade beyond an admitted synchronous call.
internal sealed unsafe class YogaOwner
{
    private readonly object gate = new();
    private readonly Queue<IWork> calls = new();
    private readonly HashSet<nint> nodes = [];
    private readonly Thread thread;
    private TaskCompletionSource? closeAttempt;
    private bool callbacksInstalled;
    private volatile OwnerPhase phase; // Written only under gate.

    internal ot_yoga_config* Config { get; private set; }
    internal bool IsClosed => phase == OwnerPhase.Closed;
    internal bool IsClosingOrClosed => phase != OwnerPhase.Open;

    // A failed release stays in Closing with no closeAttempt, so the next close request retries it.
    private enum OwnerPhase { Open, Closing, Closed }

    private interface IWork { void Run(); }

    private sealed class Work<T>(Func<T> action, TaskCompletionSource<T> completion) : IWork
    {
        private Func<T>? action = action;
        private TaskCompletionSource<T>? completion = completion;

        public void Run()
        {
            try { completion!.SetResult(action!()); }
            catch (Exception error) { completion!.SetException(error); }
            finally { action = null; completion = null; }
        }
    }

    internal YogaOwner(LayoutTreeOptions options)
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        thread = new Thread(() => Run(options, started)) { IsBackground = true, Name = "OpenTUI standalone Yoga owner" };
        thread.UnsafeStart();
        started.Task.GetAwaiter().GetResult();
    }

    private void Run(LayoutTreeOptions options, TaskCompletionSource started)
    {
        try
        {
            NativeLoad native = NativeRuntime.EnsureLoaded();
            if (options.RoundFromAbsoluteEdges && !native.SupportsYogaAbsoluteEdgeRounding)
                throw new PlatformNotSupportedException($"The pinned OpenTUI {native.Version} asset for {native.Rid} does not support LayoutTreeOptions.RoundFromAbsoluteEdges.");
            ot_yoga_config* config = null;
            LayoutTree.Check(Native.yogaConfigCreateChecked(&config));
            Config = config;
            LayoutTree.Check(Native.yogaConfigSetUseWebDefaultsChecked(config, LayoutTree.Flag(options.UseWebDefaults)));
            LayoutTree.Check(Native.yogaConfigSetPointScaleFactorChecked(config, options.PointScaleFactor));
            LayoutTree.Check(Native.yogaConfigSetErrataChecked(config, (uint)options.Errata));
            // YGConfigNew initializes parent-relative positioning in the pinned Yoga source.
            if (native.SupportsYogaAbsoluteEdgeRounding)
                Native.otYogaConfigSetRoundsPositionsFromAbsoluteEdges(config, LayoutTree.Flag(options.RoundFromAbsoluteEdges));
            if (Native.yogaConfigSetCallbacks(config, &LayoutTree.Measure, &LayoutTree.Dirtied) == 0)
                throw new InvalidOperationException("Yoga rejected the owned config's callbacks.");
            callbacksInstalled = true;
            started.SetResult();
        }
        catch (Exception primary)
        {
            try { Release(); }
            catch (Exception cleanup) { started.SetException(new AggregateException(primary, cleanup)); return; }
            started.SetException(primary);
            return;
        }

        while (phase != OwnerPhase.Closed)
        {
            IWork? call;
            TaskCompletionSource? attempt = null;
            lock (gate)
            {
                while (!calls.TryDequeue(out call) && closeAttempt is null) Monitor.Wait(gate);
                if (call is null) attempt = closeAttempt;
            }

            if (call is not null)
            {
                call.Run(); // The completed item clears the facade and any result before idle.
                continue;
            }

            Exception? failure = null;
            try { Release(); }
            catch (Exception error) { failure = error; }
            lock (gate)
            {
                closeAttempt = null;
                if (failure is null) { phase = OwnerPhase.Closed; attempt!.SetResult(); }
                else attempt!.SetException(failure);
            }
        }
    }

    internal T Invoke<T>(Func<T> action)
    {
        TaskCompletionSource<T> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(phase != OwnerPhase.Open, typeof(LayoutTree));
            calls.Enqueue(new Work<T>(action, completion));
            Monitor.Pulse(gate);
        }
        return completion.Task.GetAwaiter().GetResult();
    }

    internal nint CreateNode()
    {
        nodes.EnsureCapacity(checked(nodes.Count + 1));
        ot_yoga_node* node = null;
        LayoutTree.Check(Native.yogaNodeCreateWithConfigChecked(Config, &node));
        nodes.Add((nint)node);
        return (nint)node;
    }

    internal void FreeNode(nint node)
    {
        LayoutTree.Check(Native.yogaNodeFreeChecked((ot_yoga_node*)node));
        nodes.Remove(node);
    }

    private void Release()
    {
        if (Config == null) return;
        if (callbacksInstalled)
        {
            if (Native.yogaConfigClearCallbacks(Config, &LayoutTree.Measure) == 0)
                throw new InvalidOperationException("Yoga rejected clearing the owned config's callbacks.");
            callbacksInstalled = false;
        }
        List<Exception>? failures = null;
        foreach (nint node in nodes.ToArray())
        {
            try { FreeNode(node); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        if (failures is not null) throw new AggregateException(failures);
        LayoutTree.Check(Native.yogaConfigFreeChecked(Config));
        Config = null;
    }

    private Task RequestClose()
    {
        lock (gate)
        {
            if (phase == OwnerPhase.Closed) return Task.CompletedTask;
            phase = OwnerPhase.Closing;
            closeAttempt ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            Monitor.Pulse(gate);
            return closeAttempt.Task;
        }
    }

    internal void Abandon() => RequestClose();

    internal void Close()
    {
        RequestClose().GetAwaiter().GetResult();
        thread.Join();
    }
}
