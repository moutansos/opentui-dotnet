using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

// Deliberately isolated: no reference to Bbt.OpenTui and no solution membership.
if (args.Length != 1 || !OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
    throw new ArgumentException("Usage (linux-x64): NativeScenePrototype /absolute/path/to/libopentui.so");

var library = NativeLibrary.Load(Path.GetFullPath(args[0]));
NativeLibrary.SetDllImportResolver(typeof(Native).Assembly, (name, _, _) => name == Native.Library ? library : 0);
try
{
    var caller = Native.gettid();
    var scene = new OwnerScene();
    try
    {
        Assert(scene.OwnerThread != caller, "Caller must not own the native Context");
        scene.SetUp(); // Caller-side setup, before the separate hosted run operation.
        var result = scene.RunOneFrame();
        string[] expected = ["┌──────────┐        ", "│Hello     │        ", "└──────────┘        ", new(' ', 20), new(' ', 20)];
        Assert(result.Rows.SequenceEqual(expected), "Native cells differ:\n" + string.Join('\n', result.Rows));
        for (var y = 0; y < expected.Length; y++)
            for (var x = 0; x < expected[y].Length; x++)
                Assert(result.Cells[y][x] == expected[y][x].ToString(), $"Cell ({x}, {y}) differs");
        Assert(result.Output.Length > 0, "Frame must encode real output into the memory transport");
        Console.WriteLine($"caller OS thread={caller}; owner OS thread={scene.OwnerThread}");
        Console.WriteLine(string.Join('\n', result.Rows));
        Console.WriteLine($"PASS: 100 asserted cells; {result.Output.Length} output bytes; hit published only after delivery");
    }
    finally
    {
        scene.Dispose(); // Still the non-owner caller; joins owner-thread native teardown.
        scene.Dispose(); // Idempotent; must not touch a destroyed native pointer.
    }
    Assert(scene.Calls > 0 && scene.Destroyed, "Native teardown did not complete");
    Console.WriteLine($"PASS: {scene.Calls} checked ABI calls on one owner OS thread, including node/Session/Context destruction");
}
finally
{
    NativeLibrary.Free(library); // Only after the owner thread has joined and all leases are gone.
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class OwnerScene : IDisposable
{
    private readonly BlockingCollection<Action> queue = new();
    private readonly object gate = new();
    private readonly Thread thread;
    private readonly List<Handle> nodes = [];
    private nint context;
    private Handle session;
    private bool closing;
    private Exception? shutdownError;
    public int OwnerThread { get; private set; }
    public int Calls { get; private set; }
    public bool Destroyed { get; private set; }

    public OwnerScene()
    {
        thread = new Thread(Work) { Name = "issue-82-native-owner" };
        thread.Start();
        try { Invoke(CreateContext); }
        catch { Dispose(); throw; }
    }

    private void Work()
    {
        OwnerThread = Native.gettid();
        foreach (var action in queue.GetConsumingEnumerable()) action();
        try { DestroyNative(); }
        catch (Exception error) { shutdownError = error; }
    }

    // Inline on owner for reentrancy; FIFO and synchronous completion off-owner.
    // No Task.Run, async continuation, or finalizer ever calls the checked ABI.
    private T Invoke<T>(Func<T> action)
    {
        if (Thread.CurrentThread == thread) return action();
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            queue.Add(() =>
            {
                try { completion.SetResult(action()); }
                catch (Exception error) { completion.SetException(error); }
            });
        }
        return completion.Task.GetAwaiter().GetResult();
    }

    private void Invoke(Action action) => Invoke(() => { action(); return true; });

    private void Check(int status, string operation, int expected = 0)
    {
        if (Native.gettid() != OwnerThread) throw new InvalidOperationException("ABI escaped owner thread");
        Calls++;
        if (status != expected) throw new InvalidOperationException($"{operation}: status {status}, expected {expected}");
    }

    private void CreateContext()
    {
        Check(checked((int)Native.ot_context_abi_version()), "ABI version", 2);
        Native.VerifyLayouts();
        var options = new ContextOptions { Size = 32, Version = 2, ObjectCapacity = 64, RenderCellsMax = 1024 };
        Check(Native.ot_context_create(in options, out context), "create Context");
        if (Invoke(() => Native.gettid()) != OwnerThread) throw new InvalidOperationException("Owner-inline invocation failed");
    }

    public void SetUp() => Invoke(() =>
    {
        var options = new SessionOptions { Size = 32, Version = 2, ChunkSize = 4096, SpanCapacity = 16, MaxBytes = 65536 };
        Check(Native.ot_session_create(context, in options, out session), "create Session");
        var renderer = new RendererOptions { Size = 24, Version = 2, Width = 20, Height = 5, Remote = 1 };
        Check(Native.ot_session_attach_renderer(context, in session, in renderer), "attach memory renderer");
        var root = CreateNode(0, 1);
        var box = CreateNode(1, 2);
        var text = CreateNode(2, 3);
        Check(Native.ot_scene_move_node(context, in box, in root, 0), "attach box");
        Check(Native.ot_scene_move_node(context, in text, in box, 0), "attach label");
        Check(Native.ot_scene_set_style(context, in box, 2, 0, 0, 1, 12, 0), "box width=12 cells");
        Check(Native.ot_scene_set_style(context, in box, 2, 1, 0, 1, 3, 0), "box height=3 cells");
        var paint = new PaintOptions
        {
            Size = 80, Version = 2, Opacity = 1, BorderSides = 15, ShouldFill = 1,
            Background = new(0, 0, 0, 255), BorderColor = new(255, 255, 255, 255),
        };
        Check(Native.ot_scene_set_paint(context, in box, in paint), "single border and fill");
        byte[] label = Encoding.UTF8.GetBytes("Hello");
        Check(Native.ot_scene_set_text(context, in text, label, (uint)label.Length), "set copied label");
    });

    private Handle CreateNode(uint kind, uint number)
    {
        Check(Native.ot_scene_create_node(context, in session, kind, number, out var node), $"create node kind {kind}");
        nodes.Add(node);
        return node;
    }

    public FrameResult RunOneFrame() => Invoke(() =>
    {
        var frame = new FrameRequest { Size = 112, Version = 2 };
        var background = new Rgba(0, 0, 0, 255);
        Check(Native.ot_scene_paint(context, in session, in background, 1, 0, ref frame), "paint native scene");
        if (frame.Kind != 0 || frame.FrameId == 0) throw new InvalidOperationException("Expected retained DONE ticket");
        var lease = new LeaseSnapshot { Size = 80, Version = 2 };
        Check(Native.ot_scene_frame_acquire_buffer_lease(context, in session, in frame, 1, ref lease), "lease draft NEXT cells");
        string[][] cells;
        try
        {
            Check(Native.ot_buffer_lease_validate(context, in lease.Lease), "validate draft lease");
            Check(Native.ot_context_destroy(context), "Context destruction blocked by lease", -6);
            Check(Native.ot_scene_frame_commit(context, in session, in frame, 0, out _), "commit blocked by qualified lease", -27);
            Check(Native.ot_buffer_lease_get_real_char_size(context, in lease.Lease, 0, out var size), "size resolved cells");
            var bytes = new byte[size];
            var lengths = new byte[checked(lease.Width * lease.Height)];
            Check(Native.ot_buffer_lease_write_resolved_chars(context, in lease.Lease, bytes, size, 0, lengths,
                (uint)lengths.Length, out var written), "copy resolved cells");
            if (lease.Width != 20 || lease.Height != 5 || written != size) throw new InvalidOperationException("Capture size mismatch");
            cells = new string[lease.Height][];
            var offset = 0;
            for (var y = 0; y < cells.Length; y++)
            {
                cells[y] = new string[lease.Width];
                for (var x = 0; x < lease.Width; x++)
                {
                    var length = lengths[y * lease.Width + x];
                    cells[y][x] = Encoding.UTF8.GetString(bytes, offset, length);
                    offset += length;
                }
            }
        }
        finally { Check(Native.ot_buffer_lease_release(context, in lease.Lease), "release draft lease"); }

        Check(Native.ot_scene_hit_test(context, in session, 1, 1, out var hitBefore), "hit before presentation");
        if (hitBefore != 0) throw new InvalidOperationException("Unpresented hits escaped");
        Check(Native.ot_scene_frame_commit(context, in session, in frame, 0, out var outcome), "commit DONE");
        if (outcome != 1) throw new InvalidOperationException($"Expected PENDING memory delivery, got {outcome}");
        Check(Native.ot_scene_hit_test(context, in session, 1, 1, out var hitPending), "hit while delivery pending");
        if (hitPending != 0) throw new InvalidOperationException("Pending commit published hits before delivery");
        using var output = new MemoryStream();
        var chunk = new byte[4096];
        // Explicit bound: the Session has only 64 KiB of output capacity.
        for (var turn = 0; ; turn++)
        {
            if (turn > 16) throw new InvalidOperationException("Output drain did not finish");
            Check(Native.ot_session_read_output(context, in session, chunk, (uint)chunk.Length, out var ticket), "read output ticket");
            if (ticket.ByteCount == 0) break;
            output.Write(chunk, 0, checked((int)ticket.ByteCount));
            Check(Native.ot_session_complete_output(context, in session, in ticket, 1), "acknowledge memory delivery");
        }
        Check(Native.ot_scene_hit_test(context, in session, 1, 1, out var hitAfter), "presented label hit");
        if (hitAfter != 3) throw new InvalidOperationException($"Expected label hit 3, got {hitAfter}");
        return new FrameResult(cells, output.ToArray());
    });

    private void DestroyNative()
    {
        if (context == 0) return;
        // Cancellation also abandons a draft if an assertion/capture failed.
        if (session.ContextId != 0) Check(Native.ot_session_cancel(context, in session), "cancel Session");
        for (var index = nodes.Count - 1; index >= 0; index--)
        {
            var node = nodes[index];
            Check(Native.ot_scene_destroy_node(context, in node), "destroy node");
        }
        if (session.ContextId != 0) Check(Native.ot_session_destroy(context, in session), "destroy Session");
        Check(Native.ot_context_destroy(context), "destroy Context");
        context = 0;
        Destroyed = true;
    }

    public void Dispose()
    {
        if (Thread.CurrentThread == thread) throw new InvalidOperationException("Cannot synchronously join self");
        lock (gate)
        {
            if (!closing) { closing = true; queue.CompleteAdding(); }
        }
        thread.Join();
        if (shutdownError is not null) ExceptionDispatchInfo.Capture(shutdownError).Throw();
    }
}

sealed record FrameResult(string[][] Cells, byte[] Output)
{
    public IEnumerable<string> Rows => Cells.Select(row => string.Concat(row));
}

[StructLayout(LayoutKind.Sequential)]
struct Handle { public ulong ContextId; public uint Slot, Generation; }
[StructLayout(LayoutKind.Sequential)]
struct Rgba(ushort r, ushort g, ushort b, ushort a) { public ushort R = r, G = g, B = b, A = a; }
[StructLayout(LayoutKind.Sequential)]
struct ContextOptions { public uint Size, Version, Flags, ObjectCapacity, RenderCellsMax, Reserved0, Reserved1, Reserved2; }
[StructLayout(LayoutKind.Sequential)]
struct SessionOptions { public uint Size, Version, ChunkSize, SpanCapacity; public ulong MaxBytes; public uint ControlCapacity, Reserved; }
[StructLayout(LayoutKind.Sequential)]
struct RendererOptions { public uint Size, Version, Width, Height, Remote, Reserved; }
[StructLayout(LayoutKind.Sequential)]
struct PaintOptions
{
    public uint Size, Version;
    public int ZIndex;
    public float Opacity;
    public double TranslateX, TranslateY;
    public uint BorderSides, ShouldFill;
    public Rgba Background, BorderColor;
    public uint BorderStyle, Focusable;
    public Rgba FocusedBorderColor;
    public uint Reserved;
}
[StructLayout(LayoutKind.Sequential)]
struct FrameRequest
{
    public uint Size, Version;
    public Handle Session, Root, Node;
    public ulong FrameId, RequestId, LayoutEpoch, HookGeneration;
    public uint Kind, Num, Width, Height, Reserved0, Reserved1;
}
[StructLayout(LayoutKind.Sequential)]
struct LeaseSnapshot
{
    public uint Size, Version;
    public Handle Lease;
    public uint Width, Height;
    public ulong Generation, CharPtr, ForegroundPtr, BackgroundPtr, AttributesPtr, Reserved;
}
[StructLayout(LayoutKind.Sequential)]
struct OutputTicket { public Handle Session; public ulong RequestId; public uint ByteCount, Reserved; }

static class Native
{
    public const string Library = "issue82-opentui";

    public static void VerifyLayouts()
    {
        Size<Handle>(16); Size<ContextOptions>(32); Size<SessionOptions>(32); Size<RendererOptions>(24);
        Size<PaintOptions>(80); Size<FrameRequest>(112); Size<LeaseSnapshot>(80); Size<OutputTicket>(32);
        Offset<PaintOptions>(nameof(PaintOptions.Background), 40);
        Offset<FrameRequest>(nameof(FrameRequest.FrameId), 56);
        Offset<LeaseSnapshot>(nameof(LeaseSnapshot.CharPtr), 40);
    }
    private static void Size<T>(int expected) where T : unmanaged
    {
        if (Marshal.SizeOf<T>() != expected) throw new InvalidOperationException($"{typeof(T).Name} ABI size");
    }
    private static void Offset<T>(string field, int expected) where T : unmanaged
    {
        if (Marshal.OffsetOf<T>(field) != expected) throw new InvalidOperationException($"{typeof(T).Name}.{field} ABI offset");
    }

    [DllImport("libc", CallingConvention = CallingConvention.Cdecl)] public static extern int gettid();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern uint ot_context_abi_version();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_context_create(in ContextOptions options, out nint context);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_context_destroy(nint context);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_session_create(nint context, in SessionOptions options, out Handle session);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_session_attach_renderer(nint context, in Handle session, in RendererOptions options);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_session_cancel(nint context, in Handle session);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_session_destroy(nint context, in Handle session);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_scene_create_node(nint context, in Handle session, uint kind, uint num, out Handle node);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_scene_destroy_node(nint context, in Handle node);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_scene_move_node(nint context, in Handle node, in Handle parent, uint index);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_scene_set_style(nint context, in Handle node, uint group, uint kind, uint edge, uint unit, float value, uint flags);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_scene_set_paint(nint context, in Handle node, in PaintOptions options);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_scene_set_text(nint context, in Handle node, byte[] bytes, uint count);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_scene_paint(nint context, in Handle session, in Rgba background, uint useMouse, uint excludedHit, ref FrameRequest frame);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_scene_frame_acquire_buffer_lease(nint context, in Handle session, in FrameRequest frame, uint which, ref LeaseSnapshot lease);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_buffer_lease_validate(nint context, in Handle lease);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_buffer_lease_release(nint context, in Handle lease);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_buffer_lease_get_real_char_size(nint context, in Handle lease, uint lineBreaks, out uint size);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_buffer_lease_write_resolved_chars(nint context, in Handle lease, [Out] byte[] bytes, uint capacity, uint lineBreaks, [Out] byte[] lengths, uint cells, out uint written);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_scene_frame_commit(nint context, in Handle session, in FrameRequest frame, uint force, out uint outcome);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_scene_hit_test(nint context, in Handle session, int x, int y, out uint num);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_session_read_output(nint context, in Handle session, [Out] byte[] bytes, uint capacity, out OutputTicket ticket);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int ot_session_complete_output(nint context, in Handle session, in OutputTicket ticket, uint success);
}
