# Proposed imperative application examples

These are illustrative companions to the
[API decision for #35](../003-imperative-api-contract.md), **not runnable sandbox
examples or a claim that every API exists**. Static/custom snippets use existing
API shapes; the form requires proposed focus/events and `InputRenderable`.
Implementation issues will promote these to compiling, behavior-checked examples.
Each snippet is a separate program; include the shown namespaces and implicit
`System`/task namespaces. No example reads stdin alongside the host.

## 1. Static screen with borrowed resources

**Proposed example; existing API shapes.** Memory output provides a deterministic
one-screen lifetime. The caller owns the backend and context; the host borrows both.

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

using var backend = new Renderer(40, 6);
using var context = new RenderContext();
await using (var host = new CliRenderer(backend, context))
{
    var title = new TextRenderable(host.Context, "title")
    {
        Content = "Hello from one persistent tree",
        Foreground = Color.White
    };
    host.Root.Add(title);
    Task run = host.RunAsync();
    try
    {
        // Initial Resized/layout/paint completes before this queued callback.
        // Capture copies the last committed frame; it does not trigger painting.
        await host.InvokeAsync(() =>
            Console.WriteLine(host.CaptureFrame().ToPlainText(trimTrailingSpaces: true)));
    }
    finally
    {
        host.Stop();
        await run; // Joins execution and observes startup/render/cleanup failures.
    }
}

// Host disposal has preserved both supplied resources.
var message = (TextRenderable)context.Root.GetRenderable("title")!;
context.Root.Remove(message); // Still owned by context, still alive.
context.Root.Add(message);    // Reattach without reconstructing it.
// Leaving scope disposes context (including message), then backend.
```

The callback runs after the initial frame, so this does not depend on invocation
completion being a presentation fence for a mutation. Use `FrameRendered` with
`Status == FrameStatus.Rendered` for mutations that wait for a later committed frame;
the manual-clock hosted test driver supports deterministic advancement.

## 2. Focused form with explicit Tab and submission policy

**Proposed; not currently compilable.** Requires #47. Focus, `KeyDown` routing and
cancellation from #38/#42 exist; `InputRenderable`,
`KeyDown`, `Focus`, `Blur`, `ValueChanged`, `ValueCommitted`, `Submitted` and their
payloads follow the decision. The host owns its context/backend and all three nodes.
External cancellation limits the example lifetime even without keyboard input.

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Renderables;

await using var host = CliRenderer.CreateTerminal();
using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(5));
var name = new InputRenderable(host.Context, "name") { Placeholder = "Name" };
var email = new InputRenderable(host.Context, "email") { Placeholder = "Email" };
var status = new TextRenderable(host.Context) { Content = "Tab switches fields; Escape exits" };
host.Root.Add(name);
host.Root.Add(email);
host.Root.Add(status);

host.KeyDown += (_, e) =>
{
    if (e.Key == "escape")
    {
        e.PreventDefault();
        e.StopPropagation();
        host.Stop();
    }
    else if (e.Key == "tab")
    {
        e.PreventDefault();
        e.StopPropagation();
        if (name.Focused) email.Focus(); else name.Focus();
    }
};

// Global listeners precede this field listener and the field's editing default.
email.KeyDown += (_, e) =>
{
    if (e.Key == "enter" && !email.Value.Contains('@'))
    {
        e.PreventDefault(); // Other listeners can still observe the rejected key.
        status.Content = "Enter an email address before submitting";
    }
};
email.ValueChanged += (_, e) => status.Content = $"Editing: {e.Value}";
email.ValueCommitted += (_, e) => status.Content = $"Committed: {e.Value}";
email.Submitted += (_, e) =>
{
    // The changed value was committed before Submitted. No async void handler.
    // Copy values here if application-owned asynchronous saving follows the run.
    status.Content = $"Accepted: {name.Value}, {e.Value}";
    host.Stop(); // Does not promise to present the final status before shutdown.
};

name.Focus(); // Attached, eligible tree; setup happens before the UI thread starts.
Task run = host.RunAsync(lifetime.Token);
try
{
    await run;
}
finally
{
    host.Stop();
    await run;
}
// await using joins disposal; all nodes, including any detached ones, are freed.
```

Ordering: Tab runs the global handler, commits the old field's changed value on
blur, delivers focus notifications, then ends routing without sending Tab to the
new field. A rejected Enter reaches the email handler but performs no commit or
submission. An accepted Enter commits if changed, then submits. Shutdown does not
perform another blur commit. The status mutations invalidate the existing tree;
there is no application render loop or manually dispatched editor engine.

## 3. Custom renderable with application-owned asynchronous work

**Proposed example; existing API shapes.** A custom meter participates in the same
tree, Yoga layout, invalidation, dispatcher and drawing hooks as a built-in. It
owns no extra native resources; the context owns its Yoga node. A widget that
creates buffers/views would release them in `DisposeResources()`.

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

await using var host = CliRenderer.CreateTerminal();
using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
var meter = new MeterRenderable(host.Context)
{
    Layout = new() { Width = 20, Height = 1 }
};
host.Root.Add(meter);
Task run = host.RunAsync(lifetime.Token);
try
{
    // Stand-in for awaited application I/O, outside every UI callback.
    float result = await Task.FromResult(0.75f);
    await host.InvokeAsync(() => meter.Value = result);
    await run; // External cancellation ends this display's lifetime.
}
finally
{
    host.Stop();
    await run;
}

sealed class MeterRenderable(RenderContext context) : Renderable(context)
{
    private float value;

    public float Value
    {
        get { Check(); return value; }
        set
        {
            CheckMutable();
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            Set(ref this.value, Math.Clamp(value, 0, 1)); // Includes RequestRender.
        }
    }

    protected override void RenderSelf(OptimizedBuffer buffer)
    {
        CellRect bounds = Bounds; // Absolute cells, not local coordinates.
        int filled = (int)MathF.Floor(bounds.Width * Value);
        // The buffer API rejects negative origins/empty dimensions. Intersect
        // before drawing, retaining the inherited clip and opacity stacks.
        int left = Math.Max(0, bounds.X);
        int right = Math.Min(buffer.Width, bounds.X + filled);
        int top = Math.Max(0, bounds.Y);
        int bottom = Math.Min(buffer.Height, bounds.Y + bounds.Height);
        if (right > left && bottom > top)
            buffer.FillRect(left, top, right - left, bottom - top, Color.White);
    }
}
```

`BeforeRender` runs before the meter's `RenderSelf`; `AfterRender` follows it before
children. Drawing only borrows the supplied buffer and reads state: it never
mutates layout, commits a frame or retains native memory. A frontend could construct
this same class, set `Value`, add/remove it and subscribe to its events using the
same public operations as this imperative application.
