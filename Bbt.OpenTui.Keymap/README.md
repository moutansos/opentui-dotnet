# Bbt.OpenTui.Keymap

Add `Bbt.OpenTui.Keymap` **0.2.0** to a .NET 10 project for layered shortcuts,
multi-stroke sequences, and a command catalog. It has no managed package or
native dependencies. The contract follows the [OpenTUI 0.8.4 keymap core][pin].

## Standalone example

This console example uses the host contract directly. It reports one key at a
time and runs a command when `gg` completes. It also runs from the packed NuGet
package in the package verifier.

<!-- package-verifier-sample -->
```csharp
using Bbt.OpenTui.Keymap;

ExampleHost host = new();
using Keymap<object, ExampleKey> keymap = new(host);
int count = 0;
using IDisposable layer = keymap.RegisterLayer(new()
{
    Commands = [new("editor.top", _ => { count++; return CommandStatus.Handled; }) { Namespace = "editor" }],
    Bindings = [new(KeySequence.Literal("gg"), "editor.top")],
});
if (!host.Press("g").PropagationStopped || keymap.PendingSequence?.ToString() != "g" || count != 0)
    throw new InvalidOperationException("Expected a consumed prefix.");
host.Press("g");
if (count != 1 || keymap.PendingSequence is not null || keymap.GetCommands(new() { Namespaces = ["editor"] }).Count != 1)
    throw new InvalidOperationException("Expected the completed editor command.");
Console.WriteLine("OK");

sealed class ExampleHost : IKeymapHost<object, ExampleKey>
{
    private readonly int owner = Environment.CurrentManagedThreadId;
    private event Action<ExampleKey>? Input;
    public object Root { get; } = new();
    public object? Focused => null;
    public object? GetParent(object target) => null;
    public bool IsTargetDestroyed(object target) => false;
    public bool CheckAccess() => Environment.CurrentManagedThreadId == owner;
    public bool TryPost(Action action) => false; // This example has neither asynchronous producers nor timers.
    public ExampleKey CreateCommandEvent() => new("command");
    public IDisposable SubscribeFocusChanged(Action listener) => new Subscription(() => { });
    public IDisposable SubscribeInput(Action<ExampleKey> listener)
    {
        Input += listener;
        return new Subscription(() => Input -= listener);
    }

    public ExampleKey Press(string name)
    {
        ExampleKey key = new(name);
        Input?.Invoke(key);
        return key;
    }

    private sealed class Subscription(Action release) : IDisposable { public void Dispose() => release(); }
}

sealed class ExampleKey(string name) : IKeymapEvent
{
    public KeyStroke Stroke { get; } = new(name);
    public KeymapEventKind Kind => KeymapEventKind.Press;
    public bool PropagationStopped { get; private set; }
    public bool DefaultPrevented { get; private set; }
    public void StopPropagation() => PropagationStopped = true;
    public void PreventDefault() => DefaultPrevented = true;
}
```

## Host and widgets

Construct and dispose the keymap on the host's owner. Deliver normalized input
there, before the focused widget gets its turn. Supply the original event via
an `IKeymapEvent` wrapper whose cancellation methods forward to that event;
copying the event loses the cancellation flags. `Focused` and `GetParent`
read the actual tree and need no separate focus or layout model. Notify the
engine when focus changes, including blur to no focus. Use stable reference
identity for targets. Hosts can notify the keymap of target/host destruction;
without those hooks the application owns the registrations and engine lifetime.
Only `TryPost` and `CheckAccess` need to be safe from producer threads. Schedule
timer and reactive work via `TryPost` in a normal owner mutation turn; an
implementation must not invoke the action on the producer thread.

With `CliRenderer`, create the engine inside `InvokeAsync` while the host is
running. Bridge `KeyDown` (presses and repeats), `KeyUp`, and `FocusChanged`;
use `Focused`, `Root`, `Renderable.Parent`, `Renderable.IsDisposed`, and
`CheckAccess` on the owning thread. Implement `TryPost` via `CliRenderer.Post`
while the renderer accepts work. Choose how your app handles modal input, such
as whether to forward keys while the console overlay owns them. Dispose the
engine on the owner before ending the host or at an application-owned screen
lifetime boundary. `AttachmentChanged` with reason `Disposed` is useful for an
attached screen; it is not a general destruction signal for detached nodes.
The sandbox's `keymap-core` example uses only its screen's press stream and
lifetime. The test bridge uses real press and release reports from the shared
`Bbt.OpenTui.Testing` driver.

Widgets continue to use `Bbt.OpenTui.Input.KeyBindingMap<TAction>` for their
own one-chord defaults and overrides. Put an application shortcut in a layer
and call a widget's public action (e.g. `input.InsertText`, `input.Submit`,
or `select.SelectCurrent`) from its handler. `PreventDefault` consumes the
matched event in the host so the widget won't apply its own action to it too.
Set it to `false` when both the application and the widget should see the key.
Unmatched keys continue through the renderer's normal input route.

## Matching and command rules

- A targetless layer is global. A targeted layer defaults to focus-within;
  `KeymapTargetMode.Focus` requires exact focus. When nothing has focus, only
  global and root focus-within layers apply. Precedence is descending priority,
  then newer registration, then binding source order. Direct strokes take
  precedence over fallback strokes supplied by the host, across layers.
- Use explicit `KeyStroke` values for named keys and modifiers (e.g.
  `new KeyStroke("s", KeymapModifiers.Control)`). `KeySequence.Literal("gg")`
  just converts Unicode scalars to unmodified strokes. A release binding has
  exactly one stroke; it doesn't appear in the next-press hints.
- `RunCommand` ignores activation; `DispatchCommand` and named key bindings
  use active command chains. Return `CommandStatus.Rejected` to try the next
  candidate. A named invocation selects eligible commands and resolves its
  fallback before calling a handler, using the same data snapshot for
  selection and execution. It skips candidates whose layer or target has been
  destroyed since selection. Resolvers should be side-effect-free: they can be
  called even when a registered command will handle the invocation. Changes
  from a handler still affect later bindings that fall through. `Fallthrough`
  continues keymap dispatch after a handled binding independently of
  `PreventDefault`. On release, remaining bindings for the direct stroke run
  in layer and source order. The host's fallback strokes are tried if no
  direct binding stops dispatch. Callbacks are synchronous; dispatch
  subsequent async results back to the owner yourself.
- The catalog reports either all registered commands in registration order,
  all active candidates in precedence order, or just the first active command
  for each name (`Reachable`, the default). Search is a case-insensitive
  substring (command name by default); `SearchIn` selects fields. Searchable
  values are strings, booleans, and numbers (formatted with invariant culture),
  including individual members of nested arrays. Search does not join array
  members, stringify arbitrary objects, or walk non-array collections.
  `Namespaces` filters exact namespace labels, and `Filter` accepts a typed
  predicate. `GetCommandEntries` applies the query before attaching bindings.
- `RegisterLayerField<T>`, `RegisterBindingField<T>`, and `RegisterCommandField<T>`
  compile custom fields into `Require`, `ActiveWhen`, and `Attribute` calls.
  Install the schema before registering layers. Requirements compare .NET
  values and strings by value and other objects by reference. Compilers may
  repeat a requirement or attribute with an equal value. Conflicting values
  diagnose and skip that definition (a layer, binding, or command). `SetData`
  retains null as a value; `RemoveData` removes the entry. Data snapshots are
  read-only at the top level. Matchers should be side-effect-free. A matcher
  implementing `IReactiveKeymapMatcher` may raise `Changed` from any thread;
  the keymap revalidates on the owner and releases the subscription when the
  layer goes away. Reactive fields require registration in a layer. A command
  returned by a fallback resolver can use `Require` with runtime data or a
  plain predicate, but a reactive matcher on that transient command produces a
  resolver diagnostic.

## Sequences and observation

`GetActiveKeys()` describes reachable next press keys; `PendingSequence`
changes synchronously. `StateChanged` batches derived-state notifications.
`InterceptBefore` and `InterceptAfter` use descending priority and then
subscription order. A before listener can cancel keymap dispatch by stopping
propagation; after listeners receive one outcome for the input event and can
still consume it. `Dispatched` traces individual bindings and sequence changes.
Avoid changing registrations from dispatch, compiler, or query callbacks;
runtime data and pending state can change during dispatch.

Prefixes consume the original event while waiting. A continuation miss clears
the prefix and may reach the focused widget, but is not retried as a new
keymap stroke. Focus changes, layer removal, and failed runtime conditions
invalidate pending branches. An interceptor can call `ClearPendingSequence`
or `PopPendingSequence` for Escape or Backspace handling.

To allow both `g` and `gg` in one layer, use
`new KeymapOptions { AmbiguityTimeout = TimeSpan.FromMilliseconds(300) }`.
The second `g` before the deadline runs `gg`; expiry runs the exact `g`
binding on the owner. Any new press before expiry, focus change, pending edit,
or invalidation of captured branches cancels the old timeout. A release does
not interrupt a pending press sequence. If the exact binding declines, lower
layers can still match the same sequence or keep a continuation pending.
The default (no timeout or resolver)
keeps the earlier valid binding and diagnoses a conflicting later one.
`ResolveAmbiguity` can instead select an immediate exact match, keep waiting
for a continuation, clear the prefix, or use the configured timeout. For
deterministic tests, set `TimeProvider = test.Clock` and drive
`test.AdvanceAsync(...)` on the shared test renderer; no sleep is needed.

## Deliberate differences from the pin

- The core consumes typed, canonical strokes. Text parsers and their extension
  pipeline, aliases/tokens (including leader), variable-length pattern captures,
  and platform-specific key/layout policies aren't provided. Use typed
  sequences and the host's ordered fallback hook. A production OpenTUI adapter,
  editor integrations, graph snapshots, and keymap addons are separate work.
- The timing primitive is `TimeProvider` with an optional synchronous decision
  callback and one-shot timeout, rather than upstream's async resolver/sleep
  protocol. Only normalized key interceptors are provided. Host-specific raw
  input and platform metadata can be handled in the application/adapter.
- The .NET API uses immutable projections, typed statuses and `IDisposable`.
  It doesn't preserve mutable JavaScript command objects or support layer
  slot replacement, framework bindings, resource acquisition, or async command
  return values. Disposing clears registrations; previously returned query
  snapshots can still be read. Argument contract errors can throw; invalid
  compiled entries and callback failures report through `Diagnostic`.
- For named invocations, fallback selection shares the initial eligibility
  snapshot with the registered chain. The pin can defer invoking a programmatic
  resolver until after the registered chain declines. A failed resolver
  reports a diagnostic if fallback is needed and yields `CommandStatus.Error`
  for programmatic dispatch without consuming keyboard input by itself.

[pin]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/keymap/core.mdx
